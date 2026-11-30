namespace Crows.Sim;

public enum MatchPhase
{
    /// <summary>Players choose missions and set their deployment. Hosts run the two timers themselves.</summary>
    Planning,
    Battle,
    Draft,
    Finished,
}

/// <summary>The numbers a match runs on. All are first guesses to tune in playtests.</summary>
public sealed class MatchRules
{
    public int BaseHealth { get; init; } = 100;
    public int SupplyCapStart { get; init; } = 12;
    public int SupplyCapPerRound { get; init; } = 2;
    public int FreeRerollsPerMatch { get; init; } = 1;

    /// <summary>A loser's base takes this much, plus the per-round amount times the round number...</summary>
    public int BaseDamageFlat { get; init; } = 5;
    public int BaseDamagePerRound { get; init; } = 2;
    /// <summary>...plus the winner's surviving supply, plus this much for each army that fell after it.</summary>
    public int BaseDamagePerLaterArmy { get; init; } = 2;

    /// <summary>A battle that somehow outlives this is called a draw.</summary>
    public int MaxBattleSeconds { get; init; } = 300;

    /// <summary>Units that can be recruited. The default is the first playable roster of 8.</summary>
    public string[] UnitPool { get; init; } =
    {
        "levy_spearmen", "bone_thralls", "goblin_rabble",
        "men_at_arms", "longbowmen", "orc_warriors", "goblin_slingers", "troll",
    };

    /// <summary>Missions never offered. Kingmaker pays a relic, and relics are not built yet.</summary>
    public string[] ExcludedMissions { get; init; } = { "kingmaker" };
}

public sealed class RosterSquad
{
    /// <summary>Index into <see cref="GameData.Units"/>.</summary>
    public int Unit { get; init; }
    /// <summary>The banner this squad joins unless a deployment says otherwise.</summary>
    public int Banner { get; set; }
}

public sealed class ActiveMission
{
    public required MissionDef Def { get; init; }
    public Direction Direction { get; init; }
    /// <summary>Campaigns only: progress carried across rounds.</summary>
    public int Progress { get; internal set; }
    internal int[]? Streaks;
    internal int TakenInRound;
}

/// <summary>What a player fields and how each banner opens the battle.</summary>
public sealed class DeployPlan
{
    /// <summary>One entry per roster squad: its banner (0 to 2), or -1 to leave it out.</summary>
    public required int[] Banners { get; init; }
    public Order[] Orders { get; init; } = { Order.Advance, Order.Advance, Order.Advance };
    public Direction[] Directions { get; init; } = { Direction.Ahead, Direction.Ahead, Direction.Ahead };
    public Formation[] Formations { get; init; } = { Formation.Line, Formation.Line, Formation.Line };
}

public sealed record RoundResult(int Round, int Seals, int BaseDamage, bool WonBattle, IReadOnlyList<MissionResult> Missions);

public sealed class PlayerState
{
    internal readonly List<RosterSquad> RosterList = new();
    internal readonly List<string> UpgradeList = new();
    internal readonly List<string> DoctrineList = new();
    internal readonly List<ActiveMission> MissionList = new();
    internal readonly List<string> CampaignsDone = new();
    internal int[] Allegiance = Array.Empty<int>();

    public int Index { get; internal init; }
    public int BaseHealth { get; internal set; }
    public int FreeRerolls { get; internal set; }
    /// <summary>The round in which this player's base fell, or -1.</summary>
    public int OutInRound { get; internal set; } = -1;
    public bool IsOut => OutInRound >= 0;

    public IReadOnlyList<RosterSquad> Roster => RosterList;
    public IReadOnlyList<string> Upgrades => UpgradeList;
    public IReadOnlyList<string> Doctrines => DoctrineList;
    public IReadOnlyList<ActiveMission> Missions => MissionList;
    public IReadOnlyList<string> CompletedCampaigns => CampaignsDone;

    /// <summary>Allegiance points with a faction (an index into <see cref="GameData.Factions"/>).</summary>
    public int AllegiancePoints(int faction) => Allegiance[faction];
}

/// <summary>
/// A whole match: rounds of missions, deployment, battle, aftermath and draft, until one
/// base is left. Like <see cref="Battle"/> it is deterministic: the same data, seed and
/// calls give the same match on every machine, so it can run under lockstep too.
///
/// Draft and offer rules are in MatchDraft.cs.
/// </summary>
public sealed partial class Match
{
    private readonly GameData _data;
    private readonly MatchRules _rules;
    private readonly DetRandom _rng;
    private readonly PlayerState[] _players;
    private readonly List<MissionDef>[] _missionOffers;
    private readonly DeployPlan?[] _plans;
    private readonly DraftSet?[] _drafts;
    private readonly RoundResult?[] _results;
    private readonly int[] _playerToSeat;
    private int[] _seatToPlayer = Array.Empty<int>();

    public int Round { get; private set; }
    public MatchPhase Phase { get; private set; }
    public Battle? Battle { get; private set; }
    public int PlayerCount => _players.Length;
    public MatchRules Rules => _rules;
    public GameData Data => _data;

    public Match(GameData data, int players, ulong seed, MatchRules? rules = null)
    {
        if (players < 2 || players > Sim.Battle.MaxPlayers)
            throw new ArgumentOutOfRangeException(nameof(players), "A match has 2 to 8 players.");

        _data = data;
        _rules = rules ?? new MatchRules();
        _rng = new DetRandom(seed);
        _players = new PlayerState[players];
        _missionOffers = new List<MissionDef>[players];
        _plans = new DeployPlan?[players];
        _drafts = new DraftSet?[players];
        _results = new RoundResult?[players];
        _playerToSeat = new int[players];

        for (int p = 0; p < players; p++)
        {
            var player = new PlayerState
            {
                Index = p,
                BaseHealth = _rules.BaseHealth,
                FreeRerolls = _rules.FreeRerollsPerMatch,
                Allegiance = new int[GameData.Factions.Length],
            };

            // Everyone starts with the common pool: one squad of each chaff unit, one per banner.
            int banner = 0;
            foreach (string id in _rules.UnitPool)
            {
                if (!data.Unit(id).Common) continue;
                player.RosterList.Add(new RosterSquad { Unit = data.UnitIndex(id), Banner = banner % Sim.Battle.BannersPerPlayer });
                banner++;
            }

            _players[p] = player;
            _missionOffers[p] = new List<MissionDef>();
        }

        BeginRound();
    }

    // ---- Reading the match ---------------------------------------------------------------

    public PlayerState Player(int player) => _players[player];

    /// <summary>The winner once the match is finished: a player, or -1 if no base was left standing.</summary>
    public int? Winner
    {
        get
        {
            if (Phase != MatchPhase.Finished) return null;
            for (int p = 0; p < _players.Length; p++)
                if (!_players[p].IsOut) return p;
            return -1;
        }
    }

    public int PlayersStanding => _players.Count(p => !p.IsOut);

    /// <summary>This player's seat in the current battle, or -1 if they are not in it.</summary>
    public int SeatOf(int player) => Battle is null ? -1 : _playerToSeat[player];

    /// <summary>The player sitting in a seat of the current battle.</summary>
    public int PlayerInSeat(int seat) => _seatToPlayer[seat];

    public int SupplyCap(int player) =>
        _rules.SupplyCapStart + (Round - 1) * _rules.SupplyCapPerRound
        + (_players[player].DoctrineList.Contains("deep_reserves") ? 2 : 0);

    public int MissionSlots => StepFor(_data.MissionRules.SlotsByRound, s => s.FromRound, Round).Slots;

    /// <summary>Slots this player can still fill this round: campaigns in progress keep theirs.</summary>
    public int FreeMissionSlots(int player) =>
        Math.Max(0, MissionSlots - _players[player].MissionList.Count(CarriedOver));

    private bool CarriedOver(ActiveMission mission) => mission.Def.Shape == "campaign" && mission.TakenInRound < Round;

    public IReadOnlyList<MissionDef> MissionOffers(int player) => _missionOffers[player];

    /// <summary>How the last battle went for this player, or null before the first one.</summary>
    public RoundResult? LastResult(int player) => _results[player];

    // ---- Planning ------------------------------------------------------------------------

    /// <summary>
    /// Takes missions for the coming battle, replacing any taken earlier this round.
    /// Each must be on offer; no more than the free slots; and at most one may dictate orders.
    /// </summary>
    public void ChooseMissions(int player, IReadOnlyList<MissionChoice> choices)
    {
        Require(MatchPhase.Planning);
        PlayerState state = _players[player];
        if (choices.Count > FreeMissionSlots(player))
            throw new ArgumentException("More missions than free slots.", nameof(choices));

        var taken = new List<ActiveMission>();
        foreach (MissionChoice choice in choices)
        {
            MissionDef? def = _missionOffers[player].Find(m => m.Id == choice.MissionId);
            if (def is null) throw new ArgumentException($"Mission '{choice.MissionId}' is not on offer.", nameof(choices));
            if (taken.Any(m => m.Def.Id == def.Id)) throw new ArgumentException("The same mission twice.", nameof(choices));
            if (def.Lock == "all_advance_one_direction" && choice.Direction == Direction.AllAround)
                throw new ArgumentException("All In needs one direction.", nameof(choices));
            taken.Add(new ActiveMission { Def = def, Direction = choice.Direction, TakenInRound = Round });
        }

        var all = state.MissionList.Where(CarriedOver).Concat(taken).ToList();
        if (all.Count(m => DictatesOrders(m.Def)) > 1)
            throw new ArgumentException("Two missions that each dictate every order cannot be taken together.", nameof(choices));

        state.MissionList.RemoveAll(m => !CarriedOver(m));
        state.MissionList.AddRange(taken);
    }

    public static bool DictatesOrders(MissionDef mission) =>
        mission.Lock is "all_advance_one_direction" or "all_hold_all_around";

    /// <summary>Sets what a player fields. Without one, <see cref="DefaultDeployment"/> is used.</summary>
    public void SetDeployment(int player, DeployPlan plan)
    {
        Require(MatchPhase.Planning);
        PlayerState state = _players[player];
        int banners = Sim.Battle.BannersPerPlayer;
        if (plan.Banners.Length != state.RosterList.Count) throw new ArgumentException("One banner entry per roster squad.", nameof(plan));
        if (plan.Orders.Length != banners || plan.Directions.Length != banners || plan.Formations.Length != banners)
            throw new ArgumentException("One order, direction and formation per banner.", nameof(plan));

        int supply = 0;
        for (int i = 0; i < plan.Banners.Length; i++)
        {
            if (plan.Banners[i] < -1 || plan.Banners[i] >= banners) throw new ArgumentException("Banners are 0 to 2, or -1.", nameof(plan));
            if (plan.Banners[i] >= 0) supply += _data.Units[state.RosterList[i].Unit].Supply;
        }
        if (supply > SupplyCap(player)) throw new ArgumentException($"{supply} supply is over the cap of {SupplyCap(player)}.", nameof(plan));
        if (supply == 0) throw new ArgumentException("An army needs at least one squad.", nameof(plan));
        _plans[player] = plan;
    }

    /// <summary>
    /// Fields as much as the supply cap allows, better units first, each squad in its usual
    /// banner, everything advancing ahead in line.
    /// </summary>
    public DeployPlan DefaultDeployment(int player)
    {
        PlayerState state = _players[player];
        int[] order = Enumerable.Range(0, state.RosterList.Count)
            .OrderBy(i => _data.Units[state.RosterList[i].Unit].Common ? 1 : 0)
            .ThenByDescending(i => _data.Units[state.RosterList[i].Unit].Supply)
            .ThenBy(i => i)
            .ToArray();

        var banners = new int[state.RosterList.Count];
        Array.Fill(banners, -1);
        int left = SupplyCap(player);
        foreach (int i in order)
        {
            int supply = _data.Units[state.RosterList[i].Unit].Supply;
            if (supply > left) continue;
            banners[i] = state.RosterList[i].Banner;
            left -= supply;
        }
        return new DeployPlan { Banners = banners };
    }

    // ---- Battle --------------------------------------------------------------------------

    public void StartBattle()
    {
        Require(MatchPhase.Planning);

        _seatToPlayer = Enumerable.Range(0, _players.Length).Where(p => !_players[p].IsOut).ToArray();
        Array.Fill(_playerToSeat, -1);
        for (int seat = 0; seat < _seatToPlayer.Length; seat++) _playerToSeat[_seatToPlayer[seat]] = seat;

        // Upgrades change a unit for one player only, so each seat gets its own copy of the types it fields.
        var defs = new List<UnitDef>();
        var typeOf = new int[_seatToPlayer.Length][];
        var plans = new DeployPlan[_seatToPlayer.Length];
        for (int seat = 0; seat < _seatToPlayer.Length; seat++)
        {
            int p = _seatToPlayer[seat];
            plans[seat] = _plans[p] ?? DefaultDeployment(p);
            typeOf[seat] = new int[_data.Units.Length];
            Array.Fill(typeOf[seat], -1);
            for (int i = 0; i < plans[seat].Banners.Length; i++)
            {
                int unit = _players[p].RosterList[i].Unit;
                if (plans[seat].Banners[i] < 0 || typeOf[seat][unit] >= 0) continue;
                typeOf[seat][unit] = defs.Count;
                defs.Add(EffectiveUnit(_players[p], _data.Units[unit]));
            }
        }

        ulong battleSeed = ((ulong)_rng.NextUInt() << 32) | _rng.NextUInt();
        var battle = new Battle(defs, battleSeed, _seatToPlayer.Length);
        Battle = battle;

        for (int seat = 0; seat < _seatToPlayer.Length; seat++)
        {
            int p = _seatToPlayer[seat];
            DeployPlan plan = plans[seat];
            FixVec2 home = battle.Home(seat);
            FixVec2 facing = (FixVec2.Zero - home) / home.Length;
            var across = new FixVec2(facing.Y, -facing.X);

            for (int banner = 0; banner < Sim.Battle.BannersPerPlayer; banner++)
            {
                int inBanner = plan.Banners.Count(b => b == banner);
                int placed = 0;
                for (int i = 0; i < plan.Banners.Length; i++)
                {
                    if (plan.Banners[i] != banner) continue;
                    // Vanguard in front, reserve behind, squads side by side within the deployment zone.
                    Fix depth = Fix.FromInt((1 - banner) * 5);
                    Fix lateral = Fix.FromInt(Math.Clamp((2 * placed - (inBanner - 1)) * 3, -8, 8));
                    battle.AddSquad(seat, banner, typeOf[seat][_players[p].RosterList[i].Unit], home + facing * depth + across * lateral);
                    placed++;
                }

                OpeningOrder(p, plan, banner, out Order order, out Direction direction);
                battle.QueueOrder(seat, banner, order, direction);
                battle.QueueFormation(seat, banner, plan.Formations[banner]);
            }
        }

        Phase = MatchPhase.Battle;
    }

    /// <summary>
    /// Queues an order for the next command beat. Returns false, and queues nothing, if one of
    /// the player's missions forbids it.
    /// </summary>
    public bool QueueOrder(int player, int banner, Order order, Direction direction)
    {
        Require(MatchPhase.Battle);
        if (!OrderAllowed(player, order, direction)) return false;
        Battle!.QueueOrder(_playerToSeat[player], banner, order, direction);
        return true;
    }

    /// <summary>Queues a formation for the next command beat, unless a mission forbids changing it.</summary>
    public bool QueueFormation(int player, int banner, Formation formation)
    {
        Require(MatchPhase.Battle);
        if (_players[player].MissionList.Any(m => m.Def.Lock == "no_formation_change")) return false;
        Battle!.QueueFormation(_playerToSeat[player], banner, formation);
        return true;
    }

    /// <summary>True if no mission lock of this player's forbids the order right now.</summary>
    public bool OrderAllowed(int player, Order order, Direction direction)
    {
        foreach (ActiveMission mission in _players[player].MissionList)
        {
            if (mission.Def.Lock is null) continue;
            if (Battle is not null && MissionScoring.LockReleased(mission.Def, Battle, _playerToSeat[player], mission.Direction))
                continue;

            switch (mission.Def.Lock)
            {
                case "no_fall_back" when order == Order.FallBack:
                case "all_advance_one_direction" when order != Order.Advance || direction != mission.Direction:
                case "all_hold_all_around" when order != Order.Hold || direction != Direction.AllAround:
                    return false;
            }
        }
        return true;
    }

    /// <summary>Advances the battle one tick, and settles the round when the battle ends.</summary>
    public void Step()
    {
        Require(MatchPhase.Battle);
        Battle battle = Battle!;
        battle.Step();
        if (battle.Winner is not null || battle.Tick >= _rules.MaxBattleSeconds * Sim.Battle.TicksPerSecond)
            EndBattle();
    }

    // ---- Aftermath -----------------------------------------------------------------------

    private void EndBattle()
    {
        Battle battle = Battle!;
        int winnerSeat = battle.Winner ?? -1;
        int survivors = winnerSeat >= 0 ? (int)(battle.AliveValue(winnerSeat) / battle.ValueScale) : 0;

        for (int seat = 0; seat < _seatToPlayer.Length; seat++)
        {
            PlayerState player = _players[_seatToPlayer[seat]];
            var results = new List<MissionResult>();
            int seals = 0;

            foreach (ActiveMission mission in player.MissionList)
            {
                if (mission.Def.Shape == "campaign") continue;
                MissionResult result = MissionScoring.Score(mission.Def, battle, seat, mission.Direction);
                results.Add(result);
                seals += result.Seals;
            }

            int sealsFromOthers = seals;
            foreach (ActiveMission campaign in player.MissionList.Where(m => m.Def.Shape == "campaign").ToList())
            {
                int before = campaign.Progress;
                campaign.Progress = CampaignProgress(campaign, battle, seat, sealsFromOthers);
                bool advanced = campaign.Progress > before;
                bool complete = campaign.Progress >= campaign.Def.Target!.Value;
                if (advanced) seals++;
                results.Add(new MissionResult(campaign.Def.Id, "campaign", 0, advanced ? 1 : 0, complete, campaign.Progress));

                if (!complete) continue;
                PayCampaign(player, campaign);
                player.MissionList.Remove(campaign);
                player.CampaignsDone.Add(campaign.Def.Id);
            }

            int damage = 0;
            if (seat != winnerSeat)
            {
                int mine = battle.EliminatedAtTick(seat);
                int later = 0;
                for (int other = 0; other < _seatToPlayer.Length; other++)
                    if (other != seat && other != winnerSeat && mine >= 0 && battle.EliminatedAtTick(other) > mine) later++;

                damage = _rules.BaseDamageFlat + _rules.BaseDamagePerRound * Round + survivors + _rules.BaseDamagePerLaterArmy * later;
                player.BaseHealth -= damage;
                if (player.BaseHealth <= 0) player.OutInRound = Round;
            }

            _results[player.Index] = new RoundResult(Round, seals, damage, seat == winnerSeat, results);
        }

        if (PlayersStanding <= 1)
        {
            Phase = MatchPhase.Finished;
            return;
        }

        for (int p = 0; p < _players.Length; p++)
            _drafts[p] = _players[p].IsOut ? null : BuildDraft(_players[p], _results[p]!.Seals);
        Phase = MatchPhase.Draft;
    }

    private int CampaignProgress(ActiveMission campaign, Battle battle, int seat, int sealsFromOthers)
    {
        switch (campaign.Def.Metric)
        {
            case "seals_from_other_missions":
                return campaign.Progress + sealsFromOthers;

            case "battles_survived_by_unit_type":
            {
                // A unit type survives a battle if it was fielded and one of its squads is still standing.
                campaign.Streaks ??= new int[_data.Units.Length];
                var fielded = new bool[_data.Units.Length];
                var survived = new bool[_data.Units.Length];
                for (int s = 0; s < battle.SquadCount; s++)
                {
                    SquadRecord squad = battle.Squad(s);
                    if (squad.Owner != seat) continue;
                    int unit = _data.UnitIndex(battle.Defs[squad.TypeIndex].Id);
                    fielded[unit] = true;
                    survived[unit] |= squad.Alive > 0;
                }
                int best = 0;
                for (int unit = 0; unit < fielded.Length; unit++)
                {
                    if (fielded[unit]) campaign.Streaks[unit] = survived[unit] ? campaign.Streaks[unit] + 1 : 0;
                    best = Math.Max(best, campaign.Streaks[unit]);
                }
                // Progress never drops, so a broken streak just stops paying until it is beaten.
                return Math.Max(campaign.Progress, best);
            }

            default:
                return campaign.Progress + MissionScoring.Measure(campaign.Def.Metric!, battle, seat);
        }
    }

    private void PayCampaign(PlayerState player, ActiveMission campaign)
    {
        MissionReward? reward = campaign.Def.Reward;
        if (reward is null) return;

        switch (reward.Type)
        {
            case "allegiance":
                AddAllegiance(player, Array.IndexOf(GameData.Factions, reward.Faction), _data.Offers.Allegiance.PointsPerCampaign);
                break;

            case "free_upgrade":
            {
                // An upgrade for the unit type that carried the streak, if one is left to give.
                int unit = campaign.Streaks is null ? -1 : Array.IndexOf(campaign.Streaks, campaign.Streaks.Max());
                if (unit < 0) break;
                UpgradeDef? upgrade = Array.Find(_data.Offers.Upgrades, u =>
                    u.Unit == _data.Units[unit].Id && UpgradeWorks(u.Id) && !player.UpgradeList.Contains(u.Id));
                if (upgrade is not null) player.UpgradeList.Add(upgrade.Id);
                break;
            }
        }
    }

    // ---- Rounds --------------------------------------------------------------------------

    /// <summary>Closes the draft, whether or not everyone has picked, and opens the next round.</summary>
    public void EndRound()
    {
        Require(MatchPhase.Draft);
        BeginRound();
    }

    private void BeginRound()
    {
        Round++;
        Phase = MatchPhase.Planning;
        Battle = null;

        for (int p = 0; p < _players.Length; p++)
        {
            PlayerState player = _players[p];
            _plans[p] = null;
            _drafts[p] = null;
            _missionOffers[p].Clear();
            if (player.IsOut) continue;

            player.MissionList.RemoveAll(m => m.Def.Shape != "campaign");
            DrawMissionOffers(player);
        }
    }

    private void DrawMissionOffers(PlayerState player)
    {
        int free = FreeMissionSlots(player.Index);
        if (free == 0) return;

        var eligible = _data.Missions.Where(m => MissionEligible(player, m)).ToList();
        int count = free + _data.MissionRules.ExtraOffersBeyondSlots + (player.DoctrineList.Contains("war_council") ? 1 : 0);
        for (int i = 0; i < count && eligible.Count > 0; i++)
        {
            int pick = _rng.NextInt(eligible.Count);
            _missionOffers[player.Index].Add(eligible[pick]);
            eligible.RemoveAt(pick);
        }
    }

    private bool MissionEligible(PlayerState player, MissionDef mission)
    {
        if (_rules.ExcludedMissions.Contains(mission.Id)) return false;
        if (player.MissionList.Any(m => m.Def.Id == mission.Id) || player.CampaignsDone.Contains(mission.Id)) return false;

        foreach (string need in mission.Needs)
        {
            bool met = need switch
            {
                "own_ranged" => Owns(player, "ranged"),
                "own_heavy" => Owns(player, "heavy"),
                "enemy_owns_heavy" => _players.Any(other => other != player && !other.IsOut && Owns(other, "heavy")),
                "players_3_plus" => PlayersStanding >= 3,
                _ => false,
            };
            if (!met) return false;
        }
        return true;
    }

    private bool Owns(PlayerState player, string role) =>
        player.RosterList.Any(squad => _data.Units[squad.Unit].Role == role);

    private void OpeningOrder(int player, DeployPlan plan, int banner, out Order order, out Direction direction)
    {
        order = plan.Orders[banner];
        direction = plan.Directions[banner];
        if (OrderAllowed(player, order, direction)) return;

        // A mission lock overrides the plan.
        foreach (ActiveMission mission in _players[player].MissionList)
        {
            switch (mission.Def.Lock)
            {
                case "all_advance_one_direction":
                    order = Order.Advance;
                    direction = mission.Direction;
                    return;
                case "all_hold_all_around":
                    order = Order.Hold;
                    direction = Direction.AllAround;
                    return;
            }
        }
        order = Order.Hold; // only "no fall back" is left
    }

    private void Require(MatchPhase phase)
    {
        if (Phase != phase) throw new InvalidOperationException($"The match is in {Phase}, not {phase}.");
    }

    private static T StepFor<T>(T[] steps, Func<T, int> from, int value)
    {
        T found = steps[0];
        foreach (T step in steps)
            if (from(step) <= value) found = step;
        return found;
    }

    /// <summary>Puts chosen missions on offer so a test can take them.</summary>
    internal void OfferMissionsForTest(int player, params string[] ids)
    {
        _missionOffers[player].Clear();
        foreach (string id in ids)
            _missionOffers[player].Add(Array.Find(_data.Missions, m => m.Id == id) ?? throw new KeyNotFoundException(id));
    }
}
