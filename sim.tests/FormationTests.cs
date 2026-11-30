using Crows.Sim;
using Xunit;

namespace Crows.Sim.Tests;

public class FormationTests
{
    private static readonly GameData Game = TestData.Game;

    /// <summary>Player 0 marches goblins at a distant, holding enemy; returns how wide and deep they end up.</summary>
    private static Battle March(Formation formation, int ticks = 150)
    {
        var battle = new Battle(Game.Units, 7);
        battle.AddSquad(0, 1, Game.UnitIndex("goblin_rabble"), battle.Home(0));
        battle.AddSquad(1, 1, Game.UnitIndex("men_at_arms"), battle.Home(1));
        battle.QueueOrder(0, 1, Order.Advance, Direction.Ahead);
        battle.QueueFormation(0, 1, formation);
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
        for (int i = 0; i < ticks; i++) battle.Step();
        return battle;
    }

    private static Fix Width(Battle battle, int owner)
    {
        Fix min = Fix.FromInt(1000), max = Fix.FromInt(-1000);
        foreach (var unit in battle.Units)
        {
            if (unit.Owner != owner || !unit.Alive) continue;
            if (unit.Position.Y < min) min = unit.Position.Y;
            if (unit.Position.Y > max) max = unit.Position.Y;
        }
        return max - min;
    }

    [Theory]
    [InlineData(Formation.Line)]
    [InlineData(Formation.Wedge)]
    [InlineData(Formation.ShieldWall)]
    [InlineData(Formation.Loose)]
    public void Slots_are_distinct_and_centred_across_the_front(Formation formation)
    {
        foreach (int count in new[] { 1, 5, 12, 30 })
        {
            var seen = new HashSet<(long, long)>();
            Fix lateralSum = Fix.Zero;
            for (int rank = 0; rank < count; rank++)
            {
                Battle.SlotOffset(formation, rank, count, out Fix lateral, out Fix depth);
                Assert.True(seen.Add((lateral.Raw, depth.Raw)), $"{formation}: two soldiers share a slot");
                lateralSum += lateral;
            }
            Assert.Equal(Fix.Zero, lateralSum);
        }
    }

    [Fact]
    public void A_line_marches_wide_a_shield_wall_tight_and_loose_order_widest()
    {
        Fix line = Width(March(Formation.Line), 0);
        Fix wall = Width(March(Formation.ShieldWall), 0);
        Fix loose = Width(March(Formation.Loose), 0);

        Assert.True(line > Fix.FromInt(11), $"line was {line} wide");
        Assert.True(wall < Fix.FromInt(8), $"shield wall was {wall} wide");
        Assert.True(loose > line + Fix.FromInt(2), $"loose was {loose} wide, line {line}");
    }

    [Fact]
    public void A_wedge_marches_point_first()
    {
        var battle = March(Formation.Wedge);
        // Player 0 marches from +x toward the centre, so the smallest x is the front.
        var xs = new List<Fix>();
        foreach (var unit in battle.Units)
            if (unit.Owner == 0 && unit.Alive) xs.Add(unit.Position.X);
        xs.Sort();
        Assert.True(xs[1] - xs[0] >= Fix.FromRatio(1, 2), "one soldier leads the wedge");
    }

    [Fact]
    public void A_shield_wall_is_slower_than_a_line()
    {
        Fix Travelled(Formation formation)
        {
            var battle = March(formation, 100);
            Fix total = Fix.Zero;
            int count = 0;
            foreach (var unit in battle.Units)
                if (unit.Owner == 0) { total += battle.Home(0).X - unit.Position.X; count++; }
            return total / Fix.FromInt(count);
        }

        Fix line = Travelled(Formation.Line), wall = Travelled(Formation.ShieldWall);
        Assert.True(wall < line * Fix.FromRatio(9, 10), $"wall went {wall}, line {line}");
        Assert.True(wall > line * Fix.FromRatio(6, 10), $"wall went {wall}, line {line}");
    }

    [Fact]
    public void A_shield_wall_takes_half_damage_from_missiles()
    {
        int HealthLeft(Formation formation)
        {
            var battle = new Battle(Game.Units, 3);
            battle.AddSquad(0, 1, Game.UnitIndex("longbowmen"), battle.Home(0));
            battle.AddSquad(1, 1, Game.UnitIndex("men_at_arms"), battle.Home(0) + FixVec2.FromInts(-14, 0));
            battle.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
            battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
            battle.QueueFormation(1, 1, formation);
            for (int i = 0; i < 80; i++) battle.Step();

            int health = 0;
            foreach (var unit in battle.Units)
                if (unit.Owner == 1) health += unit.Health;
            return health;
        }

        int full = 12 * Game.Unit("men_at_arms").Health;
        int lostInLine = full - HealthLeft(Formation.Line);
        int lostInWall = full - HealthLeft(Formation.ShieldWall);
        Assert.True(lostInLine > 0);
        // Not exactly half: a blow that kills in the line wastes its surplus.
        Assert.True(lostInWall * 10 >= lostInLine * 4 && lostInWall * 10 <= lostInLine * 6,
            $"line lost {lostInLine}, wall lost {lostInWall}");
    }

    [Fact]
    public void A_formation_waits_for_the_command_beat_and_counts_as_a_change()
    {
        var battle = new Battle(Game.Units, 1);
        battle.AddSquad(0, 1, Game.UnitIndex("men_at_arms"), battle.Home(0));
        battle.AddSquad(1, 1, Game.UnitIndex("orc_warriors"), battle.Home(1));
        battle.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
        battle.QueueFormation(0, 1, Formation.ShieldWall);
        battle.Step();

        Assert.Equal(Formation.ShieldWall, battle.Banner(0, 1).Formation);
        Assert.Equal(0, battle.FormationChanges(0, 1)); // the opening formation is free

        battle.QueueFormation(0, 1, Formation.Wedge);
        while (battle.Tick < Battle.BeatTicks) battle.Step();
        Assert.Equal(Formation.ShieldWall, battle.Banner(0, 1).Formation);

        battle.Step();
        Assert.Equal(Formation.Wedge, battle.Banner(0, 1).Formation);
        Assert.Equal(1, battle.FormationChanges(0, 1));

        battle.QueueFormation(0, 1, Formation.Wedge); // asking for the same again is not a change
        while (battle.Tick <= Battle.BeatTicks * 2) battle.Step();
        Assert.Equal(1, battle.FormationChanges(0, 1));
    }

    [Fact]
    public void Battles_with_formations_are_deterministic_and_the_formation_is_in_the_hash()
    {
        Battle Build(Formation vanguard)
        {
            var battle = ScaleTests.FullLobby(99, 4);
            for (int p = 0; p < 4; p++)
            {
                battle.QueueFormation(p, 0, vanguard);
                battle.QueueFormation(p, 1, Formation.ShieldWall);
                battle.QueueFormation(p, 2, Formation.Loose);
            }
            return battle;
        }

        var first = Build(Formation.Wedge);
        var second = Build(Formation.Wedge);
        var other = Build(Formation.Line);
        first.Step();
        second.Step();
        other.Step();
        Assert.NotEqual(first.StateHash(), other.StateHash());

        while (first.Winner is null && first.Tick < 240 * Battle.TicksPerSecond)
        {
            first.Step();
            second.Step();
            if (first.Tick % 20 == 0) Assert.Equal(first.StateHash(), second.StateHash());
        }
        Assert.NotNull(first.Winner);
        Assert.Equal(first.StateHash(), second.StateHash());
    }
}
