using Crows.Sim;
using Xunit;

namespace Crows.Sim.Tests;

/// <summary>Rules added by the balance pass, and the bugs it turned up.</summary>
public class BalanceTests
{
    private static readonly GameData Game = TestData.Game;

    private static MissionDef Mission(string id) => Array.Find(Game.Missions, m => m.Id == id)!;

    [Fact]
    public void A_battle_nobody_survives_can_still_be_scored()
    {
        // Both armies falling on the same tick leaves no winner. Scoring must cope: it once
        // threw here, and a battle that cannot be scored never ends.
        var battle = new Battle(Game.Units, 1);
        Assert.Equal(-1, battle.Winner);
        foreach (MissionDef mission in Game.Missions)
        {
            MissionResult result = MissionScoring.Score(mission, battle, 0, Direction.Ahead);
            Assert.Equal(mission.Id, result.MissionId);
        }
        Assert.Equal(0, MissionScoring.Score(Mission("last_man_standing"), battle, 0, Direction.Ahead).Seals);
    }

    [Fact]
    public void Whole_matches_between_bots_always_finish()
    {
        for (ulong seed = 15; seed < 19; seed++) // 17 is the seed that used to hang
        {
            Match match = SimpleBot.PlayMatch(Game, 4, seed);
            Assert.Equal(MatchPhase.Finished, match.Phase);
            Assert.True(match.Round < 30, "a match should not drag on");
        }
    }

    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 1)]
    [InlineData(4, 2)]
    [InlineData(5, 2)]
    [InlineData(8, 4)]
    public void Not_one_step_back_asks_for_half_the_field(int players, int needed)
    {
        Assert.Equal(needed, MissionScoring.HalfTheField(new Battle(Game.Units, 1, players)));
    }

    [Fact]
    public void A_battered_base_fields_more_supply()
    {
        var match = new Match(Game, 2, 1);
        int cap = match.SupplyCap(0);
        Assert.Equal(0, match.RallySupply(0));

        match.Player(0).BaseHealth -= match.Rules.BaseLossPerRallySupply * 2 + 1;
        Assert.Equal(2, match.RallySupply(0));
        Assert.Equal(cap + 2, match.SupplyCap(0));
        Assert.Equal(cap, match.SupplyCap(1));

        match.Player(0).BaseHealth = 1;
        Assert.Equal(match.Rules.MaxRallySupply, match.RallySupply(0));
    }

    [Fact]
    public void Missiles_fire_slower_than_blades_swing()
    {
        // Bowmen strike from far away, so they strike less often: a line that walks into
        // them has to arrive with something left.
        var battle = new Battle(Game.Units, 3);
        battle.AddSquad(0, Game.UnitIndex("longbowmen"), FixVec2.FromInts(-7, 0));
        battle.AddSquad(1, Game.UnitIndex("men_at_arms"), FixVec2.FromInts(7, 0));
        while (battle.Winner is null && battle.Tick < 120 * Battle.TicksPerSecond) battle.Step();
        Assert.Equal(1, battle.Winner);
    }

    [Fact]
    public void The_crows_stop_a_troll_from_mending()
    {
        // Two trolls that never meet: the ring alone has to finish the battle, and it once could not.
        var battle = new Battle(Game.Units, 5);
        battle.AddSquad(0, Game.UnitIndex("troll"), battle.Home(0));
        battle.AddSquad(1, Game.UnitIndex("troll"), battle.Home(1));
        battle.QueueOrder(0, 1, Order.FallBack, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.FallBack, Direction.Ahead);
        while (battle.Winner is null && battle.Tick < 250 * Battle.TicksPerSecond) battle.Step();
        Assert.NotNull(battle.Winner);
    }

    [Fact]
    public void Bots_take_missions_they_can_score()
    {
        int seals = 0, rounds = 0;
        for (ulong seed = 40; seed < 43; seed++)
        {
            var session = new MatchSession(Game, 4, seed);
            Match match = session.Match;
            var bots = Enumerable.Range(0, 4).Select(p => new SimpleBot(seed * 31 + (ulong)p)).ToArray();
            void Send(Command command) => session.Apply(command);

            while (match.Phase != MatchPhase.Finished && match.Round < 30)
            {
                for (int p = 0; p < 4; p++) if (!match.Player(p).IsOut) bots[p].Plan(match, p, Send);
                Send(Command.StartBattle());
                while (match.Phase == MatchPhase.Battle)
                {
                    for (int p = 0; p < 4; p++) if (!match.Player(p).IsOut) bots[p].OnTick(match, p, Send);
                    Send(Command.Ticks(1));
                }
                for (int p = 0; p < 4; p++)
                {
                    if (match.LastResult(p) is not { } result || result.Round != match.Round) continue;
                    seals += result.Seals;
                    rounds++;
                }
                if (match.Phase != MatchPhase.Draft) break;
                for (int p = 0; p < 4; p++) if (!match.Player(p).IsOut) bots[p].Draft(match, p, Send);
                Send(Command.EndDraft());
            }
        }
        Assert.True(seals >= rounds, $"bots earned {seals} seals over {rounds} player-rounds; they should average at least one");
    }

    [Fact]
    public void Build_defining_cards_change_what_a_unit_is()
    {
        var match = new Match(Game, 2, 1);
        PlayerState player = match.Player(0);
        UnitDef troll = Game.Unit("troll"), thralls = Game.Unit("bone_thralls"), guard = Game.Unit("grave_guard"), bows = Game.Unit("longbowmen");

        player.UpgradeList.Add("boulder_thrower");
        Assert.Equal(UnitRange.Short, match.EffectiveUnit(player, troll).Range);
        Assert.Equal(UnitRange.Melee, match.EffectiveUnit(match.Player(1), troll).Range);

        player.DoctrineList.Add("death_march");
        player.DoctrineList.Add("levy_en_masse");
        player.DoctrineList.Add("sergeants");
        player.DoctrineList.Add("arrow_storm");
        Assert.Equal(UnitSpeed.Medium, match.EffectiveUnit(player, thralls).Speed);
        Assert.Equal(thralls.SquadSize * 3 / 2, match.EffectiveUnit(player, thralls).SquadSize);
        Assert.Equal(guard.SquadSize, match.EffectiveUnit(player, guard).SquadSize);
        Assert.True(match.EffectiveUnit(player, guard).Health > guard.Health);
        Assert.Contains("arrow_storm", match.EffectiveUnit(player, bows).Upgrades);

        player.RelicList.Add("heart_of_the_mountain");
        player.RelicList.Add("ragged_standard");
        Assert.Equal(troll.Health * 130 / 100, match.EffectiveUnit(player, troll).Health);
        Assert.Equal(thralls.Damage + 1, match.EffectiveUnit(player, thralls).Damage);
        Assert.Equal(guard.Damage, match.EffectiveUnit(player, guard).Damage);
    }

    [Fact]
    public void Supply_doctrines_make_a_role_cheaper()
    {
        var match = new Match(Game, 2, 1);
        int knights = Game.UnitIndex("knights"), troll = Game.UnitIndex("troll"), levy = Game.UnitIndex("levy_spearmen");
        match.Player(0).DoctrineList.Add("horse_lords");
        match.Player(0).DoctrineList.Add("siege_train");
        Assert.Equal(Game.Units[knights].Supply - 1, match.SupplyOf(0, knights));
        Assert.Equal(Game.Units[troll].Supply - 1, match.SupplyOf(0, troll));
        Assert.Equal(Game.Units[levy].Supply, match.SupplyOf(0, levy));
        Assert.Equal(Game.Units[knights].Supply, match.SupplyOf(1, knights));
    }

    [Fact]
    public void Halberds_cut_down_horsemen()
    {
        int Left(bool halberds)
        {
            UnitDef[] units = Game.Units.ToArray();
            int men = Game.UnitIndex("men_at_arms");
            if (halberds) units[men] = units[men] with { Upgrades = new[] { "halberds" } };
            var battle = new Battle(units, 11);
            battle.AddSquad(0, men, FixVec2.FromInts(-6, 0));
            battle.AddSquad(1, Game.UnitIndex("knights"), FixVec2.FromInts(6, 0));
            while (battle.Winner is null && battle.Tick < 120 * Battle.TicksPerSecond) battle.Step();
            return battle.AliveCount(0) - battle.AliveCount(1);
        }
        Assert.True(Left(true) > Left(false), "halberds should swing the fight against knights");
    }
}
