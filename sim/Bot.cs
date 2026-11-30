namespace Crows.Sim;

/// <summary>
/// A plain opponent: enough to play a whole match against, to fill empty seats, to take over
/// from a player who drops, and to fill bot-versus-bot runs. It takes the safest missions on
/// offer, shapes its opening around them, makes one or two obvious mid-battle calls, and drafts
/// the best card it can field.
///
/// It only ever acts by issuing commands, exactly as a player does. It keeps its own random
/// source, so swapping a bot for a person never changes what the match itself deals.
/// </summary>
public sealed class SimpleBot
{
    private readonly DetRandom _rng;

    public SimpleBot(ulong seed) => _rng = new DetRandom(seed);

    /// <summary>
    /// Chooses missions and sets the deployment. Call once per round, while planning.
    /// <paramref name="send"/> must apply each command before it returns.
    /// </summary>
    public void Plan(Match match, int player, Action<Command> send)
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
        send(Command.Missions(player, choices));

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
        send(Command.Deploy(player, plan));
        send(Command.Ready(player));
    }

    /// <summary>Call before every tick of a battle. The bot only acts just before a command beat.</summary>
    public void OnTick(Match match, int player, Action<Command> send)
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
                send(Command.Order(player, banner, Order.FallBack, state.Direction));
                continue;
            }

            // Once the crows start closing there is nothing left to gain by standing still.
            if (state.Order == Order.Hold && battle.Tick >= Battle.RingStartTick)
                send(Command.Order(player, banner, Order.Advance, Direction.Ahead));
        }
    }

    /// <summary>Takes its picks from the draft. Call once per round, during the draft.</summary>
    public void Draft(Match match, int player, Action<Command> send)
    {
        DraftSet? draft = match.Draft(player);
        PlayerState state = match.Player(player);

        while (draft is not null && (draft.PicksLeft > 0 || draft.BonusPicksLeft > 0))
        {
            bool bonus = draft.PicksLeft <= 0;
            int supply = 0;
            for (int i = 0; i < state.Roster.Count; i++) supply += match.SupplyOf(player, state.Roster[i].Unit);
            int nextCap = match.SupplyCap(player) + match.Rules.SupplyCapPerRound;
            int common = -1;
            for (int i = 0; i < state.Roster.Count && common < 0; i++)
                if (match.Data.Units[state.Roster[i].Unit].Common) common = i;

            int best = -1, bestScore = int.MinValue;
            bool bestSwaps = false;
            for (int i = 0; i < draft.Offers.Count; i++)
            {
                if (draft.Taken.Contains(i) || (i >= draft.BonusStart) != bonus) continue;
                Offer offer = draft.Offers[i];
                bool swaps = false;
                int kind;
                switch (offer.Kind)
                {
                    case OfferKind.Recruit:
                    {
                        UnitDef unit = match.Data.Unit(offer.Id);
                        bool fits = supply + match.SupplyOf(player, match.Data.UnitIndex(offer.Id)) <= nextCap;
                        // No room: a better unit can take a common squad's place instead.
                        swaps = !fits && !unit.Common && common >= 0;
                        kind = fits ? 6 : swaps ? 5 : 1;
                        break;
                    }
                    case OfferKind.Upgrade: kind = 5; break;
                    case OfferKind.Hero: kind = state.Hero is null ? 8 : 2; break;
                    case OfferKind.Relic: kind = state.Relics.Count < match.Data.Offers.Limits.Relics ? 6 : -100; break;
                    default: kind = state.Doctrines.Count < match.Data.Offers.Limits.Doctrines ? 4 : -100; break;
                }
                int score = Array.IndexOf(GameData.Rarities, offer.Rarity) * 10 + kind + _rng.NextInt(3);
                if (score > bestScore)
                {
                    best = i;
                    bestScore = score;
                    bestSwaps = swaps;
                }
            }

            if (best < 0) break;
            int taken = draft.Taken.Count;
            send(Command.Pick(player, best, bestSwaps ? common : -1));
            if (draft.Taken.Count == taken) break; // refused: stop rather than ask again
        }
        send(Command.Ready(player));
    }

    private static int Appeal(MissionDef mission) => mission.Shape switch
    {
        "graded" => 3,
        "multi_part" => 2,
        "campaign" => 2,
        _ => 1,
    };

    /// <summary>Plays a whole match between bots, start to finish, and returns it.</summary>
    public static Match PlayMatch(GameData data, int players, ulong seed, MatchRules? rules = null, int maxRounds = 60) =>
        PlaySession(data, players, seed, rules, maxRounds).Match;

    /// <summary>Plays a whole match between bots through a session, optionally keeping every command applied.</summary>
    public static MatchSession PlaySession(GameData data, int players, ulong seed, MatchRules? rules = null, int maxRounds = 60, List<Command>? log = null)
    {
        var session = new MatchSession(data, players, seed, rules);
        Match match = session.Match;
        var bots = new SimpleBot[players];
        for (int p = 0; p < players; p++) bots[p] = new SimpleBot(seed * 31 + (ulong)p + 1);

        void Send(Command command)
        {
            log?.Add(command);
            session.Apply(command);
        }

        while (match.Phase != MatchPhase.Finished && match.Round <= maxRounds)
        {
            for (int p = 0; p < players; p++)
                if (!match.Player(p).IsOut) bots[p].Plan(match, p, Send);

            Send(Command.StartBattle());
            while (match.Phase == MatchPhase.Battle)
            {
                for (int p = 0; p < players; p++)
                    if (!match.Player(p).IsOut) bots[p].OnTick(match, p, Send);
                Send(Command.Ticks(1));
            }

            if (match.Phase != MatchPhase.Draft) break;
            for (int p = 0; p < players; p++)
                if (!match.Player(p).IsOut) bots[p].Draft(match, p, Send);
            Send(Command.EndDraft());
        }
        return session;
    }
}
