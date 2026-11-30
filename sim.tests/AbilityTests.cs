using Crows.Sim;
using Xunit;

namespace Crows.Sim.Tests;

public class AbilityTests
{
    private static readonly GameData Game = TestData.Game;

    private static SeatSetup[] Setups(Action<SeatSetup>? first = null, Action<SeatSetup>? second = null)
    {
        var setups = new[] { new SeatSetup(), new SeatSetup() };
        first?.Invoke(setups[0]);
        second?.Invoke(setups[1]);
        return setups;
    }

    private static void Run(Battle battle, int ticks)
    {
        for (int i = 0; i < ticks && battle.Winner is null; i++) battle.Step();
    }

    private static int Health(Battle battle, int owner)
    {
        int total = 0;
        foreach (var unit in battle.Units)
            if (unit.Owner == owner && unit.Alive) total += unit.Health;
        return total;
    }

    [Fact]
    public void A_trebuchet_hits_many_at_range_and_nothing_up_close()
    {
        var far = new Battle(Game.Units, 1);
        far.AddSquad(0, Game.UnitIndex("trebuchet"), FixVec2.FromInts(20, 0));
        far.AddSquad(1, Game.UnitIndex("goblin_rabble"), FixVec2.FromInts(0, 0));
        far.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
        far.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
        far.Step();
        Assert.True(far.AliveCount(1) <= 26, "one stone kills several goblins");
        Assert.Contains(far.Events, e => e.Kind == BattleEventKind.Blast);

        var close = new Battle(Game.Units, 1);
        close.AddSquad(0, Game.UnitIndex("trebuchet"), FixVec2.FromInts(4, 0));
        close.AddSquad(1, Game.UnitIndex("troll"), FixVec2.FromInts(0, 0));
        close.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
        close.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
        Run(close, 10);
        Assert.Equal(Game.Unit("troll").Health, Health(close, 1));
    }

    [Fact]
    public void Knights_charge_on_first_contact_and_not_again_at_once()
    {
        var battle = new Battle(Game.Units, 2);
        battle.AddSquad(0, Game.UnitIndex("knights"), FixVec2.FromInts(15, 0));
        battle.AddSquad(1, Game.UnitIndex("troll"), FixVec2.FromInts(-5, 0));
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);

        int charges = 0;
        for (int i = 0; i < 400; i++)
        {
            battle.Step();
            charges += battle.Events.Count(e => e.Kind == BattleEventKind.Charge);
        }
        Assert.InRange(charges, 1, 6); // one each, never a second while they stay in the fight
    }

    [Fact]
    public void Grave_guard_stand_again_once()
    {
        var battle = new Battle(Game.Units, 3);
        int guard = battle.AddSquad(0, Game.UnitIndex("grave_guard"), FixVec2.FromInts(4, 0));
        battle.AddSquad(1, Game.UnitIndex("troll"), FixVec2.FromInts(-2, 0));
        battle.AddSquad(1, Game.UnitIndex("troll"), FixVec2.FromInts(-2, 3));
        battle.AddSquad(1, Game.UnitIndex("troll"), FixVec2.FromInts(-2, -3));

        bool stoodAgain = false;
        int low = 10;
        for (int i = 0; i < 2400 && battle.Winner is null; i++)
        {
            battle.Step();
            int alive = battle.Squad(guard).Alive;
            if (alive > low) stoodAgain = true;
            low = Math.Min(low, alive);
        }
        Assert.True(stoodAgain, "a third of the squad should rise after it is wiped out");
        Assert.Equal(1, battle.Winner);
        Assert.Equal(0, battle.Squad(guard).Alive);
        Assert.True(battle.Squad(guard).DestroyedAtTick > 0);
    }

    [Fact]
    public void A_sworn_grave_army_raises_the_dead_as_thralls()
    {
        Battle Fight(int strength)
        {
            int thralls = Game.UnitIndex("bone_thralls");
            var battle = new Battle(Game.Units, 4, 2, Setups(s => { s.Faction[1] = strength; s.ThrallType = thralls; }));
            battle.AddSquad(0, Game.UnitIndex("men_at_arms"), FixVec2.FromInts(6, 0));
            battle.AddSquad(0, Game.UnitIndex("men_at_arms"), FixVec2.FromInts(6, 6));
            for (int i = 0; i < 5; i++)
                battle.AddSquad(1, Game.UnitIndex("goblin_rabble"), FixVec2.FromInts(-6 - 4 * i, 0));
            Run(battle, 900);
            return battle;
        }

        Battle sworn = Fight(2), plain = Fight(0);
        Assert.Equal(24 + 150, plain.UnitCount);
        Assert.True(sworn.UnitCount > plain.UnitCount, "corpses should have risen");
        bool sawRisen = false;
        for (int s = 0; s < sworn.SquadCount; s++) sawRisen |= sworn.Squad(s).Extra && sworn.Squad(s).Owner == 0;
        Assert.True(sawRisen);
        // The risen are not part of the army's supply.
        Assert.Equal(sworn.FieldedValue(0), plain.FieldedValue(0));
    }

    [Fact]
    public void Bloodlust_grows_with_each_squad_destroyed_up_to_its_cap()
    {
        var battle = new Battle(Game.Units, 5, 2, Setups(s => s.Faction[2] = 1));
        battle.AddSquad(0, Game.UnitIndex("troll"), FixVec2.FromInts(3, 0));
        for (int i = 0; i < 6; i++)
            battle.AddSquad(1, Game.UnitIndex("court_wizard"), FixVec2.FromInts(-2 - i, 0));
        Run(battle, 1200);
        Assert.Equal(4, battle.Bloodlust(0, 1)); // split allegiance: 4 stacks at most
        Assert.Equal(0, battle.Bloodlust(1, 1));
    }

    [Fact]
    public void Discipline_builds_each_beat_and_breaks_on_a_formation_change()
    {
        var battle = new Battle(Game.Units, 6, 2, Setups(s => s.Faction[0] = 2));
        battle.AddSquad(0, Game.UnitIndex("men_at_arms"), FixVec2.FromInts(40, 0));
        battle.AddSquad(1, Game.UnitIndex("men_at_arms"), FixVec2.FromInts(-40, 0));
        battle.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);

        Run(battle, Battle.BeatTicks * 2 + 1);
        Assert.Equal(2, battle.Discipline(0, 1));
        Assert.Equal(0, battle.Discipline(1, 1));

        battle.QueueFormation(0, 1, Formation.Wedge);
        Run(battle, Battle.BeatTicks);
        Assert.Equal(0, battle.Discipline(0, 1));
        Run(battle, Battle.BeatTicks * 7);
        Assert.Equal(5, battle.Discipline(0, 1)); // sworn: five levels at most
    }

    [Fact]
    public void A_troll_left_alone_heals()
    {
        var battle = new Battle(Game.Units, 7);
        battle.AddSquad(0, Game.UnitIndex("troll"), FixVec2.FromInts(30, 0));
        battle.AddSquad(1, Game.UnitIndex("longbowmen"), FixVec2.FromInts(16, 0));
        battle.QueueOrder(0, 1, Order.FallBack, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
        Run(battle, 60);
        int hurt = Health(battle, 0);
        Assert.True(hurt < Game.Unit("troll").Health);
        Run(battle, 400);
        Assert.True(Health(battle, 0) > hurt, "out of bowshot, the troll should mend");
    }

    [Fact]
    public void A_court_wizard_shields_a_squad_from_arrows()
    {
        int Lost(bool wizard)
        {
            var battle = new Battle(Game.Units, 8);
            battle.AddSquad(0, Game.UnitIndex("troll"), FixVec2.FromInts(10, 0));
            if (wizard) battle.AddSquad(0, Game.UnitIndex("court_wizard"), FixVec2.FromInts(30, 0));
            battle.AddSquad(1, Game.UnitIndex("longbowmen"), FixVec2.FromInts(-4, 0));
            battle.QueueOrder(0, 1, Order.Hold, Direction.Ahead);
            battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);
            Run(battle, 100);
            int health = 0;
            foreach (var unit in battle.Units)
                if (unit.Owner == 0 && unit.TypeIndex == Game.UnitIndex("troll")) health = unit.Health;
            return Game.Unit("troll").Health - health;
        }

        Assert.True(Lost(wizard: false) > 0);
        Assert.Equal(0, Lost(wizard: true));
    }

    [Fact]
    public void Team_mates_do_not_fight_and_win_together()
    {
        var setups = new[] { new SeatSetup { Team = 0 }, new SeatSetup { Team = 0 }, new SeatSetup { Team = 1 }, new SeatSetup { Team = 1 } };
        var battle = new Battle(Game.Units, 9, 4, setups);
        for (int p = 0; p < 4; p++)
        {
            battle.AddSquad(p, Game.UnitIndex(p < 2 ? "orc_warriors" : "goblin_rabble"), battle.Home(p));
            battle.QueueOrder(p, 1, Order.Advance, Direction.AllAround);
        }
        Run(battle, 4000);
        Assert.NotNull(battle.Winner);
        Assert.Equal(0, battle.Team(battle.Winner!.Value));
        Assert.True(battle.AliveCount(0) + battle.AliveCount(1) > 0);
        Assert.Equal(0, battle.AliveCount(2) + battle.AliveCount(3));
        Assert.Equal(0, battle.Kills(0) + battle.Kills(1) - 60);
    }

    [Fact]
    public void A_powder_keg_goes_off_when_the_first_heavy_dies()
    {
        var battle = new Battle(Game.Units, 10, 2, Setups(s => s.Relics = new[] { "powder_keg" }));
        battle.AddSquad(0, Game.UnitIndex("trebuchet"), FixVec2.FromInts(1, 0));
        battle.AddSquad(0, 2, Game.UnitIndex("levy_spearmen"), FixVec2.FromInts(44, 0));
        battle.AddSquad(1, Game.UnitIndex("orc_warriors"), FixVec2.FromInts(-2, 0));
        battle.QueueOrder(0, 2, Order.Hold, Direction.Ahead);
        bool blast = false;
        for (int i = 0; i < 600 && battle.Winner is null; i++)
        {
            battle.Step();
            blast |= battle.Events.Any(e => e.Kind == BattleEventKind.Blast && e.Owner == 0 && e.From.X == e.To.X && e.From.Y == e.To.Y);
        }
        Assert.True(blast);
        Assert.True(battle.Kills(0) > 0, "the blast should take orcs with it");
    }

    [Fact]
    public void The_field_surgeon_brings_the_first_lost_squad_back()
    {
        var battle = new Battle(Game.Units, 11, 2, Setups(s => s.Relics = new[] { "field_surgeon" }));
        int levy = battle.AddSquad(0, 0, Game.UnitIndex("levy_spearmen"), FixVec2.FromInts(3, 0));
        battle.AddSquad(0, 2, Game.UnitIndex("troll"), FixVec2.FromInts(44, 0));
        battle.AddSquad(1, Game.UnitIndex("troll"), FixVec2.FromInts(-1, 0));
        battle.QueueOrder(0, 2, Order.Hold, Direction.Ahead);
        battle.QueueOrder(1, 1, Order.Hold, Direction.Ahead);

        bool lost = false, back = false;
        for (int i = 0; i < 1600 && !back; i++)
        {
            battle.Step();
            int alive = battle.Squad(levy).Alive;
            if (alive == 0) lost = true;
            else if (lost) { back = true; Assert.Equal(10, alive); }
        }
        Assert.True(back);
    }

    [Fact]
    public void Battles_with_every_rule_switched_on_stay_deterministic()
    {
        Battle Build()
        {
            string[] doctrines = Game.Offers.Doctrines.Select(d => d.Id).ToArray();
            string[] relics = Game.Offers.Relics.Select(r => r.Id).ToArray();
            string[] heroes = { "the_marshal", "the_grave_warden", "the_warboss", "the_pale_lady" };
            var defs = Game.Units.Select(u => u with
            {
                Upgrades = Game.Offers.Upgrades.Where(up => up.Unit == u.Id).Select(up => up.Id).ToArray(),
            }).ToList();
            foreach (string hero in heroes) defs.Add(Match.HeroUnit(Array.Find(Game.Offers.Heroes, h => h.Id == hero)!));

            var setups = new SeatSetup[4];
            for (int p = 0; p < 4; p++)
                setups[p] = new SeatSetup
                {
                    Faction = new[] { p % 3 == 0 ? 2 : 1, p % 3 == 1 ? 2 : 1, p % 3 == 2 ? 2 : 0 },
                    Doctrines = doctrines,
                    Relics = relics,
                    Hero = heroes[p],
                    ThrallType = Game.UnitIndex("bone_thralls"),
                    GraveGuardType = Game.UnitIndex("grave_guard"),
                };

            var battle = new Battle(defs, 77, 4, setups);
            for (int p = 0; p < 4; p++)
            {
                FixVec2 home = battle.Home(p);
                for (int u = 0; u < Game.Units.Length; u++)
                    battle.AddSquad(p, u % 3, u, home + FixVec2.FromInts(u % 5 - 2, u / 5 - 2));
                battle.AddHero(p, 1, Game.Units.Length + p, home);
                battle.QueueOrder(p, 0, Order.Advance, Direction.Left);
                battle.QueueOrder(p, 1, Order.Advance, Direction.Ahead);
                battle.QueueOrder(p, 2, Order.Hold, Direction.Right);
                battle.QueueFormation(p, 0, Formation.Wedge);
                battle.QueueFormation(p, 2, Formation.ShieldWall);
            }
            return battle;
        }

        Battle first = Build(), second = Build();
        while (first.Winner is null && first.Tick < 240 * Battle.TicksPerSecond)
        {
            first.Step();
            second.Step();
            if (first.Tick == Battle.BeatTicks * 3)
                for (int p = 0; p < 4; p++)
                {
                    first.QueueOrder(p, 2, Order.Advance, Direction.AllAround);
                    second.QueueOrder(p, 2, Order.Advance, Direction.AllAround);
                }
            if (first.Tick % 10 == 0) Assert.Equal(first.StateHash(), second.StateHash());
        }
        Assert.NotNull(first.Winner);
        Assert.Equal(first.StateHash(), second.StateHash());
        Assert.True(first.Corpses.Length > 0);
    }
}

public class OfferTests
{
    private static readonly GameData Game = TestData.Game;

    private static Match AtDraft(ulong seed = 3, MatchRules? rules = null, int players = 2)
    {
        var match = new Match(Game, players, seed, rules);
        match.StartBattle();
        while (match.Phase == MatchPhase.Battle) match.Step();
        return match;
    }

    private static int PutOnOffer(Match match, int player, Offer offer)
    {
        DraftSet draft = match.Draft(player)!;
        draft.OfferList.Insert(0, offer);
        draft.BonusStart++;
        return 0;
    }

    [Fact]
    public void A_recruit_can_take_a_common_squads_place()
    {
        Match match = AtDraft();
        PlayerState player = match.Player(0);
        PutOnOffer(match, 0, new Offer(OfferKind.Recruit, "knights", "Knights", "uncommon", ""));
        int levy = player.Roster.ToList().FindIndex(s => Game.Units[s.Unit].Id == "levy_spearmen");

        Assert.True(match.Pick(0, 0, levy));
        Assert.Equal(3, player.Roster.Count);
        Assert.DoesNotContain(player.Roster, s => Game.Units[s.Unit].Id == "levy_spearmen");
        Assert.Contains(player.Roster, s => Game.Units[s.Unit].Id == "knights");
        Assert.Equal(1, player.AllegiancePoints(0));
    }

    [Fact]
    public void A_hero_takes_the_field_with_the_banner_chosen_for_it()
    {
        Match match = AtDraft();
        PutOnOffer(match, 0, new Offer(OfferKind.Hero, "the_warboss", "The Warboss", "rare", ""));
        Assert.True(match.Pick(0, 0));
        Assert.Equal("the_warboss", match.Player(0).Hero);

        match.EndRound();
        DeployPlan standard = match.DefaultDeployment(0);
        match.SetDeployment(0, new DeployPlan { Banners = standard.Banners, HeroBanner = 2, Slots = new[] { 0, 4, 8 } });
        match.StartBattle();

        Battle battle = match.Battle!;
        int hero = battle.HeroUnit(match.SeatOf(0));
        Assert.True(hero >= 0);
        Assert.Equal(2, battle.Units[hero].Banner);
        Assert.Equal(HeroKind.Warboss, battle.Hero(match.SeatOf(0)));
        Assert.Equal(-1, battle.HeroUnit(match.SeatOf(1)));
        // The hero costs no supply and is not counted among the army's squads.
        Assert.Equal(match.Battle!.FieldedValue(match.SeatOf(1)), battle.FieldedValue(match.SeatOf(0)));
    }

    [Fact]
    public void Relics_are_limited_and_the_turncoats_purse_moves_an_allegiance_once()
    {
        Match match = AtDraft();
        PlayerState player = match.Player(0);
        DraftSet draft = match.Draft(0)!;
        draft.OfferList.Clear();
        draft.OfferList.Add(new Offer(OfferKind.Relic, "turncoats_purse", "", "rare", ""));
        draft.OfferList.Add(new Offer(OfferKind.Relic, "crow_banner", "", "rare", ""));
        draft.OfferList.Add(new Offer(OfferKind.Relic, "powder_keg", "", "rare", ""));
        draft.BonusStart = 0;
        draft.BonusPicksLeft = 3;

        Assert.True(match.Pick(0, 0));
        Assert.True(match.Pick(0, 1));
        Assert.False(match.Pick(0, 2), "an army holds two relics");

        player.Allegiance[2] = 4;
        Assert.False(match.ExchangeAllegiance(0, 0, 1), "no allegiance with the Crown to give up");
        Assert.True(match.ExchangeAllegiance(0, 2, 1));
        Assert.True(match.HasAllegiance(0, 1));
        Assert.False(match.HasAllegiance(0, 2));
        Assert.False(match.ExchangeAllegiance(0, 1, 2), "once per match");
    }

    [Fact]
    public void Green_flood_makes_goblins_cheap_to_field()
    {
        var match = new Match(Game, 2, 5);
        int goblins = Game.UnitIndex("goblin_rabble");
        Assert.Equal(2, match.SupplyOf(0, goblins));
        match.Player(0).DoctrineList.Add("green_flood");
        Assert.Equal(1, match.SupplyOf(0, goblins));
        Assert.Equal(2, match.SupplyOf(1, goblins));
        Assert.Equal(2, match.SupplyOf(0, Game.UnitIndex("levy_spearmen")));
    }

    [Fact]
    public void The_gamblers_seal_pays_for_a_failed_gamble()
    {
        int Seals(bool relic)
        {
            var match = new Match(Game, 2, 9);
            if (relic) match.Player(0).RelicList.Add("gamblers_seal");
            match.OfferMissionsForTest(0, "protect_the_engines");
            match.ChooseMissions(0, new[] { new MissionChoice("protect_the_engines", Direction.Ahead) });
            match.Player(0).RosterList.Add(new RosterSquad { Unit = Game.UnitIndex("trebuchet"), Banner = 0 });
            var banners = new int[match.Player(0).Roster.Count];
            Array.Fill(banners, -1);
            banners[^1] = 0; // only the trebuchet takes the field, and is lost
            match.SetDeployment(0, new DeployPlan { Banners = banners });
            match.StartBattle();
            while (match.Phase == MatchPhase.Battle) match.Step();
            return match.LastResult(0)!.Seals;
        }

        Assert.Equal(0, Seals(relic: false));
        Assert.Equal(1, Seals(relic: true));
    }

    [Fact]
    public void Spies_show_the_shape_of_a_neighbours_mission()
    {
        var match = new Match(Game, 2, 12);
        match.OfferMissionsForTest(1, "butchers_bill");
        match.ChooseMissions(1, new[] { new MissionChoice("butchers_bill", Direction.Ahead) });
        match.Player(0).DoctrineList.Add("spies");
        match.StartBattle();
        Assert.Equal(new[] { (1, "graded") }, match.SpiedMissions(0));
        Assert.Empty(match.SpiedMissions(1));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Two_runs_of_a_whole_match_agree_on_the_match_hash(int players)
    {
        Match first = SimpleBot.PlayMatch(Game, players, 21), second = SimpleBot.PlayMatch(Game, players, 21);
        Assert.Equal(MatchPhase.Finished, first.Phase);
        Assert.Equal(first.StateHash(), second.StateHash());
        Assert.NotEqual(first.StateHash(), SimpleBot.PlayMatch(Game, players, 22).StateHash());
    }

    [Fact]
    public void A_team_match_ends_with_one_team_standing()
    {
        var rules = new MatchRules { Teams = new[] { 0, 0, 1, 1 } };
        Match match = SimpleBot.PlayMatch(Game, 4, 31, rules);
        Assert.Equal(MatchPhase.Finished, match.Phase);
        Assert.True(match.TeamsStanding <= 1);
        int winner = match.Winner!.Value;
        if (winner >= 0)
            for (int p = 0; p < 4; p++)
                if (!match.Player(p).IsOut) Assert.Equal(match.Player(winner).Team, match.Player(p).Team);
    }
}
