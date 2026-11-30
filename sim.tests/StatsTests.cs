using Crows.Sim;
using Xunit;

namespace Crows.Sim.Tests;

public class StatsTests
{
    private static readonly GameData Game = TestData.Game;

    private static Battle Duel(ulong seed = 4)
    {
        var battle = new Battle(Game.Units, seed);
        battle.AddSquad(0, 1, Game.UnitIndex("men_at_arms"), battle.Home(0));
        battle.AddSquad(1, 1, Game.UnitIndex("orc_warriors"), battle.Home(1));
        return battle;
    }

    private static void RunToEnd(Battle battle)
    {
        while (battle.Winner is null && battle.Tick < 180 * Battle.TicksPerSecond) battle.Step();
    }

    [Fact]
    public void A_full_squad_is_worth_exactly_its_supply()
    {
        var battle = new Battle(Game.Units, 1);
        foreach (var def in Game.Units)
            Assert.Equal(0, def.Supply * battle.ValueScale % def.SquadSize);

        battle.AddSquad(0, 0, Game.UnitIndex("goblin_rabble"), battle.Home(0));
        battle.AddSquad(0, 2, Game.UnitIndex("troll"), battle.Home(0));
        Assert.Equal((2 + 5) * battle.ValueScale, battle.FieldedValue(0));
        Assert.Equal(battle.FieldedValue(0), battle.AliveValue(0));
        Assert.Equal(100, battle.PercentOfSupply(0, battle.AliveValue(0)));
    }

    [Fact]
    public void Kills_deaths_and_squads_add_up_after_a_duel()
    {
        var battle = Duel();
        RunToEnd(battle);
        int winner = battle.Winner!.Value;
        Assert.True(winner >= 0);
        int loser = 1 - winner;

        // Every soldier of the losing squad died, and every death is somebody's kill or the crows'.
        Assert.Equal(12, battle.DeathCount(loser, 1));
        Assert.Equal(battle.FieldedValue(loser), battle.DeathValue(loser, 1));
        Assert.Equal(0L, battle.AliveValue(loser));
        Assert.True(battle.KillCount(winner, 1) <= 12);
        Assert.Equal(battle.Kills(winner), battle.KillCount(winner, 1));
        Assert.Equal(battle.KillValue(winner), battle.KillValue(winner, 1));

        // Kills split by order and direction sum to the banner's total.
        for (int owner = 0; owner < 2; owner++)
        {
            int count = 0;
            long value = 0;
            foreach (Order order in Enum.GetValues<Order>())
                foreach (Direction direction in Enum.GetValues<Direction>())
                {
                    count += battle.KillCountUnder(owner, 1, order, direction);
                    value += battle.KillValueUnder(owner, 1, order, direction);
                }
            Assert.Equal(battle.KillCount(owner, 1), count);
            Assert.Equal(battle.KillValue(owner, 1), value);

            // Both squads here are line infantry, so that role made every kill.
            int line = Array.IndexOf(GameData.Roles, "line");
            Assert.Equal(battle.KillValue(owner), battle.KillValueByRole(owner, line));
        }

        // The default order is Advance, all around.
        Assert.Equal(battle.KillCount(winner, 1), battle.KillCountUnder(winner, 1, Order.Advance, Direction.AllAround));

        Assert.Equal(2, battle.SquadCount);
        SquadRecord lost = battle.Squad(loser);
        Assert.Equal(loser, lost.Owner);
        Assert.Equal(0, lost.Alive);
        Assert.Equal(battle.EliminatedAtTick(loser), lost.DestroyedAtTick);
        Assert.Equal(0, battle.SquadsAlive(loser, 1));
        Assert.Equal(1, battle.SquadsAlive(winner, 1));
        Assert.Equal(-1, battle.Squad(winner).DestroyedAtTick);
    }

    [Fact]
    public void The_first_kill_is_recorded_once()
    {
        var battle = Duel();
        Assert.Equal(-1, battle.FirstKillUnit);
        Assert.Equal(-1, battle.FirstKillOwner);

        while (battle.FirstKillUnit < 0 && battle.Tick < 180 * Battle.TicksPerSecond) battle.Step();
        int unit = battle.FirstKillUnit, tick = battle.FirstKillTick, owner = battle.FirstKillOwner;
        Assert.True(unit >= 0);
        Assert.Equal(battle.Tick - 1, tick);
        Assert.True(battle.Kills(owner) >= 1);

        RunToEnd(battle);
        Assert.Equal(unit, battle.FirstKillUnit);
        Assert.Equal(tick, battle.FirstKillTick);
    }

    [Fact]
    public void Time_holding_in_contact_is_counted_for_the_holder_only()
    {
        var battle = Duel();
        battle.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.Advance, Direction.Ahead);
        RunToEnd(battle);

        Assert.True(battle.HoldContactTicks(0, 1) > Battle.TicksPerSecond, "the holder fought for more than a second");
        Assert.Equal(0, battle.HoldContactTicks(1, 1));
        Assert.Equal(0, battle.HoldContactTicks(0, 0));
    }

    [Fact]
    public void Order_changes_ignore_the_opening_orders_and_repeats()
    {
        var battle = Duel();
        battle.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
        battle.Step();
        Assert.Equal(0, battle.OrderChanges(0, 1));

        battle.QueueOrder(0, 1, Order.Hold, Direction.Ahead); // the same order again
        while (battle.Tick <= Battle.BeatTicks) battle.Step();
        Assert.Equal(0, battle.OrderChanges(0, 1));

        battle.QueueOrder(0, 1, Order.Hold, Direction.Left); // a new direction is a change
        while (battle.Tick <= Battle.BeatTicks * 2) battle.Step();
        Assert.Equal(1, battle.OrderChanges(0, 1));

        battle.QueueOrder(0, 1, Order.Advance, Direction.Right);
        battle.QueueOrder(0, 1, Order.FallBack, Direction.Left); // replaced before the beat: one change, not two
        while (battle.Tick <= Battle.BeatTicks * 3) battle.Step();
        Assert.Equal(2, battle.OrderChanges(0, 1));
        Assert.Equal(0, battle.OrderChanges(1, 1));
    }

    [Fact]
    public void Soldiers_in_an_enemy_zone_and_a_fall_back_afterwards_are_recorded()
    {
        var battle = new Battle(Game.Units, 5, 3);
        int knights = Game.UnitIndex("knights");
        // Player 0's raiders start inside player 1's deployment zone; player 1's own army is elsewhere.
        battle.AddSquad(0, 0, knights, battle.Home(1));
        battle.AddSquad(0, 1, knights, battle.Home(0));
        battle.AddSquad(1, 1, Game.UnitIndex("levy_spearmen"), battle.Home(2));
        battle.AddSquad(2, 1, Game.UnitIndex("levy_spearmen"), battle.Home(2) + FixVec2.FromInts(8, 0));
        for (int p = 0; p < 3; p++)
            for (int b = 0; b < 3; b++)
                battle.QueueOrder(p, b, Order.Hold, Direction.Ahead);
        battle.Step();

        Assert.Equal(0, battle.ReachedEnemyZoneTick(0, 0));
        Assert.Equal(-1, battle.ReachedEnemyZoneTick(0, 1));
        Assert.Equal(battle.FieldedValue(0) / 2, battle.PeakValueInEnemyZone(0));
        Assert.Equal(50, battle.PercentOfSupply(0, battle.PeakValueInEnemyZone(0)));
        Assert.False(battle.FellBackAfterZone(0, 0));

        battle.QueueOrder(0, 0, Order.FallBack, Direction.Ahead);
        battle.QueueOrder(0, 1, Order.FallBack, Direction.Ahead);
        while (battle.Tick <= Battle.BeatTicks) battle.Step();
        Assert.True(battle.FellBackAfterZone(0, 0));
        Assert.False(battle.FellBackAfterZone(0, 1), "a banner that never reached a zone has not raided");
    }

    [Fact]
    public void Soldiers_in_the_centre_are_counted_at_the_thirty_second_mark()
    {
        var battle = new Battle(Game.Units, 6);
        battle.AddSquad(0, 1, Game.UnitIndex("men_at_arms"), FixVec2.Zero);
        battle.AddSquad(1, 1, Game.UnitIndex("orc_warriors"), battle.Home(1));
        battle.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);

        while (battle.Tick < Battle.CentreMarkTick) battle.Step();
        Assert.Equal(0, battle.CentreCountAtMark(0));
        battle.Step();
        Assert.Equal(12, battle.CentreCountAtMark(0));
        Assert.Equal(0, battle.CentreCountAtMark(1));

        for (int i = 0; i < 40; i++) battle.Step();
        Assert.Equal(12, battle.CentreCountAtMark(0)); // counted once, at the mark
    }
}
