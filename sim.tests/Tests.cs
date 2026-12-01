using Crows.Sim;
using Xunit;

namespace Crows.Sim.Tests;

internal static class TestData
{
    public static string Directory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "data", "units.json")))
            dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("data folder not found"), "data");
    }

    public static readonly GameData Game = GameData.Load(Directory());
}

public class FixTests
{
    [Fact]
    public void Arithmetic_is_exact_for_whole_numbers()
    {
        Fix six = Fix.FromInt(6), four = Fix.FromInt(4);
        Assert.Equal(Fix.FromInt(10), six + four);
        Assert.Equal(Fix.FromInt(2), six - four);
        Assert.Equal(Fix.FromInt(24), six * four);
        Assert.Equal(Fix.FromRatio(3, 2), six / four);
        Assert.Equal(Fix.FromInt(-6), -six);
    }

    [Fact]
    public void Multiplying_handles_fractions_and_negatives()
    {
        Assert.Equal(Fix.FromInt(3), Fix.FromInt(6) * Fix.FromRatio(1, 2));
        Assert.Equal(Fix.FromInt(-3), Fix.FromInt(-6) * Fix.FromRatio(1, 2));
        Assert.Equal(Fix.FromRatio(1, 4), Fix.FromRatio(1, 2) * Fix.FromRatio(1, 2));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(4, 2)]
    [InlineData(144, 12)]
    [InlineData(1_000_000, 1000)]
    public void Sqrt_of_perfect_squares_is_exact(int value, int root)
    {
        Assert.Equal(Fix.FromInt(root), Fix.Sqrt(Fix.FromInt(value)));
    }

    [Fact]
    public void Sqrt_of_two_is_within_one_step()
    {
        long raw = Fix.Sqrt(Fix.FromInt(2)).Raw;
        long expected = (long)(Math.Sqrt(2) * Fix.OneRaw);
        Assert.InRange(raw, expected - 1, expected + 1);
    }

    [Fact]
    public void Vector_length_uses_fixed_point()
    {
        Assert.Equal(Fix.FromInt(5), FixVec2.FromInts(3, 4).Length);
    }
}

public class DetRandomTests
{
    [Fact]
    public void Same_seed_gives_same_sequence()
    {
        var a = new DetRandom(42);
        var b = new DetRandom(42);
        for (int i = 0; i < 1000; i++) Assert.Equal(a.NextUInt(), b.NextUInt());
    }

    [Fact]
    public void Different_seeds_give_different_sequences()
    {
        var a = new DetRandom(1);
        var b = new DetRandom(2);
        int same = 0;
        for (int i = 0; i < 100; i++) if (a.NextUInt() == b.NextUInt()) same++;
        Assert.True(same < 5);
    }

    [Fact]
    public void Sequence_is_pinned()
    {
        // If this ever changes, every saved replay stops matching.
        // Expected values come from an independent PCG32 implementation.
        var rng = new DetRandom(12345);
        Assert.Equal(1411482639u, rng.NextUInt());
        Assert.Equal(3165192603u, rng.NextUInt());
        Assert.Equal(3360792183u, rng.NextUInt());
    }

    [Fact]
    public void NextInt_and_NextFix01_stay_in_range()
    {
        var rng = new DetRandom(7);
        for (int i = 0; i < 10_000; i++)
        {
            Assert.InRange(rng.NextInt(6), 0, 5);
            Fix f = rng.NextFix01();
            Assert.True(f >= Fix.Zero && f < Fix.One);
        }
    }
}

public class GameDataTests
{
    [Fact]
    public void Data_loads_and_validates()
    {
        Assert.Empty(TestData.Game.Validate());
    }

    [Fact]
    public void Counts_match_the_design_doc()
    {
        var game = TestData.Game;
        Assert.Equal(18, game.Units.Length);
        Assert.Equal(3, game.Units.Count(u => u.Common));
        Assert.Equal(30, game.Missions.Length);
        Assert.Equal(11, game.Missions.Count(m => m.Shape == "graded"));
        Assert.Equal(9, game.Missions.Count(m => m.Shape == "all_or_nothing"));
        Assert.Equal(5, game.Missions.Count(m => m.Shape == "multi_part"));
        Assert.Equal(5, game.Missions.Count(m => m.Shape == "campaign"));
        Assert.Equal(28, game.Offers.Upgrades.Length);
        Assert.Equal(25, game.Offers.Doctrines.Length);
        Assert.Equal(12, game.Offers.Relics.Length);
        Assert.Equal(6, game.Offers.Heroes.Length);
    }

    [Fact]
    public void Starting_army_is_twelve_supply()
    {
        Assert.Equal(12, TestData.Game.Units.Where(u => u.Common).Sum(u => u.Supply * 2));
    }

    [Fact]
    public void Enums_parse_from_snake_case()
    {
        Assert.Equal(UnitRange.VeryLong, TestData.Game.Unit("trebuchet").Range);
        Assert.Equal(UnitSpeed.VeryFast, TestData.Game.Unit("wolf_riders").Speed);
    }
}

public class BattleTests
{
    private static Battle LevyVersusGoblins(ulong seed)
    {
        var game = TestData.Game;
        var battle = new Battle(game.Units, seed);
        battle.AddSquad(0, game.UnitIndex("levy_spearmen"), FixVec2.FromInts(-15, 0));
        battle.AddSquad(1, game.UnitIndex("goblin_rabble"), FixVec2.FromInts(15, 0));
        return battle;
    }

    private static List<ulong> RunToEnd(Battle battle, int maxTicks = 20 * 120)
    {
        var hashes = new List<ulong> { battle.StateHash() };
        while (battle.Winner is null && battle.Tick < maxTicks)
        {
            battle.Step();
            hashes.Add(battle.StateHash());
        }
        return hashes;
    }

    [Fact]
    public void Squads_spawn_at_full_size()
    {
        var battle = LevyVersusGoblins(1);
        Assert.Equal(20, battle.AliveCount(0));
        Assert.Equal(30, battle.AliveCount(1));
    }

    [Fact]
    public void Two_runs_with_the_same_seed_match_on_every_tick()
    {
        var first = RunToEnd(LevyVersusGoblins(99));
        var second = RunToEnd(LevyVersusGoblins(99));
        Assert.Equal(first, second);
    }

    [Fact]
    public void A_different_seed_changes_the_state()
    {
        Assert.NotEqual(LevyVersusGoblins(1).StateHash(), LevyVersusGoblins(2).StateHash());
    }

    [Fact]
    public void Battle_is_fought_to_the_last_man()
    {
        var battle = LevyVersusGoblins(5);
        RunToEnd(battle);
        Assert.NotNull(battle.Winner);
        int winner = battle.Winner!.Value;
        Assert.True(winner is 0 or 1);
        Assert.True(battle.AliveCount(winner) > 0);
        Assert.Equal(0, battle.AliveCount(1 - winner));
    }

    [Fact]
    public void Units_close_the_distance_before_fighting()
    {
        var battle = LevyVersusGoblins(3);
        for (int i = 0; i < 40; i++) battle.Step();
        Assert.Equal(20, battle.AliveCount(0));
        Assert.Equal(30, battle.AliveCount(1));
        foreach (var unit in battle.Units)
            Assert.True(unit.Owner == 0 ? unit.Position.X > Fix.FromInt(-18) : unit.Position.X < Fix.FromInt(18));
    }

    [Fact]
    public void Ranged_units_strike_from_a_distance()
    {
        var game = TestData.Game;
        var battle = new Battle(game.Units, 8);
        battle.AddSquad(0, game.UnitIndex("longbowmen"), FixVec2.FromInts(-10, 0));
        battle.AddSquad(1, game.UnitIndex("bone_thralls"), FixVec2.FromInts(10, 0));
        for (int i = 0; i < 80; i++) battle.Step();
        Assert.True(battle.AliveCount(1) < 24, "thralls should take losses before reaching the archers");
        Assert.Equal(12, battle.AliveCount(0));
    }
}
