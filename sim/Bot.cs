namespace Crows.Sim;

/// <summary>
/// A plain opponent: enough to play a whole match against and to fill bot-versus-bot runs.
/// It takes the safest missions on offer, shapes its opening around them, makes one or two
/// obvious mid-battle calls, and drafts the best card it can field.
///
/// It keeps its own random source, so swapping a bot for a person never changes what the
/// match itself deals.
/// </summary>
public sealed class SimpleBot
{
    private readonly DetRandom _rng;

    public SimpleBot(ulong seed) => _rng = new DetRandom(seed);

    /// <summary>Chooses missions and sets the deployment. Call once per round, while planning.</summary>
    public void Plan(Match match, int player)
    {
        var ranked = match.MissionOffers(player)
            .Select((mission, index) => (mission, index, score: Appeal(mission) + _rng.NextInt(3)))
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.index)
            .ToList();

        var choices = new List<MissionChoice>();
        bool dictated = match.Player(player).Missions.Any(m => Match.DictatesOrders(m.Def));
        foreach (var (mission, _, _) in ranked)
        {
            if (choices.Count >= match.FreeMissionSlots(player)) break;
            if (Match.DictatesOrders(mission))
            {
                if (dictated) continue;
                dictated = true;
            }
            choices.Add(new MissionChoice(mission.Id, Direction.Ahead));
        }
        match.ChooseMissions(player, choices);

        DeployPlan plan = match.DefaultDeployment(player);
        bool Has(string id) => match.Player(player).Missions.Any(m => m.Def.Id == id);

        if (Has("hold_the_line") || Has("oath_of_the_crown") || Has("hammer_and_anvil"))
        {
            plan.Orders[0] = Order.Hold;
            plan.Formations[0] = Formation.ShieldWall;
        }
        if (Has("flanker") || Has("hammer_and_anvil")) plan.Directions[2] = Direction.Left;
        if (Has("two_fronts"))
        {
            plan.Orders[0] = Order.Advance;
            plan.Directions[0] = Direction.Left;
            plan.Directions[2] = Direction.Right;
        }
        match.SetDeployment(player, plan);
    }

    /// <summary>Call every tick of a battle. The bot only acts just before a command beat.</summary>
    public void OnTick(Match match, int player)
    {
        Battle? battle = match.Battle;
        int seat = match.SeatOf(player);
        if (battle is null || seat < 0 || battle.TicksToNextBeat != 1) return;

        bool raiding = match.Player(player).Missions.Any(m => m.Def.Id == "raid_and_return");
        for (int banner = 0; banner < Battle.BannersPerPlayer; banner++)
        {
            BannerState state = battle.Banner(seat, banner);

            // A raid is done once the banner has touched an enemy zone: bring it home.
            if (raiding && state.Order == Order.Advance && battle.ReachedEnemyZoneTick(seat, banner) >= 0)
            {
                match.QueueOrder(player, banner, Order.FallBack, state.Direction);
                continue;
            }

            // Once the crows start closing there is nothing left to gain by standing still.
            if (state.Order == Order.Hold && battle.Tick >= Battle.RingStartTick)
                match.QueueOrder(player, banner, Order.Advance, Direction.Ahead);
        }
    }

    /// <summary>Takes its picks from the draft. Call once per round, during the draft.</summary>
    public void Draft(Match match, int player)
    {
        DraftSet? draft = match.Draft(player);
        if (draft is null) return;

        PlayerState state = match.Player(player);
        while (draft.PicksLeft > 0)
        {
            int supply = state.Roster.Sum(s => match.Data.Units[s.Unit].Supply);
            int nextCap = match.SupplyCap(player) + match.Rules.SupplyCapPerRound;

            int best = -1, bestScore = int.MinValue;
            for (int i = 0; i < draft.Offers.Count; i++)
            {
                if (draft.Taken.Contains(i)) continue;
                Offer offer = draft.Offers[i];
                int kind = offer.Kind switch
                {
                    // A squad it cannot field next round is worth little.
                    OfferKind.Recruit => supply + match.Data.Unit(offer.Id).Supply <= nextCap ? 6 : 1,
                    OfferKind.Upgrade => 5,
                    _ => 4,
                };
                int score = Array.IndexOf(GameData.Rarities, offer.Rarity) * 10 + kind + _rng.NextInt(3);
                if (score > bestScore)
                {
                    best = i;
                    bestScore = score;
                }
            }
            if (best < 0 || !match.Pick(player, best)) break;
        }
    }

    private static int Appeal(MissionDef mission) => mission.Shape switch
    {
        "graded" => 3,
        "multi_part" => 2,
        "campaign" => 2,
        _ => 1,
    };

    /// <summary>Plays a whole match between bots, start to finish, and returns it.</summary>
    public static Match PlayMatch(GameData data, int players, ulong seed, MatchRules? rules = null, int maxRounds = 60)
    {
        var match = new Match(data, players, seed, rules);
        var bots = new SimpleBot[players];
        for (int p = 0; p < players; p++) bots[p] = new SimpleBot(seed * 31 + (ulong)p + 1);

        while (match.Phase != MatchPhase.Finished && match.Round <= maxRounds)
        {
            for (int p = 0; p < players; p++)
                if (!match.Player(p).IsOut) bots[p].Plan(match, p);

            match.StartBattle();
            while (match.Phase == MatchPhase.Battle)
            {
                for (int p = 0; p < players; p++)
                    if (!match.Player(p).IsOut) bots[p].OnTick(match, p);
                match.Step();
            }

            if (match.Phase != MatchPhase.Draft) break;
            for (int p = 0; p < players; p++)
                if (!match.Player(p).IsOut) bots[p].Draft(match, p);
            match.EndRound();
        }
        return match;
    }
}
