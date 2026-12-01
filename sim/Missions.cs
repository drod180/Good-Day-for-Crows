namespace Crows.Sim;

/// <summary>A mission a player has taken, with the direction it commits to where the mission asks for one.</summary>
public readonly record struct MissionChoice(string MissionId, Direction Direction = Direction.Ahead);

/// <summary>
/// How one mission went in one battle. <see cref="Level"/> is 0 to 3 for graded missions
/// (none, bronze, silver, gold), the number of parts done for multi-part missions, and
/// 0 or 1 for the rest. <see cref="Progress"/> is what a campaign gained this battle.
/// </summary>
public sealed record MissionResult(string MissionId, string Shape, int Level, int Seals, bool Complete, int Progress);

/// <summary>
/// Scores missions from the counters a finished battle holds. Nothing here changes game
/// state, and every rule reads only <see cref="Battle"/>, so any host scores the same way.
/// Where the design leaves a term open, the reading taken is written beside the rule.
/// </summary>
public static class MissionScoring
{
    public const int SealsAllOrNothing = 4;

    private static readonly int Ranged = Array.IndexOf(GameData.Roles, "ranged");

    /// <summary>
    /// Tiers passed, 0 to 3. Rising tiers ("at least") count those the value reaches;
    /// falling tiers ("no more than") count those the value stays within.
    /// </summary>
    public static int Level(int[] tiers, int value)
    {
        bool atMost = tiers[0] > tiers[^1];
        int level = 0;
        foreach (int tier in tiers)
            if (atMost ? value <= tier : value >= tier) level++;
        return level;
    }

    /// <summary>The number a graded or campaign mission is judged on, for one battle.</summary>
    public static int Measure(string metric, Battle battle, int seat)
    {
        switch (metric)
        {
            case "kills_supply_pct":
                return battle.PercentOfSupply(seat, battle.KillValue(seat));

            case "vanguard_kills_supply_pct":
                return battle.PercentOfSupply(seat, battle.KillValue(seat, 0));

            case "squads_destroyed_first_30s":
                return SquadsDestroyedBy(battle, seat, Battle.CentreMarkTick, role: null);

            case "supply_alive_pct_with_25_kills":
                return battle.PercentOfSupply(seat, battle.KillValue(seat)) >= 25
                    ? battle.PercentOfSupply(seat, battle.AliveValue(seat))
                    : 0;

            case "hold_in_contact_seconds":
            {
                // One banner: the best of the three.
                int best = 0;
                for (int b = 0; b < Battle.BannersPerPlayer; b++)
                    best = Math.Max(best, battle.HoldContactTicks(seat, b));
                return best / Battle.TicksPerSecond;
            }

            case "hold_in_contact_seconds_total":
            {
                int total = 0;
                for (int b = 0; b < Battle.BannersPerPlayer; b++) total += battle.HoldContactTicks(seat, b);
                return total / Battle.TicksPerSecond;
            }

            case "supply_in_enemy_zone_pct":
                return battle.PercentOfSupply(seat, battle.PeakValueInEnemyZone(seat));

            case "flank_kills_supply_pct":
            {
                long value = 0;
                for (int b = 0; b < Battle.BannersPerPlayer; b++)
                    value += KillValueFacing(battle, seat, b, Direction.Left) + KillValueFacing(battle, seat, b, Direction.Right);
                return battle.PercentOfSupply(seat, value);
            }

            case "heavy_squads_killed":
                return SquadsDestroyedBy(battle, seat, int.MaxValue, role: "heavy");

            case "ranged_kills_supply_pct":
                return battle.PercentOfSupply(seat, battle.KillValueByRole(seat, Ranged));

            case "armies_outlasted":
                return ArmiesOutlasted(battle, seat);

            case "max_order_changes_with_50_kills":
            {
                if (battle.PercentOfSupply(seat, battle.KillValue(seat)) < 50) return int.MaxValue;
                int changes = 0;
                for (int b = 0; b < Battle.BannersPerPlayer; b++) changes += battle.OrderChanges(seat, b);
                return changes;
            }

            case "deaths_total":
            {
                // Yours, and your enemies' killed by you.
                int total = battle.Kills(seat);
                for (int b = 0; b < Battle.BannersPerPlayer; b++) total += battle.DeathCount(seat, b);
                return total;
            }

            case "advance_kills_total":
            {
                int total = 0;
                for (int b = 0; b < Battle.BannersPerPlayer; b++)
                    foreach (Direction direction in Enum.GetValues<Direction>())
                        total += battle.KillCountUnder(seat, b, Order.Advance, direction);
                return total;
            }

            default:
                throw new ArgumentException($"No rule for metric '{metric}'.", nameof(metric));
        }
    }

    /// <summary>
    /// Scores one mission for one seat. Campaigns come back with this battle's progress and
    /// no seals; the match adds the progress up and pays them.
    /// </summary>
    public static MissionResult Score(MissionDef mission, Battle battle, int seat, Direction chosen)
    {
        switch (mission.Shape)
        {
            case "graded":
            {
                int level = Level(mission.Tiers!, Measure(mission.Metric!, battle, seat));
                return new MissionResult(mission.Id, mission.Shape, level, level, level == 3, 0);
            }

            case "all_or_nothing":
            {
                bool done = AllOrNothing(mission.Id, battle, seat, chosen);
                return new MissionResult(mission.Id, mission.Shape, done ? 1 : 0, done ? SealsAllOrNothing : 0, done, 0);
            }

            case "multi_part":
            {
                int parts = PartsDone(mission.Id, battle, seat);
                bool all = parts == mission.Parts!.Length;
                return new MissionResult(mission.Id, mission.Shape, parts, parts + (all ? 1 : 0), all, 0);
            }

            default: // campaign
            {
                int progress = mission.Metric is "battles_survived_by_unit_type" or "seals_from_other_missions"
                    ? 0 // kept by the match, which knows the roster and the round's seals
                    : Measure(mission.Metric!, battle, seat);
                return new MissionResult(mission.Id, mission.Shape, 0, 0, false, progress);
            }
        }
    }

    /// <summary>
    /// True once a mission's order lock should lift. The lock lifts when the mission is
    /// completed, even mid-battle; a mission judged only at the end never lifts its lock.
    /// </summary>
    public static bool LockReleased(MissionDef mission, Battle battle, int seat, Direction chosen) => mission.Id switch
    {
        "not_one_step_back" => ArmiesOutlasted(battle, seat) >= HalfTheField(battle),
        "all_in" => Outlived(battle, seat, AllInTarget(battle, seat, chosen)),
        "shield_ring" => battle.Tick >= Battle.RingClosedTick && battle.EliminatedAtTick(seat) < 0,
        _ => false,
    };

    /// <summary>
    /// The seat an All In army must wipe out: the neighbour on the chosen side, or for
    /// "ahead" the seat across the ring (with an odd number of players, the nearer-right of the two).
    /// </summary>
    public static int AllInTarget(Battle battle, int seat, Direction chosen)
    {
        int players = battle.PlayerCount;
        return chosen switch
        {
            Direction.Left => (seat - 1 + players) % players,
            Direction.Right => (seat + 1) % players,
            _ => (seat + players / 2) % players,
        };
    }

    private static bool AllOrNothing(string id, Battle battle, int seat, Direction chosen)
    {
        switch (id)
        {
            case "last_man_standing":
                return battle.Winner is int last && last >= 0 && battle.Team(last) == battle.Team(seat) && battle.EliminatedAtTick(seat) < 0;

            case "die_well":
            {
                int mine = battle.EliminatedAtTick(seat);
                if (mine < 0) return false;
                for (int p = 0; p < battle.PlayerCount; p++)
                {
                    int theirs = battle.EliminatedAtTick(p);
                    if (p != seat && theirs >= 0 && theirs < mine) return false;
                }
                return battle.PercentOfSupply(seat, battle.KillValue(seat)) >= 60;
            }

            case "not_one_step_back":
                // The lock is what stops the falling back; this only checks the outlasting.
                return ArmiesOutlasted(battle, seat) >= HalfTheField(battle);

            case "untouched_reserve":
            {
                int reserve = Battle.BannersPerPlayer - 1;
                int squads = 0;
                for (int s = 0; s < battle.SquadCount; s++)
                {
                    SquadRecord squad = battle.Squad(s);
                    if (squad.Extra) continue;
                    if (squad.Owner != seat || squad.Banner != reserve) continue;
                    if (squad.Alive == 0) return false;
                    squads++;
                }
                long others = battle.KillValue(seat) - battle.KillValue(seat, reserve);
                return squads > 0 && battle.PercentOfSupply(seat, others) >= 35;
            }

            case "protect_the_engines":
            {
                int heavies = 0;
                for (int s = 0; s < battle.SquadCount; s++)
                {
                    SquadRecord squad = battle.Squad(s);
                    if (squad.Extra) continue;
                    if (squad.Owner != seat || battle.Defs[squad.TypeIndex].Role != "heavy") continue;
                    if (squad.Alive == 0) return false;
                    heavies++;
                }
                return heavies > 0;
            }

            case "kingslayer":
            {
                // Largest enemy army by supply fielded, then its dearest squad; ties go to the lower number.
                int army = -1;
                for (int p = 0; p < battle.PlayerCount; p++)
                    if (p != seat && (army < 0 || battle.FieldedValue(p) > battle.FieldedValue(army))) army = p;

                int target = -1;
                for (int s = 0; s < battle.SquadCount; s++)
                {
                    SquadRecord squad = battle.Squad(s);
                    if (squad.Extra) continue;
                    if (squad.Owner != army) continue;
                    if (target < 0 || battle.Defs[squad.TypeIndex].Supply > battle.Defs[battle.Squad(target).TypeIndex].Supply)
                        target = s;
                }
                if (target < 0) return false;
                SquadRecord king = battle.Squad(target);
                return king.DestroyedByOwner == seat && king.DestroyedAtTick < 40 * Battle.TicksPerSecond;
            }

            case "all_in":
                return Outlived(battle, seat, AllInTarget(battle, seat, chosen));

            case "shield_ring":
                // Standing behind the shields is not enough: the ring has to have drawn blood.
                return AliveWhenClosed(battle, seat) && battle.PercentOfSupply(seat, battle.KillValue(seat)) >= 25;

            case "perfect_formation":
            {
                // Every banner must still have a squad standing when the crows start to close,
                // or at the end of a battle that never got that far.
                var standing = new bool[Battle.BannersPerPlayer];
                for (int s = 0; s < battle.SquadCount; s++)
                {
                    SquadRecord squad = battle.Squad(s);
                    if (squad.Extra || squad.Owner != seat) continue;
                    if (squad.Alive > 0 || squad.DestroyedAtTick >= Battle.RingStartTick) standing[squad.Banner] = true;
                }
                return standing.All(b => b);
            }

            default:
                throw new ArgumentException($"No rule for mission '{id}'.", nameof(id));
        }
    }

    private static int PartsDone(string id, Battle battle, int seat)
    {
        int done = 0;
        switch (id)
        {
            case "hammer_and_anvil":
            {
                // The anvil and the hammer must be different banners. If one pairing works, both parts count.
                bool anvil = false, hammer = false, pair = false;
                for (int a = 0; a < Battle.BannersPerPlayer; a++)
                {
                    bool holds = battle.HoldContactTicks(seat, a) >= 20 * Battle.TicksPerSecond;
                    anvil |= holds;
                    for (int h = 0; h < Battle.BannersPerPlayer; h++)
                    {
                        bool flanks = battle.PercentOfSupply(seat, FlankKillValue(battle, seat, h)) >= 25;
                        hammer |= flanks;
                        pair |= holds && flanks && a != h;
                    }
                }
                return pair ? 2 : anvil || hammer ? 1 : 0;
            }

            case "two_fronts":
            {
                // "To your left" is read as: by banners ordered left.
                long left = 0, right = 0;
                for (int b = 0; b < Battle.BannersPerPlayer; b++)
                {
                    left += KillValueFacing(battle, seat, b, Direction.Left);
                    right += KillValueFacing(battle, seat, b, Direction.Right);
                }
                if (battle.PercentOfSupply(seat, left) >= 25) done++;
                if (battle.PercentOfSupply(seat, right) >= 25) done++;
                return done;
            }

            case "three_acts":
                if (battle.FirstKillOwner == seat) done++;
                if (battle.CentreCountAtMark(seat) > 0) done++;
                if (AliveWhenClosed(battle, seat)) done++;
                return done;

            case "combined_arms":
                for (int b = 0; b < Battle.BannersPerPlayer; b++)
                    if (battle.PercentOfSupply(seat, battle.KillValue(seat, b)) >= 15) done++;
                return done;

            case "raid_and_return":
            {
                bool reached = false, returned = false;
                for (int b = 0; b < Battle.BannersPerPlayer; b++)
                {
                    if (battle.ReachedEnemyZoneTick(seat, b) < 0) continue;
                    reached = true;
                    returned |= battle.FellBackAfterZone(seat, b) && battle.SquadsAlive(seat, b) > 0;
                }
                return (reached ? 1 : 0) + (returned ? 1 : 0);
            }

            default:
                throw new ArgumentException($"No rule for mission '{id}'.", nameof(id));
        }
    }

    /// <summary>Half of the other armies, rounded up: 1 of 1 or 2, 2 of 3 or 4, and so on.</summary>
    public static int HalfTheField(Battle battle) => Math.Max(1, battle.PlayerCount / 2);

    /// <summary>True if the other army has fallen and this one was still standing when it did.</summary>
    private static bool Outlived(Battle battle, int seat, int other)
    {
        int theirs = battle.EliminatedAtTick(other), mine = battle.EliminatedAtTick(seat);
        return theirs >= 0 && (mine < 0 || mine > theirs);
    }

    /// <summary>Other armies that fell while this one still stood.</summary>
    public static int ArmiesOutlasted(Battle battle, int seat)
    {
        int mine = battle.EliminatedAtTick(seat);
        int count = 0;
        for (int p = 0; p < battle.PlayerCount; p++)
        {
            int theirs = battle.EliminatedAtTick(p);
            if (p != seat && theirs >= 0 && (mine < 0 || mine > theirs)) count++;
        }
        return count;
    }

    /// <summary>
    /// "Alive when the field has closed": still standing at the tick the ring finishes closing,
    /// or the battle ended before then with this army still standing.
    /// </summary>
    private static bool AliveWhenClosed(Battle battle, int seat)
    {
        int mine = battle.EliminatedAtTick(seat);
        return mine < 0 || mine >= Battle.RingClosedTick;
    }

    private static long KillValueFacing(Battle battle, int seat, int banner, Direction direction)
    {
        long value = 0;
        foreach (Order order in Enum.GetValues<Order>()) value += battle.KillValueUnder(seat, banner, order, direction);
        return value;
    }

    private static long FlankKillValue(Battle battle, int seat, int banner) =>
        KillValueFacing(battle, seat, banner, Direction.Left) + KillValueFacing(battle, seat, banner, Direction.Right);

    private static int SquadsDestroyedBy(Battle battle, int seat, int beforeTick, string? role)
    {
        int count = 0;
        for (int s = 0; s < battle.SquadCount; s++)
        {
            SquadRecord squad = battle.Squad(s);
            if (squad.Extra) continue;
            if (squad.DestroyedByOwner != seat || squad.DestroyedAtTick >= beforeTick) continue;
            if (role is not null && battle.Defs[squad.TypeIndex].Role != role) continue;
            count++;
        }
        return count;
    }
}
