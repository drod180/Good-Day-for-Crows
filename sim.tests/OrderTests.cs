using Crows.Sim;
using Xunit;

namespace Crows.Sim.Tests;

public class OrderTests
{
    private static readonly GameData Game = TestData.Game;

    private static Battle Duel(ulong seed = 1)
    {
        var battle = new Battle(Game.Units, seed);
        battle.AddSquad(0, 1, Game.UnitIndex("men_at_arms"), battle.Home(0));
        battle.AddSquad(1, 1, Game.UnitIndex("orc_warriors"), battle.Home(1));
        return battle;
    }

    private static Fix DistanceFromHome(Battle battle, int owner)
    {
        Fix total = Fix.Zero;
        int count = 0;
        foreach (var unit in battle.Units)
        {
            if (unit.Owner != owner || !unit.Alive) continue;
            total += (unit.Position - battle.Home(owner)).Length;
            count++;
        }
        return total / Fix.FromInt(count);
    }

    [Fact]
    public void An_order_waits_for_the_command_beat()
    {
        var battle = Duel();
        battle.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
        battle.Step(); // tick 0 is a beat: both hold

        battle.QueueOrder(0, 1, Order.Advance, Direction.Ahead);
        Assert.Equal(Order.Hold, battle.Banner(0, 1).Order);
        Assert.True(battle.Banner(0, 1).HasPending);

        while (battle.Tick < Battle.BeatTicks) battle.Step();
        Assert.Equal(Order.Hold, battle.Banner(0, 1).Order);
        Assert.True(DistanceFromHome(battle, 0) < Fix.FromInt(3), "a holding banner stays put");

        battle.Step(); // the beat
        Assert.Equal(Order.Advance, battle.Banner(0, 1).Order);
        Assert.False(battle.Banner(0, 1).HasPending);

        for (int i = 0; i < 100; i++) battle.Step();
        Assert.True(DistanceFromHome(battle, 0) > Fix.FromInt(8), "an advancing banner leaves home");
    }

    [Fact]
    public void A_later_order_replaces_an_earlier_one_before_the_beat()
    {
        var battle = Duel();
        battle.Step();
        battle.QueueOrder(0, 1, Order.Hold, Direction.Left);
        battle.QueueOrder(0, 1, Order.FallBack, Direction.Right);
        while (battle.Tick <= Battle.BeatTicks) battle.Step();
        Assert.Equal(Order.FallBack, battle.Banner(0, 1).Order);
        Assert.Equal(Direction.Right, battle.Banner(0, 1).Direction);
    }

    [Fact]
    public void Fall_back_returns_a_banner_to_its_base()
    {
        var battle = Duel();
        battle.QueueOrder(0, 1, Order.Advance, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
        while (battle.Tick < Battle.BeatTicks) battle.Step();
        Fix advanced = DistanceFromHome(battle, 0);
        Assert.True(advanced > Fix.FromInt(10));

        battle.QueueOrder(0, 1, Order.FallBack, Direction.Ahead);
        while (battle.Tick < Battle.BeatTicks * 2) battle.Step();
        Assert.True(DistanceFromHome(battle, 0) < advanced);
    }

    [Fact]
    public void Left_and_right_take_different_routes()
    {
        Fix AverageY(Direction direction)
        {
            var battle = Duel();
            battle.QueueOrder(0, 1, Order.Advance, direction);
            battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
            for (int i = 0; i < 200; i++) battle.Step();
            Fix total = Fix.Zero;
            int count = 0;
            foreach (var unit in battle.Units)
                if (unit.Owner == 0) { total += unit.Position.Y; count++; }
            return total / Fix.FromInt(count);
        }

        Fix left = AverageY(Direction.Left), right = AverageY(Direction.Right), ahead = AverageY(Direction.Ahead);
        Assert.True(left < -Fix.FromInt(3) || left > Fix.FromInt(3), "left swings wide");
        Assert.True((left > Fix.Zero) != (right > Fix.Zero), "left and right go opposite ways");
        Assert.True(ahead > -Fix.One && ahead < Fix.One, "ahead goes straight");
    }

    [Fact]
    public void The_ring_starts_wide_and_closes_on_the_centre()
    {
        Assert.Equal(Fix.FromInt(Battle.RingStartRadius), Battle.RingRadiusAt(0));
        Assert.Equal(Fix.FromInt(Battle.RingStartRadius), Battle.RingRadiusAt(Battle.RingStartTick));
        Assert.Equal(Fix.FromInt(Battle.RingClosedRadius), Battle.RingRadiusAt(Battle.RingClosedTick));
        Fix mid = Battle.RingRadiusAt((Battle.RingStartTick + Battle.RingClosedTick) / 2);
        Assert.Equal(Fix.FromInt((Battle.RingStartRadius + Battle.RingClosedRadius) / 2), mid);
    }

    [Fact]
    public void Armies_that_only_hold_are_still_brought_together_and_finished()
    {
        var battle = Duel();
        battle.QueueOrder(0, 1, Order.Hold, Direction.AllAround);
        battle.QueueOrder(1, 1, Order.Hold, Direction.AllAround);

        while (battle.Tick < Battle.RingClosedTick) battle.Step();
        Fix limit = Fix.FromInt(Battle.RingClosedRadius + 2);
        foreach (var unit in battle.Units)
            if (unit.Alive) Assert.True(unit.Position.Length <= limit, "holders are walked inside the ring");

        while (battle.Winner is null && battle.Tick < 180 * Battle.TicksPerSecond) battle.Step();
        Assert.NotNull(battle.Winner);
    }

    [Fact]
    public void Kills_and_eliminations_are_recorded()
    {
        var battle = Duel(4);
        while (battle.Winner is null && battle.Tick < 180 * Battle.TicksPerSecond) battle.Step();
        int winner = battle.Winner!.Value;
        Assert.True(winner >= 0, "one army should be left in an open fight");
        int loser = 1 - winner;
        Assert.Equal(12, battle.Kills(winner));
        Assert.Equal(-1, battle.EliminatedAtTick(winner));
        Assert.True(battle.EliminatedAtTick(loser) > 0);
    }
}

public class ScaleTests
{
    private static readonly GameData Game = TestData.Game;

    internal static Battle FullLobby(ulong seed, int players = 8)
    {
        string[] mix = { "levy_spearmen", "bone_thralls", "goblin_rabble", "men_at_arms", "orc_warriors", "longbowmen" };
        var battle = new Battle(Game.Units, seed, players);
        for (int p = 0; p < players; p++)
        {
            FixVec2 home = battle.Home(p);
            for (int s = 0; s < 6; s++)
            {
                var offset = FixVec2.FromInts((s % 3 - 1) * 7, (s / 3) * 6 - 3);
                battle.AddSquad(p, s % 3, Game.UnitIndex(mix[s]), home + offset);
            }
            battle.QueueOrder(p, 0, Order.Advance, Direction.Left);
            battle.QueueOrder(p, 1, Order.Advance, Direction.Ahead);
            battle.QueueOrder(p, 2, Order.Advance, Direction.Right);
        }
        return battle;
    }

    [Fact]
    public void The_grid_finds_the_same_enemy_as_a_full_search()
    {
        var battle = FullLobby(11);
        Fix[] radii = { Fix.FromInt(3), Fix.FromInt(10), Fix.FromInt(30), Fix.FromInt(200) };

        for (int round = 0; round < 12; round++)
        {
            battle.RebuildGridForTest();
            for (int i = 0; i < battle.UnitCount; i++)
            {
                if (!battle.Units[i].Alive) continue;
                foreach (Fix radius in radii)
                {
                    int fast = battle.NearestEnemy(i, radius, out Fix fastDistance);
                    int slow = battle.NearestEnemyBruteForce(i, radius, out Fix slowDistance);
                    Assert.Equal(slow, fast);
                    if (slow >= 0) Assert.Equal(slowDistance, fastDistance);
                }
            }
            for (int t = 0; t < 100; t++) battle.Step();
        }
    }

    [Fact]
    public void An_eight_player_battle_is_deterministic_and_ends()
    {
        var first = FullLobby(2024);
        var second = FullLobby(2024);
        while (first.Winner is null && first.Tick < 240 * Battle.TicksPerSecond)
        {
            first.Step();
            second.Step();
            if (first.Tick % 20 == 0) Assert.Equal(first.StateHash(), second.StateHash());
        }
        Assert.NotNull(first.Winner);
        Assert.Equal(first.StateHash(), second.StateHash());

        int standing = Enumerable.Range(0, 8).Count(p => first.EliminatedAtTick(p) == -1);
        Assert.True(standing <= 1);
    }

    [Fact]
    public void Every_seat_is_the_same_distance_from_the_centre()
    {
        for (int players = 2; players <= 8; players++)
        {
            var battle = new Battle(Game.Units, 1, players);
            for (int p = 0; p < players; p++)
            {
                Fix distance = battle.Home(p).Length;
                Assert.True(distance > Fix.FromRatio(4499, 100) && distance < Fix.FromRatio(4501, 100));
            }
        }
    }
}
