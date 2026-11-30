using System.Net;
using System.Net.Sockets;
using Crows.Sim;

namespace Crows.Net;

/// <summary>
/// Runs the match. The host's copy of the session decides the order of every command: it
/// applies each one and sends it on, and the clients apply them in that order. The host also
/// keeps time (battle ticks, the planning and draft clocks) and plays the bots.
/// </summary>
public sealed class GameHost : GameLink
{
    private sealed class Remote
    {
        public required Connection Connection;
        public int Slot = -1;
        public int Player = -1;
    }

    private readonly List<Remote> _remotes = new();
    private readonly Dictionary<long, ulong> _hashes = new();
    private readonly Queue<long> _hashOrder = new();
    private TcpListener? _listener;
    private SimpleBot[] _bots = Array.Empty<SimpleBot>();
    private bool _phaseChanged = true;
    private double _tickDebt;
    private bool _timed;

    /// <summary>Seconds allowed for planning and for the draft when other people are playing.</summary>
    public double PlanSeconds { get; set; } = 90;
    public double DraftSeconds { get; set; } = 75;

    /// <summary>Battle speed: 0 pauses. Only honoured while nobody else is connected.</summary>
    public double Speed { get; set; } = 1;

    public override bool IsHost => true;
    public override bool HasRemotePlayers => _remotes.Any(r => !r.Connection.Closed && (r.Slot >= 0 || r.Player >= 0));
    public int Port { get; private set; }

    public GameHost(GameData data, ulong dataHash, string name) : base(data, dataHash)
    {
        State = LinkState.Lobby;
        Slots.Add(new LobbySlot { Kind = SlotKind.Human, Name = name });
        LocalSlot = 0;
    }

    /// <summary>Opens the door to other machines. Returns false, with <see cref="GameLink.Error"/> set, if the port is taken.</summary>
    public bool Listen(int port = Protocol.DefaultPort)
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            return true;
        }
        catch (SocketException e)
        {
            _listener = null;
            Error = "Could not open port " + port + ": " + e.Message;
            return false;
        }
    }

    // ---- lobby ----

    public bool AddSlot(SlotKind kind)
    {
        if (State != LinkState.Lobby || Slots.Count >= MaxPlayers || kind == SlotKind.Human) return false;
        Slots.Add(new LobbySlot { Kind = kind, Name = kind == SlotKind.Bot ? BotName(Slots.Count) : "" });
        SendLobby();
        return true;
    }

    /// <summary>Removes a slot. A person sitting in it is shown the door.</summary>
    public bool RemoveSlot(int index)
    {
        if (State != LinkState.Lobby || index <= 0 || index >= Slots.Count) return false;
        foreach (Remote remote in _remotes)
        {
            if (remote.Slot == index)
            {
                remote.Connection.Send(Wire.Refuse, w => w.Write("The host removed your place."));
                remote.Connection.Close();
            }
            else if (remote.Slot > index) remote.Slot--;
        }
        _remotes.RemoveAll(r => r.Connection.Closed);
        Slots.RemoveAt(index);
        SendLobby();
        return true;
    }

    /// <summary>Switches an empty slot between open and bot.</summary>
    public void ToggleSlot(int index)
    {
        if (State != LinkState.Lobby || index <= 0 || index >= Slots.Count) return;
        LobbySlot slot = Slots[index];
        if (slot.Kind == SlotKind.Human) return;
        slot.Kind = slot.Kind == SlotKind.Open ? SlotKind.Bot : SlotKind.Open;
        slot.Name = slot.Kind == SlotKind.Bot ? BotName(index) : "";
        SendLobby();
    }

    public void SetTeam(int index, int team)
    {
        if (State != LinkState.Lobby || index < 0 || index >= Slots.Count) return;
        Slots[index].Team = Math.Clamp(team, 0, 4);
        SendLobby();
    }

    public bool CanStart => State == LinkState.Lobby && Slots.Count(s => s.Kind != SlotKind.Open) >= 2
        && (Slots.All(s => s.Team == 0) || Slots.Where(s => s.Kind != SlotKind.Open).Select((s, i) => s.Team > 0 ? s.Team : 100 + i).Distinct().Count() >= 2);

    private static string BotName(int index)
    {
        string[] names = { "Aldric", "Morwen", "Grukk", "Isolde", "Vargo", "Snik", "Edmund", "Nyx" };
        return names[index % names.Length] + " (bot)";
    }

    /// <summary>Starts the match with whoever is seated. Open slots are dropped.</summary>
    public bool Start(ulong seed)
    {
        if (!CanStart) return false;

        var players = new List<PlayerInfo>();
        var slotToPlayer = new int[Slots.Count];
        for (int s = 0; s < Slots.Count; s++)
        {
            slotToPlayer[s] = -1;
            if (Slots[s].Kind == SlotKind.Open) continue;
            slotToPlayer[s] = players.Count;
            players.Add(new PlayerInfo { Name = Slots[s].Name, Team = Slots[s].Team, Bot = Slots[s].Kind == SlotKind.Bot });
        }

        foreach (Remote remote in _remotes)
        {
            if (remote.Slot < 0)
            {
                remote.Connection.Close();
                continue;
            }
            remote.Player = slotToPlayer[remote.Slot];
            remote.Connection.Send(Wire.Start, w =>
            {
                w.Write(seed);
                w.Write((byte)players.Count);
                foreach (PlayerInfo player in players)
                {
                    w.Write(player.Name);
                    w.Write((byte)player.Team);
                    w.Write(player.Bot);
                }
                w.Write((byte)remote.Player);
            });
        }
        _remotes.RemoveAll(r => r.Connection.Closed);
        _listener?.Stop();
        _listener = null;

        _bots = new SimpleBot[players.Count];
        for (int p = 0; p < players.Count; p++) _bots[p] = new SimpleBot(seed * 7919 + (ulong)p * 104729 + 13);

        Begin(seed, players.ToArray(), slotToPlayer[0]);
        Session!.PhaseChanged += () => _phaseChanged = true;
        _phaseChanged = true;
        return true;
    }

    private void SendLobby()
    {
        foreach (Remote remote in _remotes)
        {
            if (remote.Slot < 0) continue;
            remote.Connection.Send(Wire.Lobby, w =>
            {
                w.Write((byte)remote.Slot);
                WriteSlots(w, Slots);
            });
        }
    }

    // ---- the match ----

    public override void Send(Command command)
    {
        if (Session is null || command.FromHostOnly || command.Player != LocalPlayer) return;
        Issue(command);
    }

    /// <summary>Applies a command here and sends it to everyone, in that order, for good.</summary>
    private void Issue(Command command)
    {
        MatchSession session = Session!;
        MatchPhase phase = session.Match.Phase;
        int round = session.Match.Round;
        session.Apply(command);
        bool changed = session.Match.Phase != phase || session.Match.Round != round;

        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream)) command.Write(writer);
        byte[] payload = stream.ToArray();
        foreach (Remote remote in _remotes) remote.Connection.Send(Wire.Stream, payload);

        if (HashPoint(session, changed) && _remotes.Count > 0)
        {
            _hashes[session.Applied] = session.StateHash();
            _hashOrder.Enqueue(session.Applied);
            while (_hashOrder.Count > 256) _hashes.Remove(_hashOrder.Dequeue());
        }
    }

    public override void Poll(double deltaSeconds)
    {
        if (State == LinkState.Closed) return;
        Accept();
        Receive();
        if (Session is not null) Drive(deltaSeconds);
    }

    private void Accept()
    {
        while (_listener is not null && _listener.Pending())
            _remotes.Add(new Remote { Connection = new Connection(_listener.AcceptSocket()) });
    }

    private void Receive()
    {
        for (int i = 0; i < _remotes.Count; i++)
        {
            Remote remote = _remotes[i];
            while (remote.Connection.TryRead(out Wire type, out byte[] payload))
            {
                try
                {
                    Handle(remote, type, payload);
                }
                catch (Exception e) when (e is IOException or ArgumentException)
                {
                    remote.Connection.Close(); // a message we cannot read: drop the sender
                }
            }
        }

        for (int i = _remotes.Count - 1; i >= 0; i--)
        {
            Remote remote = _remotes[i];
            if (!remote.Connection.Closed) continue;
            _remotes.RemoveAt(i);
            Left(remote);
        }
    }

    private void Handle(Remote remote, Wire type, byte[] payload)
    {
        using BinaryReader reader = Reader(payload);
        switch (type)
        {
            case Wire.Hello when remote.Slot < 0 && remote.Player < 0:
            {
                int version = reader.ReadInt32();
                ulong dataHash = reader.ReadUInt64();
                string name = reader.ReadString();
                if (name.Length > 20) name = name[..20];
                string refusal =
                    State != LinkState.Lobby ? "That match has already begun." :
                    version != Protocol.Version ? "That host runs a different version of the game." :
                    dataHash != DataHash ? "Your game data differs from the host's." :
                    Slots.All(s => s.Kind != SlotKind.Open) ? "That game is full." : "";
                if (refusal != "")
                {
                    remote.Connection.Send(Wire.Refuse, w => w.Write(refusal));
                    remote.Connection.Close();
                    return;
                }
                remote.Slot = Slots.FindIndex(s => s.Kind == SlotKind.Open);
                Slots[remote.Slot].Kind = SlotKind.Human;
                Slots[remote.Slot].Name = name.Trim() == "" ? "Player " + (remote.Slot + 1) : name.Trim();
                SendLobby();
                break;
            }

            case Wire.Request when Session is not null && remote.Player >= 0:
            {
                Command command = Command.Read(reader);
                // A client speaks for its own player and nobody else.
                if (command.Player == remote.Player && !command.FromHostOnly) Issue(command);
                break;
            }

            case Wire.Hash when Session is not null:
            {
                long applied = reader.ReadInt64();
                ulong hash = reader.ReadUInt64();
                if (_hashes.TryGetValue(applied, out ulong mine) && mine != hash && !Desynced)
                {
                    Desynced = true;
                    string line = Players[remote.Player].Name + "'s game no longer matches the host's.";
                    Notices.Enqueue(line);
                    foreach (Remote other in _remotes) other.Connection.Send(Wire.Desync, w => w.Write(line));
                }
                break;
            }
        }
    }

    private void Left(Remote remote)
    {
        if (State == LinkState.Lobby)
        {
            if (remote.Slot < 0) return;
            Slots[remote.Slot].Kind = SlotKind.Open;
            Slots[remote.Slot].Name = "";
            SendLobby();
            return;
        }
        if (remote.Player < 0 || Session is null) return;

        // A bot takes the seat, and finishes whatever the player had left undone.
        int player = remote.Player;
        Players[player].Bot = true;
        Say(Players[player].Name + " has left. A bot takes over.");
        foreach (Remote other in _remotes)
            other.Connection.Send(Wire.Seat, w => { w.Write((byte)player); w.Write(true); });

        Match match = Session.Match;
        if (match.Player(player).IsOut || Session.IsReady(player)) return;
        if (match.Phase == MatchPhase.Planning) _bots[player].Plan(match, player, Issue);
        else if (match.Phase == MatchPhase.Draft) _bots[player].Draft(match, player, Issue);
    }

    private void Say(string line)
    {
        Notices.Enqueue(line);
        foreach (Remote remote in _remotes) remote.Connection.Send(Wire.Notice, w => w.Write(line));
    }

    private void SetTimer(double seconds)
    {
        TimeLeft = seconds;
        _timed = seconds > 0;
        foreach (Remote remote in _remotes) remote.Connection.Send(Wire.Timer, w => w.Write((float)seconds));
    }

    private void Drive(double delta)
    {
        MatchSession session = Session!;
        Match match = session.Match;

        if (_phaseChanged)
        {
            _phaseChanged = false;
            _tickDebt = 0;
            bool people = HasRemotePlayers;
            switch (match.Phase)
            {
                case MatchPhase.Planning:
                    SetTimer(people ? PlanSeconds : 0);
                    for (int p = 0; p < Players.Length; p++)
                        if (Players[p].Bot && !match.Player(p).IsOut) _bots[p].Plan(match, p, Issue);
                    break;

                case MatchPhase.Draft:
                    SetTimer(people ? DraftSeconds : 0);
                    for (int p = 0; p < Players.Length; p++)
                        if (Players[p].Bot && !match.Player(p).IsOut) _bots[p].Draft(match, p, Issue);
                    break;

                default:
                    SetTimer(0);
                    break;
            }
        }

        if (_timed)
        {
            TimeLeft = Math.Max(0, TimeLeft - delta);
            if (!HasRemotePlayers) SetTimer(0); // nobody left to keep waiting for
        }
        bool expired = _timed && TimeLeft <= 0;

        switch (match.Phase)
        {
            case MatchPhase.Planning:
                if (expired || AllReady()) Issue(Command.StartBattle());
                break;

            case MatchPhase.Battle:
            {
                double speed = HasRemotePlayers ? 1 : Math.Clamp(Speed, 0, 8);
                _tickDebt = Math.Min(_tickDebt + delta * speed * Battle.TicksPerSecond, 10);
                while (_tickDebt >= 1 && match.Phase == MatchPhase.Battle)
                {
                    _tickDebt -= 1;
                    for (int p = 0; p < Players.Length; p++)
                        if (Players[p].Bot && !match.Player(p).IsOut) _bots[p].OnTick(match, p, Issue);
                    Issue(Command.Ticks(1));
                }
                break;
            }

            case MatchPhase.Draft:
                if (expired)
                {
                    // Out of time: whoever has not finished gets the bot's choices.
                    for (int p = 0; p < Players.Length; p++)
                        if (!match.Player(p).IsOut && !session.IsReady(p)) _bots[p].Draft(match, p, Issue);
                }
                if (expired || AllReady()) Issue(Command.EndDraft());
                break;
        }
    }

    private bool AllReady()
    {
        Match match = Session!.Match;
        for (int p = 0; p < Players.Length; p++)
            if (!match.Player(p).IsOut && !Session.IsReady(p)) return false;
        return true;
    }

    public override void Close()
    {
        if (State == LinkState.Closed) return;
        State = LinkState.Closed;
        _listener?.Stop();
        _listener = null;
        foreach (Remote remote in _remotes) remote.Connection.Close();
        _remotes.Clear();
    }
}
