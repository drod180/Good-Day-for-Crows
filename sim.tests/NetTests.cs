using Crows.Net;
using Crows.Sim;
using Xunit;

namespace Crows.Sim.Tests;

public class SessionTests
{
    private static readonly GameData Game = TestData.Game;

    [Fact]
    public void Replaying_the_commands_of_a_match_rebuilds_it_exactly()
    {
        var log = new List<Command>();
        MatchSession played = SimpleBot.PlaySession(Game, 4, 77, log: log);
        Assert.Equal(MatchPhase.Finished, played.Match.Phase);

        // Through the wire format too, as a client would get them.
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
            foreach (Command command in log) command.Write(writer);
        stream.Position = 0;

        var replay = new MatchSession(Game, 4, 77);
        using var reader = new BinaryReader(stream);
        for (int i = 0; i < log.Count; i++) replay.Apply(Command.Read(reader));

        Assert.Equal(played.Applied, replay.Applied);
        Assert.Equal(played.StateHash(), replay.StateHash());
    }

    [Fact]
    public void Bad_commands_are_refused_and_change_nothing()
    {
        var session = new MatchSession(Game, 2, 5);
        ulong before = session.StateHash();

        Assert.False(session.Apply(new Command(CommandKind.StartBattle, 0, Array.Empty<int>(), Array.Empty<string>())));
        Assert.False(session.Apply(Command.Ticks(5)));
        Assert.False(session.Apply(Command.Order(0, 1, Order.Advance, Direction.Ahead)));
        Assert.False(session.Apply(Command.Pick(0, 0)));
        Assert.False(session.Apply(Command.Ready(7)));
        Assert.False(session.Apply(new Command(CommandKind.Deploy, 0, new[] { 500 }, Array.Empty<string>())));
        Assert.False(session.Apply(new Command(CommandKind.Missions, 0, new[] { 9 }, new[] { "nonsense" })));
        Assert.False(session.Apply(new Command((CommandKind)99, 0, Array.Empty<int>(), Array.Empty<string>())));

        Assert.Equal(before, session.StateHash());
        Assert.True(session.Apply(Command.Ready(0)));
        Assert.True(session.IsReady(0));
        Assert.NotEqual(before, session.StateHash());
    }
}

public class NetTests
{
    private static readonly GameData Game = TestData.Game;
    private const ulong DataHash = 1234;

    /// <summary>Stands in for a person at a client: plays through its link the way the screens do.</summary>
    private sealed class Puppet
    {
        public readonly GameClient Link;
        private readonly SimpleBot _bot = new(99);
        private int _actedRound = -1;
        private MatchPhase _actedPhase;

        public Puppet(GameClient link) => Link = link;

        public void Act()
        {
            if (Link.Session is null) return;
            Match match = Link.Session.Match;
            if (match.Player(Link.LocalPlayer).IsOut) return;
            if (match.Round == _actedRound && match.Phase == _actedPhase) return;
            _actedRound = match.Round;
            _actedPhase = match.Phase;
            if (match.Phase == MatchPhase.Planning) _bot.Plan(match, Link.LocalPlayer, Link.Send);
            else if (match.Phase == MatchPhase.Draft) _bot.Draft(match, Link.LocalPlayer, Link.Send);
        }
    }

    private static void Pump(GameHost host, IEnumerable<GameLink> others, Func<bool> done, int limit = 400_000)
    {
        for (int i = 0; i < limit && !done(); i++)
        {
            host.Poll(0.05);
            foreach (GameLink link in others) link.Poll(0.05);
            if (i % 64 == 0) Thread.Sleep(1);
        }
        Assert.True(done(), "the game did not get there in time");
    }

    private static (GameHost host, GameClient[] clients) Lobby(int clients, int bots)
    {
        var host = new GameHost(Game, DataHash, "Host");
        Assert.True(host.Listen(0), host.Error);
        for (int i = 0; i < clients; i++) host.AddSlot(SlotKind.Open);
        for (int i = 0; i < bots; i++) host.AddSlot(SlotKind.Bot);

        var joined = new GameClient[clients];
        for (int i = 0; i < clients; i++)
        {
            joined[i] = new GameClient(Game, DataHash, "Guest " + (i + 1), "127.0.0.1", host.Port);
            GameClient client = joined[i];
            Pump(host, joined.Take(i + 1), () => client.State == LinkState.Lobby);
        }
        Pump(host, joined, () => joined.All(c => c.Slots.Count == host.Slots.Count));
        return (host, joined);
    }

    [Fact]
    public void A_lobby_fills_and_everyone_sees_the_same_seats()
    {
        var (host, clients) = Lobby(2, 1);
        using var _ = host;
        Assert.Equal(4, host.Slots.Count);
        Assert.Equal(new[] { "Host", "Guest 1", "Guest 2" }, host.Slots.Take(3).Select(s => s.Name).ToArray());
        foreach (GameClient client in clients)
        {
            Assert.Equal(host.Slots.Select(s => (s.Kind, s.Name)), client.Slots.Select(s => (s.Kind, s.Name)));
            client.Close();
        }
        Assert.Equal(1, clients[0].LocalSlot);
        Assert.Equal(2, clients[1].LocalSlot);

        // A guest who leaves frees the place.
        Pump(host, clients, () => host.Slots.Count(s => s.Kind == SlotKind.Open) == 2);
    }

    [Fact]
    public void A_guest_with_different_data_is_turned_away()
    {
        using var host = new GameHost(Game, DataHash, "Host");
        Assert.True(host.Listen(0), host.Error);
        host.AddSlot(SlotKind.Open);
        using var guest = new GameClient(Game, DataHash + 1, "Guest", "127.0.0.1", host.Port);
        Pump(host, new[] { guest }, () => guest.State == LinkState.Closed);
        Assert.Contains("data", guest.Error);
        Assert.Equal(SlotKind.Open, host.Slots[1].Kind);
    }

    [Fact]
    public void A_whole_match_over_the_wire_stays_in_step()
    {
        var (host, clients) = Lobby(2, 1);
        using var _ = host;
        var puppets = clients.Select(c => new Puppet(c)).ToArray();
        var hostBot = new SimpleBot(5);
        Assert.True(host.Start(4242));

        int round = -1;
        MatchPhase phase = default;
        Pump(host, clients, () =>
        {
            Match match = host.Session!.Match;
            if (!match.Player(host.LocalPlayer).IsOut && (match.Round != round || match.Phase != phase))
            {
                round = match.Round;
                phase = match.Phase;
                if (phase == MatchPhase.Planning) hostBot.Plan(match, host.LocalPlayer, host.Send);
                else if (phase == MatchPhase.Draft) hostBot.Draft(match, host.LocalPlayer, host.Send);
            }
            foreach (Puppet puppet in puppets) puppet.Act();
            return match.Phase == MatchPhase.Finished
                && clients.All(c => c.Session is not null && c.Session.Applied == host.Session.Applied);
        });

        Assert.False(host.Desynced);
        foreach (GameClient client in clients)
        {
            Assert.False(client.Desynced);
            Assert.Equal(host.Session!.StateHash(), client.Session!.StateHash());
            Assert.Equal(4, client.Players.Length);
            client.Close();
        }
        Assert.True(host.Session!.Match.Round > 1);
    }

    [Fact]
    public void A_bot_takes_over_from_a_guest_who_leaves()
    {
        var (host, clients) = Lobby(2, 0);
        using var _ = host;
        var stays = new Puppet(clients[0]);
        Assert.True(host.Start(31));

        // The second guest never does anything, then drops during the first battle.
        Pump(host, clients, () =>
        {
            stays.Act();
            if (host.Session!.Match.Phase == MatchPhase.Planning && host.Session.Match.Round == 1 && !host.Session.IsReady(host.LocalPlayer))
                host.Send(Command.Ready(host.LocalPlayer));
            return host.Session.Match.Phase == MatchPhase.Battle && clients[1].Session?.Match.Phase == MatchPhase.Battle;
        });
        clients[1].Close();

        var hostBot = new SimpleBot(8);
        int round = 1;
        MatchPhase phase = MatchPhase.Battle;
        Pump(host, new[] { clients[0] }, () =>
        {
            Match match = host.Session!.Match;
            if (!match.Player(host.LocalPlayer).IsOut && (match.Round != round || match.Phase != phase))
            {
                round = match.Round;
                phase = match.Phase;
                if (phase == MatchPhase.Planning) hostBot.Plan(match, host.LocalPlayer, host.Send);
                else if (phase == MatchPhase.Draft) hostBot.Draft(match, host.LocalPlayer, host.Send);
            }
            stays.Act();
            return match.Phase == MatchPhase.Finished && clients[0].Session!.Applied == host.Session.Applied;
        });

        Assert.True(host.Players[2].Bot);
        Assert.True(clients[0].Players[2].Bot);
        Assert.Contains(host.Notices, line => line.Contains("Guest 2"));
        Assert.False(host.Desynced);
        Assert.Equal(host.Session!.StateHash(), clients[0].Session!.StateHash());
        clients[0].Close();
    }

    [Fact]
    public void A_guest_cannot_speak_for_another_player_or_for_the_host()
    {
        var (host, clients) = Lobby(1, 0);
        using var _ = host;
        Assert.True(host.Start(3));
        Pump(host, clients, () => clients[0].Session is not null);

        // The client link itself refuses; go under it to check the host does too.
        clients[0].Send(Command.Ready(0));
        clients[0].Send(Command.StartBattle());
        for (int i = 0; i < 200; i++)
        {
            host.Poll(0.01);
            clients[0].Poll(0.01);
            if (i % 20 == 0) Thread.Sleep(1);
        }
        Assert.False(host.Session!.IsReady(0));
        Assert.Equal(MatchPhase.Planning, host.Session.Match.Phase);
        clients[0].Close();
    }

    [Fact]
    public void Playing_alone_needs_no_network()
    {
        using var host = new GameHost(Game, DataHash, "Solo");
        host.AddSlot(SlotKind.Bot);
        host.AddSlot(SlotKind.Bot);
        Assert.True(host.Start(9));
        Assert.False(host.HasRemotePlayers);
        host.Speed = 8;

        var bot = new SimpleBot(2);
        int round = -1;
        MatchPhase phase = default;
        Pump(host, Array.Empty<GameLink>(), () =>
        {
            Match match = host.Session!.Match;
            if (!match.Player(0).IsOut && (match.Round != round || match.Phase != phase))
            {
                round = match.Round;
                phase = match.Phase;
                if (phase == MatchPhase.Planning) bot.Plan(match, 0, host.Send);
                else if (phase == MatchPhase.Draft) bot.Draft(match, 0, host.Send);
            }
            return match.Phase == MatchPhase.Finished;
        });
        Assert.Equal(0.0, host.TimeLeft);
    }
}
