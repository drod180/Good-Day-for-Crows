using Crows.Sim;
using Xunit;

namespace Crows.Sim.Tests;

public class MissionScoringTests
{
    private static readonly GameData Game = TestData.Game;

    private static MissionDef Mission(string id) => Array.Find(Game.Missions, m => m.Id == id)!;

    private static Battle FinishedDuel(out int winner, Action<Battle>? setup = null)
    {
        var battle = new Battle(Game.Units, 4);
        battle.AddSquad(0, 1, Game.UnitIndex("men_at_arms"), battle.Home(0));
        battle.AddSquad(1, 1, Game.UnitIndex("orc_warriors"), battle.Home(1));
        setup?.Invoke(battle);
        while (battle.Winner is null && battle.Tick < 180 * Battle.TicksPerSecond) battle.Step();
        winner = battle.Winner!.Value;
        Assert.True(winner >= 0);
        return battle;
    }

    [Fact]
    public void Graded_tiers_count_upward_or_downward()
    {
        int[] rising = { 50, 100, 150 };
        Assert.Equal(0, MissionScoring.Level(rising, 49));
        Assert.Equal(1, MissionScoring.Level(rising, 50));
        Assert.Equal(2, MissionScoring.Level(rising, 149));
        Assert.Equal(3, MissionScoring.Level(rising, 150));

        int[] falling = { 4, 2, 0 }; // "no more than"
        Assert.Equal(0, MissionScoring.Level(falling, 5));
        Assert.Equal(1, MissionScoring.Level(falling, 3));
        Assert.Equal(2, MissionScoring.Level(falling, 1));
        Assert.Equal(3, MissionScoring.Level(falling, 0));
        Assert.Equal(0, MissionScoring.Level(falling, int.MaxValue));
    }

    [Fact]
    public void Every_mission_in_the_data_can_be_scored()
    {
        var battle = ScaleTests.FullLobby(5, 4);
        while (battle.Winner is null && battle.Tick < 240 * Battle.TicksPerSecond) battle.Step();

        foreach (MissionDef mission in Game.Missions)
            for (int seat = 0; seat < 4; seat++)
            {
                MissionResult result = MissionScoring.Score(mission, battle, seat, Direction.Left);
                Assert.Equal(mission.Id, result.MissionId);
                Assert.InRange(result.Seals, 0, 4);
                MissionScoring.LockReleased(mission, battle, seat, Direction.Left);
            }
    }

    [Fact]
    public void A_won_duel_pays_the_winner_and_not_the_loser()
    {
        Battle battle = FinishedDuel(out int winner);
        int loser = 1 - winner;

        // The winner killed a squad worth its own supply: 100%, which is silver on Butcher's Bill.
        MissionResult bill = MissionScoring.Score(Mission("butchers_bill"), battle, winner, Direction.Ahead);
        Assert.Equal(2, bill.Level);
        Assert.Equal(2, bill.Seals);

        Assert.Equal(4, MissionScoring.Score(Mission("last_man_standing"), battle, winner, Direction.Ahead).Seals);
        Assert.Equal(0, MissionScoring.Score(Mission("last_man_standing"), battle, loser, Direction.Ahead).Seals);

        // Both armies fought in the main body only, so one part of Combined Arms at most.
        MissionResult arms = MissionScoring.Score(Mission("combined_arms"), battle, winner, Direction.Ahead);
        Assert.Equal(1, arms.Level);
        Assert.Equal(1, arms.Seals);
        Assert.False(arms.Complete);

        Assert.Equal(1, MissionScoring.ArmiesOutlasted(battle, winner));
        Assert.Equal(0, MissionScoring.ArmiesOutlasted(battle, loser));
        Assert.True(MissionScoring.LockReleased(Mission("not_one_step_back"), battle, winner, Direction.Ahead));
        Assert.True(MissionScoring.LockReleased(Mission("all_in"), battle, winner, Direction.Left));
        Assert.False(MissionScoring.LockReleased(Mission("all_in"), battle, loser, Direction.Left));
    }

    [Fact]
    public void Set_piece_needs_kills_as_well_as_stillness()
    {
        Battle battle = FinishedDuel(out int winner);
        int loser = 1 - winner;
        // Nobody changed an order. The winner killed enough to count; the loser's score depends on its kills.
        Assert.Equal(3, MissionScoring.Score(Mission("set_piece"), battle, winner, Direction.Ahead).Level);
        int loserKills = battle.PercentOfSupply(loser, battle.KillValue(loser));
        Assert.Equal(loserKills >= 50 ? 3 : 0, MissionScoring.Score(Mission("set_piece"), battle, loser, Direction.Ahead).Level);
    }

    [Fact]
    public void A_campaign_reports_progress_and_leaves_the_seals_to_the_match()
    {
        Battle battle = FinishedDuel(out int winner);
        MissionResult blood = MissionScoring.Score(Mission("blood_for_the_horde"), battle, winner, Direction.Ahead);
        Assert.Equal(battle.Kills(winner), blood.Progress); // everyone advanced by default
        Assert.Equal(0, blood.Seals);
    }
}

public class MatchTests
{
    private static readonly GameData Game = TestData.Game;

    private static void PlayBattle(Match match)
    {
        match.StartBattle();
        while (match.Phase == MatchPhase.Battle) match.Step();
    }

    [Fact]
    public void A_match_opens_with_the_common_pool_and_one_mission_slot()
    {
        var match = new Match(Game, 2, 1);
        Assert.Equal(1, match.Round);
        Assert.Equal(MatchPhase.Planning, match.Phase);
        Assert.Equal(12, match.SupplyCap(0));
        Assert.Equal(1, match.MissionSlots);

        for (int p = 0; p < 2; p++)
        {
            PlayerState player = match.Player(p);
            Assert.Equal(100, player.BaseHealth);
            Assert.Equal(3, player.Roster.Count);
            Assert.All(player.Roster, squad => Assert.True(Game.Units[squad.Unit].Common));
            Assert.Equal(new[] { 0, 1, 2 }, player.Roster.Select(s => s.Banner));

            var offers = match.MissionOffers(p);
            Assert.Equal(3, offers.Count); // one slot, two more offered
            Assert.Equal(3, offers.Select(m => m.Id).Distinct().Count());
            // With two players and only chaff, nothing needing 3 players, ranged or heavy is offered.
            Assert.All(offers, m => Assert.Empty(m.Needs));
            Assert.DoesNotContain(offers, m => m.Id == "kingmaker");
        }
    }

    [Fact]
    public void Choosing_missions_is_checked()
    {
        var match = new Match(Game, 2, 1);
        match.OfferMissionsForTest(0, "butchers_bill", "all_in", "shield_ring");

        Assert.Throws<ArgumentException>(() => match.ChooseMissions(0, new[] { new MissionChoice("first_blood") }));
        Assert.Throws<ArgumentException>(() => match.ChooseMissions(0, new[] { new MissionChoice("butchers_bill"), new MissionChoice("all_in") }));
        Assert.Throws<ArgumentException>(() => match.ChooseMissions(0, new[] { new MissionChoice("all_in", Direction.AllAround) }));

        match.ChooseMissions(0, new[] { new MissionChoice("all_in", Direction.Left) });
        match.ChooseMissions(0, new[] { new MissionChoice("butchers_bill") }); // changing your mind replaces it
        Assert.Equal("butchers_bill", Assert.Single(match.Player(0).Missions).Def.Id);
    }

    [Fact]
    public void A_deployment_over_the_supply_cap_is_refused()
    {
        var match = new Match(Game, 2, 1, new MatchRules { SupplyCapStart = 4 });
        Assert.Throws<ArgumentException>(() => match.SetDeployment(0, new DeployPlan { Banners = new[] { 0, 1, 2 } }));
        match.SetDeployment(0, new DeployPlan { Banners = new[] { 0, 1, -1 } });

        // The default fields what fits.
        Assert.Equal(2, match.DefaultDeployment(1).Banners.Count(b => b >= 0));
    }

    [Fact]
    public void Mission_locks_overrule_orders_until_the_mission_is_done()
    {
        var match = new Match(Game, 2, 3);
        match.OfferMissionsForTest(0, "all_in");
        match.ChooseMissions(0, new[] { new MissionChoice("all_in", Direction.Right) });
        match.OfferMissionsForTest(1, "shield_ring");
        match.ChooseMissions(1, new[] { new MissionChoice("shield_ring") });
        // Both plans ask for something their mission forbids.
        match.SetDeployment(0, new DeployPlan { Banners = new[] { 0, 1, 2 }, Orders = new[] { Order.Hold, Order.Hold, Order.Hold } });
        match.StartBattle();
        match.Step();

        Battle battle = match.Battle!;
        for (int banner = 0; banner < 3; banner++)
        {
            Assert.Equal(Order.Advance, battle.Banner(0, banner).Order);
            Assert.Equal(Direction.Right, battle.Banner(0, banner).Direction);
            Assert.Equal(Order.Hold, battle.Banner(1, banner).Order);
            Assert.Equal(Direction.AllAround, battle.Banner(1, banner).Direction);
        }

        Assert.False(match.QueueOrder(0, 0, Order.Hold, Direction.Right));
        Assert.False(match.QueueOrder(0, 0, Order.Advance, Direction.Left));
        Assert.True(match.QueueOrder(0, 0, Order.Advance, Direction.Right));
        Assert.False(match.QueueOrder(1, 0, Order.Advance, Direction.Ahead));
        Assert.False(battle.Banner(1, 0).HasPending);
    }

    [Fact]
    public void Perfect_formation_forbids_formation_changes_but_not_orders()
    {
        var match = new Match(Game, 2, 3);
        match.OfferMissionsForTest(0, "perfect_formation");
        match.ChooseMissions(0, new[] { new MissionChoice("perfect_formation") });
        match.StartBattle();

        Assert.False(match.QueueFormation(0, 0, Formation.Wedge));
        Assert.True(match.QueueOrder(0, 0, Order.Hold, Direction.Left));
        Assert.True(match.QueueFormation(1, 0, Formation.Wedge));
    }

    [Fact]
    public void A_battle_costs_the_loser_base_health_and_pays_seals_into_a_draft()
    {
        var match = new Match(Game, 2, 8);
        for (int p = 0; p < 2; p++)
        {
            match.OfferMissionsForTest(p, "last_man_standing");
            match.ChooseMissions(p, new[] { new MissionChoice("last_man_standing") });
        }
        PlayBattle(match);
        Assert.Equal(MatchPhase.Draft, match.Phase);

        int winner = match.LastResult(0)!.WonBattle ? 0 : 1, loser = 1 - winner;
        Assert.True(match.LastResult(winner)!.WonBattle);
        Assert.False(match.LastResult(loser)!.WonBattle);

        Assert.Equal(0, match.LastResult(winner)!.BaseDamage);
        Assert.Equal(100, match.Player(winner).BaseHealth);
        int damage = match.LastResult(loser)!.BaseDamage;
        Assert.True(damage >= 5 + 2, "flat damage plus the round");
        Assert.True(damage <= 5 + 2 + 6, "plus at most the winner's whole army");
        Assert.Equal(100 - damage, match.Player(loser).BaseHealth);

        // Four seals: pick 1 of 3 with a reroll. No seals: pick 1 of 2, commons only.
        Assert.Equal(4, match.LastResult(winner)!.Seals);
        Assert.Equal(0, match.LastResult(loser)!.Seals);
        DraftSet rich = match.Draft(winner)!, poor = match.Draft(loser)!;
        Assert.Equal(3, rich.Offers.Count);
        Assert.Equal(1, rich.Rerolls);
        Assert.Equal(2, poor.Offers.Count);
        Assert.Equal(0, poor.Rerolls);
        Assert.All(poor.Offers, offer => Assert.Equal("common", offer.Rarity));
    }

    [Fact]
    public void Drafts_always_hold_a_recruit_and_never_a_dead_or_repeated_card()
    {
        for (ulong seed = 1; seed <= 12; seed++)
        {
            var match = new Match(Game, 2, seed);
            for (int round = 0; round < 5 && match.Phase != MatchPhase.Finished; round++)
            {
                PlayBattle(match);
                if (match.Phase != MatchPhase.Draft) break;

                for (int p = 0; p < 2; p++)
                {
                    DraftSet draft = match.Draft(p)!;
                    PlayerState player = match.Player(p);
                    Assert.NotEmpty(draft.Offers);
                    Assert.Contains(draft.Offers, o => o.Kind == OfferKind.Recruit);
                    Assert.Equal(draft.Offers.Count, draft.Offers.Distinct().Count());

                    foreach (Offer offer in draft.Offers)
                    {
                        switch (offer.Kind)
                        {
                            case OfferKind.Recruit:
                                Assert.Contains(Game.Units, u => u.Id == offer.Id);
                                break;
                            case OfferKind.Upgrade:
                                UpgradeDef upgrade = Array.Find(Game.Offers.Upgrades, u => u.Id == offer.Id)!;
                                Assert.DoesNotContain(offer.Id, player.Upgrades);
                                Assert.Contains(player.Roster, s => Game.Units[s.Unit].Id == upgrade.Unit);
                                break;
                            case OfferKind.Doctrine:
                                Assert.DoesNotContain(offer.Id, player.Doctrines);
                                break;
                            case OfferKind.Relic:
                                Assert.DoesNotContain(offer.Id, player.Relics);
                                break;
                            case OfferKind.Hero:
                                Assert.NotEqual(offer.Id, player.Hero);
                                break;
                        }
                    }

                    Assert.True(match.Pick(p, 0));
                    Assert.False(match.Pick(p, 0), "the same card twice");
                }
                match.EndRound();
            }
        }
    }

    [Fact]
    public void Picks_change_the_army()
    {
        var match = new Match(Game, 2, 2);
        PlayBattle(match);
        PlayerState player = match.Player(0);
        DraftSet draft = match.Draft(0)!;

        int recruit = Enumerable.Range(0, draft.Offers.Count).First(i => draft.Offers[i].Kind == OfferKind.Recruit);
        Assert.True(match.Pick(0, recruit));
        Assert.Equal(4, player.Roster.Count);
        Assert.Equal(draft.Offers[recruit].Id, Game.Units[player.Roster[3].Unit].Id);
        Assert.Equal(0, draft.PicksLeft);
        Assert.False(match.Pick(0, (recruit + 1) % draft.Offers.Count), "only one pick at this many seals");
        Assert.False(match.Reroll(0), "no reroll after picking");

        Assert.True(match.Reroll(1), "the free reroll for the match");
        Assert.Equal(0, match.Player(1).FreeRerolls);
        Assert.False(match.Reroll(1));

        match.EndRound();
        Assert.Equal(2, match.Round);
        Assert.Equal(14, match.SupplyCap(0));
        Assert.Equal(MatchPhase.Planning, match.Phase);
    }

    [Fact]
    public void Upgrades_and_doctrines_change_a_unit_for_their_owner_only()
    {
        var match = new Match(Game, 2, 1);
        PlayerState player = match.Player(0);
        UnitDef levy = Game.Unit("levy_spearmen"), thralls = Game.Unit("bone_thralls"), orcs = Game.Unit("orc_warriors");

        player.UpgradeList.Add("drilled_levy");
        player.UpgradeList.Add("thrall_tide");
        Assert.Equal(15, match.EffectiveUnit(player, levy).Health);
        Assert.Equal(32, match.EffectiveUnit(player, thralls).SquadSize);
        Assert.Equal(levy, match.EffectiveUnit(match.Player(1), levy));

        player.DoctrineList.Add("free_company");
        Assert.Equal(19, match.EffectiveUnit(player, levy).Health); // 15 x 1.25, rounded
        Assert.Equal(3, match.EffectiveUnit(player, levy).Damage);
        Assert.Equal(orcs, match.EffectiveUnit(player, orcs)); // not a common unit

        player.DoctrineList.Add("deep_reserves");
        Assert.Equal(14, match.SupplyCap(0));
        Assert.Equal(12, match.SupplyCap(1));

        // The upgraded squads take the field as upgraded.
        match.StartBattle();
        Battle battle = match.Battle!;
        Assert.Equal(20 + 32 + 30, battle.AliveCount(0));
        Assert.Equal(20 + 24 + 30, battle.AliveCount(1));
    }

    [Fact]
    public void A_campaign_keeps_its_slot_pays_as_it_advances_and_swears_allegiance_when_done()
    {
        var match = new Match(Game, 2, 6);
        match.OfferMissionsForTest(0, "blood_for_the_horde");
        match.ChooseMissions(0, new[] { new MissionChoice("blood_for_the_horde") });

        int horde = Array.IndexOf(GameData.Factions, "horde");
        int rounds = 0, sealsFromCampaign = 0;
        while (match.Phase != MatchPhase.Finished && match.Player(0).CompletedCampaigns.Count == 0 && rounds < 20)
        {
            if (rounds > 0)
            {
                Assert.Equal("blood_for_the_horde", match.Player(0).Missions[0].Def.Id);
                Assert.Equal(match.MissionSlots - 1, match.FreeMissionSlots(0));
            }
            PlayBattle(match);
            MissionResult result = match.LastResult(0)!.Missions.Single(m => m.MissionId == "blood_for_the_horde");
            sealsFromCampaign += result.Seals;
            rounds++;
            if (match.Phase == MatchPhase.Draft)
            {
                match.Pick(0, 0);
                match.Pick(1, 0);
                match.EndRound();
            }
        }

        Assert.True(sealsFromCampaign >= 1);
        if (match.Player(0).CompletedCampaigns.Count > 0)
            Assert.True(match.Player(0).AllegiancePoints(horde) >= Game.Offers.Allegiance.PointsPerCampaign);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public void Bots_play_a_whole_match_to_a_winner_the_same_way_every_time(int players)
    {
        Match first = SimpleBot.PlayMatch(Game, players, 77);
        Match second = SimpleBot.PlayMatch(Game, players, 77);

        Assert.Equal(MatchPhase.Finished, first.Phase);
        Assert.NotNull(first.Winner);
        Assert.InRange(first.Round, 3, 40);
        Assert.Equal(1, first.PlayersStanding);

        Assert.Equal(first.Round, second.Round);
        Assert.Equal(first.Winner, second.Winner);
        Assert.Equal(first.Battle!.StateHash(), second.Battle!.StateHash());
        for (int p = 0; p < players; p++)
        {
            Assert.Equal(first.Player(p).BaseHealth, second.Player(p).BaseHealth);
            Assert.Equal(first.Player(p).Roster.Select(s => s.Unit), second.Player(p).Roster.Select(s => s.Unit));
        }
    }

    [Fact]
    public void A_different_seed_gives_a_different_match()
    {
        Match a = SimpleBot.PlayMatch(Game, 2, 1), b = SimpleBot.PlayMatch(Game, 2, 2);
        Assert.NotEqual(a.Battle!.StateHash(), b.Battle!.StateHash());
    }
}
