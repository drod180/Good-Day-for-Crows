namespace Crows.Sim;

/// <summary>
/// A plain opponent: enough to play a whole match against, to fill empty seats, to take over
/// from a player who drops, and to fill bot-versus-bot runs. It takes the missions its army can
/// actually do, shapes its opening around them, plays for them during the battle, and drafts
/// toward the army it already has.
///
/// It only ever acts by issuing commands, exactly as a player does. It keeps its own random
/// source, so swapping a bot for a person never changes what the match itself deals.
/// </summary>
public sealed class SimpleBot
{
    private const int Vanguard = 0, MainBody = 1, Reserve = 2;

    /// <summary>An enemy this close to a banner's middle is about to be in the fight.</summary>
    private static readonly Fix ContactReach = Fix.FromInt(9);
    private static readonly Fix BowReach = Fix.FromInt(15);

    private readonly DetRandom _rng;

    // What this round's plan asks of each banner once the battle is on.
    private readonly bool[] _holdOnContact = new bool[Battle.BannersPerPlayer];
    private readonly bool[] _stayPut = new bool[Battle.BannersPerPlayer];
    private bool _quiet, _raiding;

    public SimpleBot(ulong seed) => _rng = new DetRandom(seed);

    // ---- Planning ---------------------------------------------------------------------------

    /// <summary>What the bot is about to field, counted by role.</summary>
    private readonly record struct Army(int Squads, int Front, int Ranged, int Shock, int Heavy, int Casters, int SteadyBows, int ReserveSquads, bool AllBanners)
    {
        public bool Has(int count) => count > 0;
    }

    private static Army Muster(Match match, int player, DeployPlan plan)
    {
        PlayerState state = match.Player(player);
        int squads = 0, front = 0, ranged = 0, shock = 0, heavy = 0, casters = 0, bows = 0, reserve = 0;
        var fighting = new bool[Battle.BannersPerPlayer];
        for (int i = 0; i < plan.Banners.Length; i++)
        {
            if (plan.Banners[i] < 0) continue;
            UnitDef unit = match.Data.Units[state.Roster[i].Unit];
            squads++;
            if (unit.Damage > 0) fighting[plan.Banners[i]] = true;
            if (plan.Banners[i] == Reserve) reserve++;
            switch (unit.Role)
            {
                case "ranged": ranged++; if (unit.Ability?.Id == "steady_aim") bows++; break;
                case "shock": shock++; break;
                case "heavy": heavy++; break;
                case "caster": casters++; break;
                default: front++; break;
            }
        }
        return new Army(squads, front, ranged, shock, heavy, casters, bows, reserve, fighting.All(f => f));
    }

    /// <summary>
    /// Seals the bot expects from a mission, in hundredths, given its army and the table.
    /// The numbers come from bot-versus-bot runs (see tools/botrunner stats) and are only a guide.
    /// </summary>
    private static int Worth(MissionDef mission, Match match, int player, Army army)
    {
        int players = match.PlayersStanding;
        PlayerState state = match.Player(player);
        switch (mission.Id)
        {
            case "butchers_bill": return 140;
            case "set_piece": return 240;
            case "combined_arms": return army.AllBanners ? 210 : 60;
            case "clean_hands": return Math.Min(240, 80 * army.Ranged);
            case "outlast": return players >= 4 ? 140 : 90;
            case "three_acts": return 130;
            case "two_fronts": return 110;
            case "flanker": return army.Squads >= 5 ? 130 : 80;
            case "first_blood": return 70 + 20 * army.Shock;
            case "vanguards_glory": return army.Front >= 3 ? 90 : 50;
            case "stand_fast": return 50 + 15 * army.Heavy;
            case "hold_the_line": return army.Front >= 2 ? 90 : 30;
            case "hammer_and_anvil": return army.Front >= 2 && army.Squads >= 5 ? 110 : 40;
            case "deep_strike": return players == 2 ? 70 : 25 + 15 * army.Shock;
            case "raid_and_return": return players == 2 ? 60 : 20;
            case "giant_slayer": return 35;

            case "shield_ring": return 280;
            case "not_one_step_back": return 280;
            case "all_in": return 270;
            case "protect_the_engines": return army.Has(army.Heavy) ? 220 : 0;
            case "last_man_standing": return 400 / players + 20;
            case "kingslayer": return 110;
            case "untouched_reserve": return army.ReserveSquads is 1 or 2 && army.Squads >= 5 ? 130 : 30;
            case "perfect_formation": return army.AllBanners ? 170 : 10;
            case "die_well": return players >= 4 ? 45 : 15;

            case "kingmaker": return 100;
            case "veteran_company": return 85;
            default:
                if (mission.Reward?.Type == "allegiance" && mission.Reward.Faction is string faction)
                {
                    // An allegiance is worth the most to an army already leaning that way.
                    int leaning = state.Roster.Count(s => match.Data.Units[s.Unit].Faction == faction && !match.Data.Units[s.Unit].Common);
                    int index = Array.IndexOf(GameData.Factions, faction);
                    if (index >= 0 && match.HasAllegiance(player, index)) return 20;
                    return (mission.Id == "oath_of_the_crown" ? 50 : 90) + 30 * Math.Min(leaning, 3);
                }
                return mission.Shape == "graded" ? 100 : 60;
        }
    }

    /// <summary>
    /// How much of a mission's worth counts this round, in percent. A campaign keeps its slot
    /// until it is finished and pays a seal a round at best, so with a single slot it shuts
    /// out everything better for rounds on end.
    /// </summary>
    private static int Patience(MissionDef mission, Match match) =>
        mission.Shape != "campaign" ? 100 : match.MissionSlots <= 1 ? 35 : match.MissionSlots == 2 ? 80 : 100;

    /// <summary>
    /// Chooses missions and sets the deployment. Call once per round, while planning.
    /// <paramref name="send"/> must apply each command before it returns.
    /// </summary>
    public void Plan(Match match, int player, Action<Command> send)
    {
        DeployPlan plan = match.DefaultDeployment(player);
        Army army = Muster(match, player, plan);

        var ranked = match.MissionOffers(player)
            .Select((mission, index) => (mission, index, score: Worth(mission, match, player, army) * Patience(mission, match) / 100 + _rng.NextInt(40)))
            .OrderByDescending(x => x.score)
            .ThenBy(x => x.index)
            .ToList();

        var choices = new List<MissionChoice>();
        bool dictated = match.Player(player).Missions.Any(m => Match.DictatesOrders(m.Def));
        bool changes = false; // a mission already chosen needs orders changed mid-battle
        foreach (var (mission, _, _) in ranked)
        {
            if (choices.Count >= match.FreeMissionSlots(player)) break;
            if (Match.DictatesOrders(mission))
            {
                if (dictated) continue;
                dictated = true;
            }
            // Set Piece pays for leaving the orders alone, so it does not sit with a raid.
            if (mission.Id == "set_piece" && changes) continue;
            if (mission.Id == "raid_and_return")
            {
                if (choices.Any(c => c.MissionId == "set_piece")) continue;
                changes = true;
            }
            Direction direction = mission.Id == "all_in" ? WeakestSide(match, player) : Direction.Ahead;
            choices.Add(new MissionChoice(mission.Id, direction));
        }
        send(Command.Missions(player, choices));

        Shape(match, player, plan, army);
        send(Command.Deploy(player, plan));
        send(Command.Ready(player));
    }

    /// <summary>
    /// The direction All In should commit to: toward whichever of the left neighbour, the seat
    /// across and the right neighbour can field the least. Seats are the players still standing,
    /// in order, which is how the next battle will seat them.
    /// </summary>
    private Direction WeakestSide(Match match, int player)
    {
        var seated = Enumerable.Range(0, match.PlayerCount).Where(p => !match.Player(p).IsOut).ToList();
        int seat = seated.IndexOf(player), seats = seated.Count;
        if (seat < 0 || seats <= 2) return Direction.Ahead;

        int Strength(int other)
        {
            int supply = 0;
            foreach (RosterSquad squad in match.Player(other).Roster) supply += match.SupplyOf(other, squad.Unit);
            return Math.Min(supply, match.SupplyCap(other)) * 4 + _rng.NextInt(4);
        }

        (Direction Side, int Seat)[] sides =
        {
            (Direction.Left, (seat - 1 + seats) % seats),
            (Direction.Ahead, (seat + seats / 2) % seats),
            (Direction.Right, (seat + 1) % seats),
        };
        Direction best = Direction.Ahead;
        int least = int.MaxValue;
        foreach (var (side, target) in sides)
        {
            if (target == seat || match.Player(seated[target]).Team == match.Player(player).Team) continue;
            int strength = Strength(seated[target]);
            if (strength < least) { least = strength; best = side; }
        }
        return best;
    }

    /// <summary>Fits the opening orders and formations to the army and to the missions taken.</summary>
    private void Shape(Match match, int player, DeployPlan plan, Army army)
    {
        PlayerState state = match.Player(player);
        ActiveMission? Taken(string id) => state.Missions.FirstOrDefault(m => m.Def.Id == id);
        bool Has(string id) => Taken(id) is not null;

        Array.Clear(_holdOnContact);
        Array.Clear(_stayPut);
        _quiet = Has("set_piece");
        _raiding = Has("raid_and_return");

        // Horse hits hardest in a wedge; bowmen spread out so one stone does not take them all.
        if (army.Has(army.Shock)) plan.Formations[MainBody] = Formation.Wedge;
        if (army.Has(army.Ranged)) plan.Formations[Reserve] = Formation.Loose;

        // A banner of nothing but fast troops would reach the fight alone and be cut down before
        // the rest arrive, so it takes the long way round and comes in from the side.
        var slowest = new UnitSpeed?[Battle.BannersPerPlayer];
        for (int i = 0; i < plan.Banners.Length; i++)
        {
            if (plan.Banners[i] < 0) continue;
            UnitSpeed speed = match.Data.Units[state.Roster[i].Unit].Speed;
            if (slowest[plan.Banners[i]] is not { } known || speed < known) slowest[plan.Banners[i]] = speed;
        }
        bool anySlow = slowest.Any(s => s is { } speed && speed <= UnitSpeed.Medium);
        for (int b = 0; b < Battle.BannersPerPlayer; b++)
        {
            if (!anySlow || slowest[b] is not { } speed || speed < UnitSpeed.Fast) continue;
            plan.Directions[b] = _rng.NextInt(2) == 0 ? Direction.Left : Direction.Right;
        }

        if (Has("hold_the_line") || Has("oath_of_the_crown") || Has("hammer_and_anvil"))
        {
            plan.Formations[Vanguard] = Formation.ShieldWall;
            // With orders free to change, the wall walks out first and plants itself when the enemy is near.
            if (_quiet) plan.Orders[Vanguard] = Order.Hold;
            else _holdOnContact[Vanguard] = true;
        }
        if (Has("flanker") || Has("hammer_and_anvil"))
        {
            plan.Directions[MainBody] = Direction.Left;
            plan.Directions[Reserve] = Direction.Right;
        }
        if (Has("two_fronts"))
        {
            plan.Directions[Vanguard] = Direction.Left;
            plan.Directions[Reserve] = Direction.Right;
            if (plan.Directions[MainBody] == Direction.Ahead && !plan.Banners.Contains(Reserve)) plan.Directions[MainBody] = Direction.Right;
        }
        if (Has("untouched_reserve"))
        {
            plan.Orders[Reserve] = Order.Hold;
            plan.Directions[Reserve] = Direction.AllAround;
            _stayPut[Reserve] = true;
        }

        // Missions that dictate every order come last and overrule the rest.
        if (Taken("all_in") is { } allIn)
            for (int b = 0; b < Battle.BannersPerPlayer; b++) { plan.Orders[b] = Order.Advance; plan.Directions[b] = allIn.Direction; }
        if (Has("shield_ring"))
        {
            for (int b = 0; b < Battle.BannersPerPlayer; b++) { plan.Orders[b] = Order.Hold; plan.Directions[b] = Direction.AllAround; }
            plan.Formations[Vanguard] = Formation.ShieldWall;
        }
    }

    // ---- Battle -----------------------------------------------------------------------------

    /// <summary>Call before every tick of a battle. The bot only acts just before a command beat.</summary>
    public void OnTick(Match match, int player, Action<Command> send)
    {
        Battle? battle = match.Battle;
        int seat = match.SeatOf(player);
        if (battle is null || seat < 0 || battle.TicksToNextBeat != 1 || _quiet) return;
        if (battle.AliveCount(seat) == 0) return;

        Span<Fix> nearest = stackalloc Fix[Battle.BannersPerPlayer];
        Span<bool> bows = stackalloc bool[Battle.BannersPerPlayer];
        Scout(battle, seat, nearest, bows);
        bool ringMoving = battle.Tick >= Battle.RingStartTick;

        for (int banner = 0; banner < Battle.BannersPerPlayer; banner++)
        {
            if (battle.SquadsAlive(seat, banner) == 0) continue;
            BannerState state = battle.Banner(seat, banner);
            Order order = state.HasPending ? state.PendingOrder : state.Order;
            Direction direction = state.HasPending ? state.PendingDirection : state.Direction;
            bool close = nearest[banner] <= ContactReach;
            Order want = order;

            if (_raiding && order == Order.Advance && battle.ReachedEnemyZoneTick(seat, banner) >= 0)
                want = Order.FallBack; // the raid is done once the banner has touched an enemy zone
            else if (_stayPut[banner])
                want = Order.Hold;
            else if (order == Order.Advance && _holdOnContact[banner] && close)
                want = Order.Hold;
            else if (order == Order.Advance && bows[banner] && nearest[banner] <= BowReach && !close)
                want = Order.Hold; // steady aim: bowmen shoot best standing still
            else if (order == Order.Hold && !close && (ringMoving || !_holdOnContact[banner]) && !(bows[banner] && nearest[banner] <= BowReach))
                want = Order.Advance; // nothing to shoot or to hold against: go and find it

            if (want == order) continue;
            Direction facing = want == Order.Advance && direction == Direction.AllAround ? Direction.Ahead : direction;
            if (match.OrderAllowed(player, want, facing)) send(Command.Order(player, banner, want, facing));
        }
    }

    /// <summary>
    /// For each of the seat's banners: the distance from its middle to the nearest enemy, and
    /// whether it is a banner of bowmen who shoot better under Hold.
    /// </summary>
    private static void Scout(Battle battle, int seat, Span<Fix> nearest, Span<bool> bows)
    {
        Span<FixVec2> sum = stackalloc FixVec2[Battle.BannersPerPlayer];
        Span<int> count = stackalloc int[Battle.BannersPerPlayer];
        Span<int> steady = stackalloc int[Battle.BannersPerPlayer];
        ReadOnlySpan<Unit> units = battle.Units;
        foreach (ref readonly Unit unit in units)
        {
            if (!unit.Alive || unit.Owner != seat) continue;
            sum[unit.Banner] += unit.Position;
            count[unit.Banner]++;
            if (battle.Defs[unit.TypeIndex].Ability?.Id == "steady_aim") steady[unit.Banner]++;
        }

        Fix far = Fix.FromInt(1000);
        for (int b = 0; b < Battle.BannersPerPlayer; b++)
        {
            nearest[b] = far;
            bows[b] = count[b] > 0 && steady[b] * 2 >= count[b];
            if (count[b] == 0) continue;
            FixVec2 middle = sum[b] / Fix.FromInt(count[b]);
            Fix best = far * far;
            foreach (ref readonly Unit unit in units)
            {
                if (!unit.Alive || battle.Team(unit.Owner) == battle.Team(seat)) continue;
                Fix d = (unit.Position - middle).LengthSquared;
                if (d < best) best = d;
            }
            nearest[b] = Fix.Sqrt(best);
        }
    }

    // ---- Draft ------------------------------------------------------------------------------

    /// <summary>Takes its picks from the draft. Call once per round, during the draft.</summary>
    public void Draft(Match match, int player, Action<Command> send)
    {
        DraftSet? draft = match.Draft(player);
        PlayerState state = match.Player(player);
        if (draft is null) { send(Command.Ready(player)); return; }

        // A poor hand is worth a reroll while one is free.
        if (draft.PicksLeft > 0 && (draft.Rerolls > 0 || state.FreeRerolls > 0) && BestOffer(match, player, draft, bonus: false).Score < 12)
            send(Command.Reroll(player));

        while (draft.PicksLeft > 0 || draft.BonusPicksLeft > 0)
        {
            var (best, _, swap) = BestOffer(match, player, draft, bonus: draft.PicksLeft <= 0);
            if (best < 0) break;
            int taken = draft.Taken.Count;
            send(Command.Pick(player, best, swap));
            if (draft.Taken.Count == taken) break; // refused: stop rather than ask again
        }
        send(Command.Ready(player));
    }

    /// <summary>The offer the bot likes most, its score, and the roster squad it would replace (or -1).</summary>
    private (int Index, int Score, int Swap) BestOffer(Match match, int player, DraftSet draft, bool bonus)
    {
        PlayerState state = match.Player(player);
        GameData data = match.Data;
        int supply = 0, common = -1;
        var roles = new Dictionary<string, int>();
        var factions = new Dictionary<string, int>();
        for (int i = 0; i < state.Roster.Count; i++)
        {
            UnitDef unit = data.Units[state.Roster[i].Unit];
            supply += match.SupplyOf(player, state.Roster[i].Unit);
            roles[unit.Role] = roles.GetValueOrDefault(unit.Role) + 1;
            if (unit.Common) { if (common < 0) common = i; }
            else factions[unit.Faction] = factions.GetValueOrDefault(unit.Faction) + 1;
        }
        int nextCap = match.SupplyCap(player) + match.Rules.SupplyCapPerRound;
        int Owned(string unitId) => state.Roster.Count(s => data.Units[s.Unit].Id == unitId);
        int Role(string role) => roles.GetValueOrDefault(role);
        int front = Role("chaff") + Role("line");

        // The faction the army leans to: one it is sworn to, else the one it has most of.
        string? leaning = null;
        for (int f = 0; f < GameData.Factions.Length; f++)
            if (match.HasAllegiance(player, f)) leaning ??= GameData.Factions[f];
        leaning ??= factions.OrderByDescending(f => f.Value).ThenBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key).FirstOrDefault();

        int best = -1, bestScore = int.MinValue, bestSwap = -1;
        for (int i = 0; i < draft.Offers.Count; i++)
        {
            if (draft.Taken.Contains(i) || (i >= draft.BonusStart) != bonus) continue;
            Offer offer = draft.Offers[i];
            int swap = -1, kind;
            switch (offer.Kind)
            {
                case OfferKind.Recruit:
                {
                    UnitDef unit = data.Unit(offer.Id);
                    bool fits = supply + match.SupplyOf(player, data.UnitIndex(offer.Id)) <= nextCap;
                    // No room: a better unit can take a common squad's place instead.
                    if (!fits && !unit.Common && common >= 0) swap = common;
                    kind = fits ? 6 : swap >= 0 ? 5 : -4;
                    if (unit.Faction == leaning && !unit.Common) kind += 3;
                    kind += unit.Role switch
                    {
                        "caster" => Role("caster") == 0 ? 1 : -8,                      // one is plenty
                        "ranged" => Role("ranged") * 2 < front ? 3 : -2,               // bows need a line in front
                        "chaff" or "line" => front <= Role("ranged") + Role("shock") ? 4 : unit.Common ? -2 : 1,
                        "heavy" => 3,
                        _ => Role("shock") < 2 ? 2 : 0,
                    };
                    break;
                }
                case OfferKind.Upgrade:
                {
                    // An upgrade for a unit the army does not field is a wasted pick.
                    int owned = Owned(Array.Find(data.Offers.Upgrades, u => u.Id == offer.Id)?.Unit ?? "");
                    kind = owned == 0 ? -20 : 3 + 2 * Math.Min(owned, 3);
                    break;
                }
                case OfferKind.Hero:
                    kind = state.Hero is not null ? -100
                        : 7 + (Array.Find(data.Offers.Heroes, h => h.Id == offer.Id)?.Faction == leaning ? 3 : 0);
                    break;
                case OfferKind.Relic:
                    kind = state.Relics.Count >= data.Offers.Limits.Relics ? -100
                        : offer.Id switch
                        {
                            "powder_keg" => Role("heavy") == 0 ? 0 : 6,
                            "heart_of_the_mountain" => Role("heavy") == 0 ? -5 : 8,
                            "fletchers_kit" => Role("ranged") == 0 ? -5 : 4 + 2 * Math.Min(3, Role("ranged")),
                            "whetstone" => 5 + Math.Min(3, Role("line") + Role("shock")),
                            "ragged_standard" => 3 + 2 * Math.Min(3, Role("chaff")),
                            "war_table" => 8,
                            "keepstone" => state.BaseHealth * 2 < match.Rules.BaseHealth ? 9 : 5,
                            _ => 6,
                        };
                    break;
                default:
                    if (state.Doctrines.Count >= data.Offers.Limits.Doctrines) { kind = -100; break; }
                    kind = offer.Id switch
                    {
                        "deep_reserves" => 9,
                        "green_flood" => 2 + 3 * Math.Min(3, Owned("goblin_rabble") + Owned("goblin_slingers")),
                        "chivalry" or "horse_lords" => Role("shock") > 0 ? 4 + 2 * Math.Min(3, Role("shock")) : -5,
                        "siege_train" => Role("heavy") > 0 ? 5 + 2 * Math.Min(2, Role("heavy")) : -5,
                        "arrow_storm" => Role("ranged") > 0 ? 3 + 2 * Math.Min(3, Role("ranged")) : -5,
                        "kings_archers" => Role("ranged") > 0 && leaning == "crown" ? 4 + 2 * Math.Min(3, Role("ranged")) : -5,
                        "sergeants" => Role("line") > 0 ? 3 + 2 * Math.Min(3, Role("line")) : -5,
                        "levy_en_masse" => 2 + 2 * Math.Min(4, Role("chaff")),
                        "death_march" => 2 * Math.Min(4, Owned("bone_thralls") + Owned("grave_guard") + Owned("skeleton_archers") + Owned("bone_colossus")) - 2,
                        "bone_tithe" => leaning == "grave" ? 7 : 3,
                        "red_mist" => leaning == "horde" ? 9 : 4,
                        "might_makes_right" => Role("heavy") > 0 ? 6 : -5,
                        "free_company" => match.Allegiances(player).Count == 0 && leaning is null ? 6 : -5,
                        "fresh_reserves" => Role("ranged") + Role("caster") > 0 ? 4 : 0,
                        _ => Array.Find(data.Offers.Doctrines, d => d.Id == offer.Id)?.Faction is string faction
                            ? (faction == leaning ? 7 : 1)
                            : 4,
                    };
                    break;
            }
            int score = Array.IndexOf(GameData.Rarities, offer.Rarity) * 6 + kind + _rng.NextInt(3);
            if (score > bestScore)
            {
                best = i;
                bestScore = score;
                bestSwap = swap;
            }
        }
        return (best, bestScore, bestSwap);
    }

    // ---- Whole matches ----------------------------------------------------------------------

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
