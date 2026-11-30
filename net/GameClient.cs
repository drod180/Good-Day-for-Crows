using System.Net.Sockets;
using Crows.Sim;

namespace Crows.Net;

/// <summary>
/// A player on another machine. It asks the host to issue its commands and applies whatever
/// the host sends back, in the order it arrives, so its session never differs from the host's.
/// </summary>
public sealed class GameClient : GameLink
{
    private readonly string _name;
    private readonly Socket _socket;
    private readonly Task _connecting;
    private Connection? _connection;
    private double _waited;
    private bool _phaseChanged;

    public override bool IsHost => false;
    public override bool HasRemotePlayers => true;

    public GameClient(GameData data, ulong dataHash, string name, string address, int port = Protocol.DefaultPort) : base(data, dataHash)
    {
        _name = name;
        State = LinkState.Connecting;
        _socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            _connecting = _socket.ConnectAsync(address.Trim(), port);
        }
        catch (Exception e) when (e is SocketException or ArgumentException)
        {
            _connecting = Task.FromException(e);
        }
    }

    public override void Send(Command command)
    {
        if (Session is null || _connection is null || command.Player != LocalPlayer) return;
        _connection.Send(Wire.Request, command.Write);
    }

    public override void Poll(double deltaSeconds)
    {
        if (State == LinkState.Closed) return;

        if (State == LinkState.Connecting && _connection is null)
        {
            _waited += deltaSeconds;
            if (_connecting.IsCompletedSuccessfully)
            {
                _connection = new Connection(_socket);
                _connection.Send(Wire.Hello, w =>
                {
                    w.Write(Protocol.Version);
                    w.Write(DataHash);
                    w.Write(_name);
                });
            }
            else if (_connecting.IsCompleted || _waited > 8)
            {
                Fail("Could not reach that host.");
            }
            return;
        }

        if (TimeLeft > 0) TimeLeft = Math.Max(0, TimeLeft - deltaSeconds);

        Connection connection = _connection!;
        while (State != LinkState.Closed && connection.TryRead(out Wire type, out byte[] payload))
        {
            try
            {
                Handle(type, payload);
            }
            catch (Exception e) when (e is IOException or ArgumentException)
            {
                Fail("The host sent something this game could not read.");
            }
        }
        if (State != LinkState.Closed && connection.Closed)
            Fail(Session is not null && Session.Match.Phase == MatchPhase.Finished ? "" : "The connection to the host was lost.");
    }

    private void Handle(Wire type, byte[] payload)
    {
        using BinaryReader reader = Reader(payload);
        switch (type)
        {
            case Wire.Lobby:
            {
                LocalSlot = reader.ReadByte();
                int count = reader.ReadByte();
                Slots.Clear();
                for (int i = 0; i < count; i++)
                    Slots.Add(new LobbySlot { Kind = (SlotKind)reader.ReadByte(), Name = reader.ReadString(), Team = reader.ReadByte() });
                if (State == LinkState.Connecting) State = LinkState.Lobby;
                break;
            }

            case Wire.Refuse:
                Fail(reader.ReadString());
                break;

            case Wire.Start:
            {
                ulong seed = reader.ReadUInt64();
                var players = new PlayerInfo[reader.ReadByte()];
                for (int i = 0; i < players.Length; i++)
                    players[i] = new PlayerInfo { Name = reader.ReadString(), Team = reader.ReadByte(), Bot = reader.ReadBoolean() };
                Begin(seed, players, reader.ReadByte());
                Session!.PhaseChanged += () => _phaseChanged = true;
                break;
            }

            case Wire.Stream when Session is not null:
            {
                _phaseChanged = false;
                Session.Apply(Command.Read(reader));
                if (HashPoint(Session, _phaseChanged))
                {
                    long applied = Session.Applied;
                    ulong hash = Session.StateHash();
                    _connection!.Send(Wire.Hash, w => { w.Write(applied); w.Write(hash); });
                }
                break;
            }

            case Wire.Timer:
                TimeLeft = reader.ReadSingle();
                break;

            case Wire.Seat:
            {
                int player = reader.ReadByte();
                if (player < Players.Length) Players[player].Bot = reader.ReadBoolean();
                break;
            }

            case Wire.Notice:
                Notices.Enqueue(reader.ReadString());
                break;

            case Wire.Desync:
                Desynced = true;
                Notices.Enqueue(reader.ReadString());
                break;
        }
    }

    private void Fail(string reason)
    {
        Error = reason;
        Close();
    }

    public override void Close()
    {
        if (State == LinkState.Closed) return;
        State = LinkState.Closed;
        if (_connection is not null) _connection.Close();
        else
        {
            try { _socket.Close(); } catch (SocketException) { }
        }
    }
}
