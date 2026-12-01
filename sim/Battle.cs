using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Crows.Sim.Tests")]

namespace Crows.Sim;

public enum Order : byte { Advance, Hold, FallBack }

public enum Direction : byte { Ahead, Left, Right, AllAround }

public struct Unit
{
    public int Id;
    public int Owner;
    public int Banner;
    public int Squad;
    public int TypeIndex;
    public FixVec2 Position;
    public int Health;
    public int Cooldown;
    public bool Alive;
    /// <summary>Ticks since this soldier last struck; a long enough run makes a charge.</summary>
    public int Run;
    public int LastHit;
    public int SlowUntil;
}

/// <summary>What one banner is doing, and what it has been told to do on the next command beat.</summary>
public struct BannerState
{
    public Order Order;
    public Direction Direction;
    public int Waypoint;
    public bool HasPending;
    public Order PendingOrder;
    public Direction PendingDirection;
    public Formation Formation;
    public bool HasPendingFormation;
    public Formation PendingFormation;
}

/// <summary>
/// The deterministic battle. Same unit data, same seed and same calls produce the same
/// state on every machine, which <see cref="StateHash"/> lets hosts verify.
///
/// Players sit evenly around a ring. Each commands up to three banners with an order
/// and a direction; new orders take effect on the command beat. A ring of crows closes
/// on the centre so that armies always meet.
///
/// Formations live in Formations.cs, the mission counters in BattleStats.cs, and abilities,
/// faction rules, doctrines, relics and heroes in Abilities.cs.
/// </summary>
public sealed partial class Battle
{
    public const int TicksPerSecond = 20;
    public const int AttackIntervalTicks = 20;
    public const int BeatTicks = 8 * TicksPerSecond;
    public const int BannersPerPlayer = 3;
    public const int MaxPlayers = 8;

    public const int RingStartTick = 45 * TicksPerSecond;
    public const int RingClosedTick = 90 * TicksPerSecond;
    public const int RingStartRadius = 62;
    public const int RingClosedRadius = 12;
    public const int RingDamagePerSecond = 3;

    private const int FieldHalf = 64;
    private const int CellShift = 2; // cells are 4 field units wide
    private const int CellsPerSide = (FieldHalf * 2) >> CellShift;

    private static readonly Fix SquadSpacing = Fix.One;
    private static readonly Fix SpawnJitter = Fix.FromRatio(1, 10);
    private static readonly Fix EngageRadius = Fix.FromInt(10);
    private static readonly Fix HoldReach = Fix.FromInt(3);
    private static readonly Fix WaypointReach = Fix.FromInt(6);
    private static readonly Fix HomeReach = Fix.FromInt(4);
    private static readonly Fix MinSeparation = Fix.FromRatio(7, 10);
    private static readonly Fix RanksSeparation = Fix.FromRatio(9, 20);
    private static readonly Fix FallBackSpeedUp = Fix.FromRatio(5, 4);
    private static readonly Fix FlankOffset = Fix.FromRatio(5, 9);
    private static readonly Fix FieldLimit = Fix.FromInt(FieldHalf) - Fix.FromRatio(1, 100);
    private const int SquadColumns = 6;

    // Base positions in thousandths of a field unit, for 2 to 8 players on a ring of radius 45.
    private static readonly int[][] HomeTable =
    {
        new[] { 45000, 0, -45000, 0 },
        new[] { 45000, 0, -22500, 38971, -22500, -38971 },
        new[] { 45000, 0, 0, 45000, -45000, 0, 0, -45000 },
        new[] { 45000, 0, 13906, 42798, -36406, 26450, -36406, -26450, 13906, -42798 },
        new[] { 45000, 0, 22500, 38971, -22500, 38971, -45000, 0, -22500, -38971, 22500, -38971 },
        new[] { 45000, 0, 28057, 35182, -10013, 43872, -40544, 19525, -40544, -19525, -10013, -43872, 28057, -35182 },
        new[] { 45000, 0, 31820, 31820, 0, 45000, -31820, 31820, -45000, 0, -31820, -31820, 0, -45000, 31820, -31820 },
    };

    private readonly UnitDef[] _defs;
    private readonly Fix[] _rangeByType;
    private readonly Fix[] _speedByType;
    private readonly DetRandom _rng;
    private readonly FixVec2[] _homes;
    private readonly BannerState[] _banners;
    private readonly int[] _alive;
    private readonly int[] _kills;
    private readonly int[] _eliminatedAtTick;
    private readonly FixVec2[] _armyCentre;
    private readonly FixVec2[] _bannerCentre;
    private readonly int[] _bannerAlive;
    private readonly Fix[] _bannerPace;

    private Unit[] _units = new Unit[256];
    private int[] _pendingDamage = new int[256];
    private int[] _lastAttacker = new int[256];
    private FixVec2[] _push = new FixVec2[256];
    private FixVec2[] _nextPosition = new FixVec2[256];
    private bool[] _slowed = new bool[256];
    private int[] _cellItems = new int[256];
    private readonly int[] _cellStart = new int[CellsPerSide * CellsPerSide + 1];
    private readonly int[] _cellFill = new int[CellsPerSide * CellsPerSide];
    private int _nextSquad;

    public int Tick { get; private set; }
    public int UnitCount { get; private set; }
    public int PlayerCount { get; }

    public Battle(IReadOnlyList<UnitDef> defs, ulong seed, int playerCount = 2, IReadOnlyList<SeatSetup>? setups = null)
    {
        if (playerCount < 2 || playerCount > MaxPlayers)
            throw new ArgumentOutOfRangeException(nameof(playerCount), "A battle has 2 to 8 players.");

        PlayerCount = playerCount;
        _defs = defs.ToArray();
        _rng = new DetRandom(seed);
        _rangeByType = _defs.Select(d => RangeOf(d.Range)).ToArray();
        _speedByType = _defs.Select(d => SpeedOf(d.Speed)).ToArray();

        int[] table = HomeTable[playerCount - 2];
        _homes = new FixVec2[playerCount];
        for (int p = 0; p < playerCount; p++)
            _homes[p] = new FixVec2(Fix.FromRatio(table[p * 2], 1000), Fix.FromRatio(table[p * 2 + 1], 1000));

        _banners = new BannerState[playerCount * BannersPerPlayer];
        for (int b = 0; b < _banners.Length; b++)
            _banners[b] = new BannerState { Order = Order.Advance, Direction = Direction.AllAround };

        _alive = new int[playerCount];
        _kills = new int[playerCount];
        _eliminatedAtTick = new int[playerCount];
        Array.Fill(_eliminatedAtTick, -1);
        _armyCentre = new FixVec2[playerCount];
        _bannerCentre = new FixVec2[_banners.Length];
        _bannerAlive = new int[_banners.Length];
        _bannerPace = new Fix[_banners.Length];
        InitStats();
        InitAbilities(setups);
    }

    public ReadOnlySpan<Unit> Units => _units.AsSpan(0, UnitCount);

    /// <summary>The unit types this battle was built with; a unit's TypeIndex points into it.</summary>
    public IReadOnlyList<UnitDef> Defs => _defs;

    /// <summary>Where a player's base stands.</summary>
    public FixVec2 Home(int owner) => _homes[owner];

    public BannerState Banner(int owner, int banner) => _banners[owner * BannersPerPlayer + banner];

    /// <summary>Enemy soldiers this player's units have killed.</summary>
    public int Kills(int owner) => _kills[owner];

    /// <summary>The tick on which this army was wiped out, or -1 while it still stands.</summary>
    public int EliminatedAtTick(int owner) => _eliminatedAtTick[owner];

    /// <summary>Distance a unit can strike from, in field units.</summary>
    public static Fix RangeOf(UnitRange range) => range switch
    {
        UnitRange.Melee => Fix.FromRatio(3, 2),
        UnitRange.Short => Fix.FromInt(8),
        UnitRange.Long => Fix.FromInt(16),
        UnitRange.VeryLong => Fix.FromInt(30),
        _ => throw new ArgumentOutOfRangeException(nameof(range)),
    };

    /// <summary>Distance moved per tick, in field units.</summary>
    public static Fix SpeedOf(UnitSpeed speed) => speed switch
    {
        UnitSpeed.Slow => Fix.FromRatio(8, 100),
        UnitSpeed.Medium => Fix.FromRatio(10, 100),
        UnitSpeed.Fast => Fix.FromRatio(14, 100),
        UnitSpeed.VeryFast => Fix.FromRatio(18, 100),
        _ => throw new ArgumentOutOfRangeException(nameof(speed)),
    };

    /// <summary>Radius of the ring of crows on a given tick. Units outside it take damage.</summary>
    public static Fix RingRadiusAt(int tick)
    {
        if (tick <= RingStartTick) return Fix.FromInt(RingStartRadius);
        if (tick >= RingClosedTick) return Fix.FromInt(RingClosedRadius);
        int shrink = (RingStartRadius - RingClosedRadius) * (tick - RingStartTick);
        return Fix.FromInt(RingStartRadius) - Fix.FromRatio(shrink, RingClosedTick - RingStartTick);
    }

    /// <summary>Adds one squad in a block centred on <paramref name="center"/>. Returns the squad number.</summary>
    public int AddSquad(int owner, int banner, int typeIndex, FixVec2 center)
    {
        if (owner < 0 || owner >= PlayerCount) throw new ArgumentOutOfRangeException(nameof(owner));
        if (banner < 0 || banner >= BannersPerPlayer) throw new ArgumentOutOfRangeException(nameof(banner));

        var def = _defs[typeIndex];
        int squad = NewSquad(owner, banner, typeIndex, def.SquadSize, extra: false);
        _squadAlive[squad] = def.SquadSize;
        _fieldedValue[owner] += def.Supply * ValueScale;
        int rows = (def.SquadSize + SquadColumns - 1) / SquadColumns;
        Fix half = Fix.FromRatio(1, 2);

        // The block is laid out facing the centre of the field, so every seat forms up alike.
        Fix fromCentre = center.Length;
        FixVec2 facing = fromCentre > Fix.Zero ? (FixVec2.Zero - center) / fromCentre : new FixVec2(Fix.One, Fix.Zero);
        var across = new FixVec2(facing.Y, -facing.X);

        for (int i = 0; i < def.SquadSize; i++)
        {
            int column = i % SquadColumns;
            int row = i / SquadColumns;
            Fix offsetX = (Fix.FromInt(column) - Fix.FromInt(SquadColumns - 1) * half) * SquadSpacing;
            Fix offsetY = (Fix.FromInt(row) - Fix.FromInt(rows - 1) * half) * SquadSpacing;
            var jitter = new FixVec2(_rng.NextFixCentered(SpawnJitter), _rng.NextFixCentered(SpawnJitter));

            EnsureCapacity(UnitCount + 1);
            _units[UnitCount] = new Unit
            {
                Id = UnitCount,
                Owner = owner,
                Banner = banner,
                Squad = squad,
                TypeIndex = typeIndex,
                Position = Clamp(center + across * offsetX - facing * offsetY + jitter),
                Health = def.Health,
                Cooldown = 0,
                Alive = true,
                LastHit = -1000,
            };
            UnitCount++;
        }
        _alive[owner] += def.SquadSize;
        return squad;
    }

    /// <summary>Adds a squad to the main body (banner 1).</summary>
    public int AddSquad(int owner, int typeIndex, FixVec2 center) => AddSquad(owner, 1, typeIndex, center);

    /// <summary>
    /// Queues an order for a banner. It takes effect on the next command beat, and a later
    /// order queued before that beat replaces it. This is the only player input to a battle.
    /// </summary>
    public void QueueOrder(int owner, int banner, Order order, Direction direction)
    {
        ref BannerState state = ref _banners[owner * BannersPerPlayer + banner];
        state.HasPending = true;
        state.PendingOrder = order;
        state.PendingDirection = direction;
    }

    /// <summary>Ticks until queued orders next take effect; 0 means they apply on the coming tick.</summary>
    public int TicksToNextBeat => (BeatTicks - Tick % BeatTicks) % BeatTicks;

    /// <summary>Advances the battle by one tick. Units act in id order; damage lands at the end of the tick.</summary>
    public void Step()
    {
        Events.Clear();
        bool beat = Tick % BeatTicks == 0;
        if (beat) ApplyPendingOrders();

        BuildGrid();
        ComputeCentres();
        if (beat && BeatEffects())
        {
            BuildGrid();
            ComputeCentres();
        }
        AdvanceWaypoints();
        ComputeSquads();
        ComputeBannerMods();
        if (_anyUpkeep && Tick % TicksPerSecond == 0) Upkeep();

        // A banner marches at the pace of its slowest squad, so it arrives as one body.
        // Once the enemy is near, every soldier closes at his own speed.
        Array.Fill(_bannerPace, Fix.FromInt(1));
        for (int i = 0; i < UnitCount; i++)
        {
            if (!_units[i].Alive) continue;
            int b = _units[i].Owner * BannersPerPlayer + _units[i].Banner;
            if (_speedByType[_units[i].TypeIndex] < _bannerPace[b]) _bannerPace[b] = _speedByType[_units[i].TypeIndex];
        }

        Array.Clear(_pendingDamage, 0, UnitCount);
        ApplyKeg();
        Fix ringRadius = RingRadiusAt(Tick);
        Fix ringInner = ringRadius - Fix.One;
        Fix ringInnerSquared = ringInner * ringInner;

        for (int i = 0; i < UnitCount; i++)
        {
            ref Unit unit = ref _units[i];
            if (!unit.Alive) continue;
            if (unit.Cooldown > 0) unit.Cooldown--;
            if (unit.Run < ChargeRunTicks) unit.Run++;
            FixVec2 stood = unit.Position;

            int type = unit.TypeIndex;
            int bannerIndex = unit.Owner * BannersPerPlayer + unit.Banner;
            ref readonly BannerState banner = ref _banners[bannerIndex];
            Fix speed = _speedByType[type] * _bannerSpeed[bannerIndex];
            if (unit.SlowUntil > Tick) speed *= SlowFactor;
            if (_anyCold && _coldAgainst[unit.Owner] && _corpseDensity[CellIndex(unit.Position)] >= 2) speed *= ColdFactor;

            // The crows give no choice: anyone at the edge is walked toward the centre.
            if (unit.Position.LengthSquared > ringInnerSquared)
            {
                MoveToward(ref unit, FixVec2.Zero, speed);
                _nextPosition[i] = unit.Position;
                unit.Position = stood;
                continue;
            }

            Ability ability = _abilityByType[type];
            Fix range = _rangeByType[type];
            Fix search = range > EngageRadius ? range : EngageRadius;
            int near = NearestEnemy(i, search, out Fix nearSquared);
            int target = near;
            Fix distanceSquared = nearSquared;
            if (ability == Ability.MinimumRange)
                target = NearestBeyond(i, _minRangeByType[type], range, out distanceSquared);
            else if (ability == Ability.Ethereal && near >= 0)
            {
                int rear = RearTarget(i, out Fix rearSquared);
                if (rear >= 0) { target = rear; distanceSquared = rearSquared; }
            }

            bool inRange = target >= 0 && distanceSquared <= range * range;
            bool inContact = near >= 0 && nearSquared <= HoldReach * HoldReach;
            if (inContact) _bannerContact[bannerIndex] = true;
            bool fights = _defs[type].Damage > 0;

            switch (banner.Order)
            {
                case Order.Hold:
                    if (inRange) Strike(i, target, bannerIndex);
                    else if (inContact && fights && ability != Ability.MinimumRange) MoveToward(ref unit, _units[near].Position, speed);
                    else if (_squadHasFrame[unit.Squad]) MoveToward(ref unit, SlotPosition(i, banner.Formation), speed);
                    break;

                case Order.FallBack:
                    if (inRange) Strike(i, target, bannerIndex);
                    if ((_homes[unit.Owner] - unit.Position).LengthSquared > HomeReach * HomeReach)
                        MoveToward(ref unit, _homes[unit.Owner], speed * FallBackSpeedUp);
                    break;

                default:
                    if (inRange) Strike(i, target, bannerIndex);
                    if (ability == Ability.Skirmish && near >= 0 && nearSquared < SkirmishKeep * SkirmishKeep)
                        MoveAway(ref unit, _units[near].Position, speed * SkirmishPace);
                    else if (inRange || (near >= 0 && ability == Ability.MinimumRange)) { }
                    else if (target >= 0) MoveToward(ref unit, _units[target].Position, speed);
                    else
                    {
                        Fix pace = _bannerPace[bannerIndex] * _bannerSpeed[bannerIndex];
                        Fix march = speed < pace ? speed : pace;
                        if (_squadHasFrame[unit.Squad]) MarchToSlot(ref unit, SlotPosition(i, banner.Formation), march);
                        else if (TryGetGoal(unit.Owner, unit.Banner, banner, out FixVec2 goal)) MoveToward(ref unit, goal, march);
                    }
                    break;
            }

            // Nobody sees a move until everyone has acted, so no seat gets the first blow.
            _nextPosition[i] = unit.Position;
            unit.Position = stood;
        }

        for (int i = 0; i < UnitCount; i++)
            if (_units[i].Alive) _units[i].Position = _nextPosition[i];

        Separate();
        ApplyDamage(ringRadius);
        RecordTick();
        Tick++;
    }

    public int AliveCount(int owner) => _alive[owner];

    /// <summary>
    /// A seat of the only side left, -1 if nobody is left, or null while two or more sides still
    /// fight. Without teams every seat is its own side, so this is simply the last army standing.
    /// </summary>
    public int? Winner
    {
        get
        {
            int found = -1;
            for (int p = 0; p < PlayerCount; p++)
            {
                if (_alive[p] == 0) continue;
                if (found != -1 && _team[found] != _team[p]) return null;
                if (found == -1) found = p;
            }
            return found;
        }
    }

    /// <summary>FNV-1a hash of the whole game state. Hosts compare it to detect a desync.</summary>
    public ulong StateHash()
    {
        ulong hash = 14695981039346656037UL;
        Mix(ref hash, (ulong)Tick);
        Mix(ref hash, _rng.State);
        Mix(ref hash, (ulong)PlayerCount);
        Mix(ref hash, (ulong)UnitCount);
        for (int i = 0; i < UnitCount; i++)
        {
            ref readonly Unit unit = ref _units[i];
            Mix(ref hash, (ulong)unit.Id);
            Mix(ref hash, (ulong)unit.Owner);
            Mix(ref hash, (ulong)unit.Banner);
            Mix(ref hash, (ulong)unit.Squad);
            Mix(ref hash, (ulong)unit.TypeIndex);
            Mix(ref hash, (ulong)unit.Position.X.Raw);
            Mix(ref hash, (ulong)unit.Position.Y.Raw);
            Mix(ref hash, (ulong)unit.Health);
            Mix(ref hash, (ulong)unit.Cooldown);
            Mix(ref hash, unit.Alive ? 1UL : 0UL);
        }
        for (int b = 0; b < _banners.Length; b++)
        {
            ref readonly BannerState state = ref _banners[b];
            Mix(ref hash, (ulong)state.Order);
            Mix(ref hash, (ulong)state.Direction);
            Mix(ref hash, (ulong)state.Waypoint);
            Mix(ref hash, state.HasPending ? 1UL : 0UL);
            Mix(ref hash, (ulong)state.PendingOrder);
            Mix(ref hash, (ulong)state.PendingDirection);
            Mix(ref hash, (ulong)state.Formation);
            Mix(ref hash, state.HasPendingFormation ? 1UL : 0UL);
            Mix(ref hash, (ulong)state.PendingFormation);
        }
        for (int p = 0; p < PlayerCount; p++)
        {
            Mix(ref hash, (ulong)_kills[p]);
            Mix(ref hash, (ulong)_eliminatedAtTick[p]);
        }
        HashStats(ref hash);
        HashAbilities(ref hash);
        return hash;
    }

    private void ApplyPendingOrders()
    {
        for (int b = 0; b < _banners.Length; b++)
        {
            ref BannerState state = ref _banners[b];

            if (state.HasPendingFormation)
            {
                // The opening formation, set before the first beat, is not a change.
                if (Tick > 0 && state.PendingFormation != state.Formation)
                {
                    _bannerFormationChanges[b]++;
                    _formationChangedNow[b] = true;
                }
                state.Formation = state.PendingFormation;
                state.HasPendingFormation = false;
            }

            if (!state.HasPending) continue;
            bool changed = state.PendingOrder != state.Order || state.PendingDirection != state.Direction;
            if (Tick > 0 && changed) _bannerOrderChanges[b]++;
            if (state.PendingOrder == Order.FallBack && _bannerReachedZoneTick[b] >= 0)
                _bannerFellBackAfterZone[b] = true;
            bool turned = state.PendingDirection != state.Direction;
            state.Order = state.PendingOrder;
            state.Direction = state.PendingDirection;
            state.Waypoint = 0;
            state.HasPending = false;
            if ((changed || Tick == 0) && (_anyDrums || _heroKind[b / BannersPerPlayer] == HeroKind.LanceCaptain))
                OrderGiven(b, turned);
        }
    }

    /// <summary>War drums and the Lance Captain both answer to a fresh order.</summary>
    private void OrderGiven(int bannerIndex, bool turned)
    {
        int owner = bannerIndex / BannersPerPlayer, banner = bannerIndex % BannersPerPlayer;
        bool lance = turned && HeroIn(bannerIndex, HeroKind.LanceCaptain);
        for (int i = 0; i < UnitCount; i++)
        {
            ref Unit unit = ref _units[i];
            if (!unit.Alive || unit.Owner != owner || unit.Banner != banner) continue;
            Ability ability = _abilityByType[unit.TypeIndex];
            if (ability == Ability.WarDrums && _banners[bannerIndex].Order == Order.Advance)
                _drumsUntil[bannerIndex] = Tick + 2 * BeatTicks;
            if (lance && ability == Ability.Charge) unit.Run = ChargeRunTicks;
        }
    }

    /// <summary>
    /// Marching in formation: a soldier's place runs a little ahead of him. One who has got
    /// ahead of the rest is closer to his place and slows, so the ranks sort themselves out.
    /// </summary>
    private static void MarchToSlot(ref Unit unit, FixVec2 slot, Fix speed)
    {
        Fix distance = (slot - unit.Position).Length;
        MoveToward(ref unit, slot, distance >= MarchLead ? speed : speed * distance / MarchLead);
    }

    private static void MoveToward(ref Unit unit, FixVec2 target, Fix step)
    {
        FixVec2 delta = target - unit.Position;
        Fix distance = delta.Length;
        if (distance <= step)
        {
            unit.Position = target;
            return;
        }
        unit.Position = Clamp(unit.Position + delta * step / distance);
    }

    /// <summary>
    /// Where an advancing banner marches when no enemy is near. Left and right aim at the
    /// neighbouring bases; ahead aims at the centre. With two players, left and right swing
    /// wide of the centre first. Once the route is walked, the banner hunts the nearest army.
    /// </summary>
    private bool TryGetGoal(int owner, int bannerIndex, in BannerState banner, out FixVec2 goal)
    {
        if (banner.Direction != Direction.AllAround)
        {
            int count = WaypointCount(banner.Direction);
            if (banner.Waypoint < count)
            {
                goal = WaypointAt(owner, banner.Direction, banner.Waypoint);
                return true;
            }
        }

        // Hunt: the nearest enemy army's centre, measured from this banner's own centre.
        FixVec2 from = _bannerCentre[owner * BannersPerPlayer + bannerIndex];
        int best = -1;
        Fix bestDistance = Fix.Zero;
        for (int p = 0; p < PlayerCount; p++)
        {
            if (_team[p] == _team[owner] || _alive[p] == 0) continue;
            Fix d = (_armyCentre[p] - from).LengthSquared;
            if (best < 0 || d < bestDistance)
            {
                best = p;
                bestDistance = d;
            }
        }
        goal = best >= 0 ? _armyCentre[best] : FixVec2.Zero;
        return best >= 0;
    }

    private int WaypointCount(Direction direction) =>
        direction == Direction.Ahead ? 1 : PlayerCount == 2 ? 2 : 1;

    private FixVec2 WaypointAt(int owner, Direction direction, int index)
    {
        if (direction == Direction.Ahead) return FixVec2.Zero;

        // Facing the centre from home, the left-hand neighbour is the previous seat.
        int neighbour = direction == Direction.Left
            ? (owner - 1 + PlayerCount) % PlayerCount
            : (owner + 1) % PlayerCount;

        if (PlayerCount == 2 && index == 0)
        {
            // Swing wide: a point beside the centre, perpendicular to the line between the bases.
            FixVec2 facing = FixVec2.Zero - _homes[owner];
            FixVec2 left = new FixVec2(-facing.Y, facing.X) * FlankOffset;
            return direction == Direction.Left ? left : FixVec2.Zero - left;
        }
        return _homes[neighbour];
    }

    private void AdvanceWaypoints()
    {
        for (int b = 0; b < _banners.Length; b++)
        {
            ref BannerState state = ref _banners[b];
            if (state.Order != Order.Advance || state.Direction == Direction.AllAround) continue;
            if (_bannerAlive[b] == 0 || state.Waypoint >= WaypointCount(state.Direction)) continue;
            FixVec2 waypoint = WaypointAt(b / BannersPerPlayer, state.Direction, state.Waypoint);
            if ((_bannerCentre[b] - waypoint).LengthSquared <= WaypointReach * WaypointReach) state.Waypoint++;
        }
    }

    private void ComputeCentres()
    {
        Span<long> sums = stackalloc long[(PlayerCount + _banners.Length) * 2];
        Span<int> armyCount = stackalloc int[PlayerCount];
        Array.Clear(_bannerAlive);

        for (int i = 0; i < UnitCount; i++)
        {
            ref readonly Unit unit = ref _units[i];
            if (!unit.Alive) continue;
            int b = unit.Owner * BannersPerPlayer + unit.Banner;
            sums[unit.Owner * 2] += unit.Position.X.Raw;
            sums[unit.Owner * 2 + 1] += unit.Position.Y.Raw;
            sums[(PlayerCount + b) * 2] += unit.Position.X.Raw;
            sums[(PlayerCount + b) * 2 + 1] += unit.Position.Y.Raw;
            armyCount[unit.Owner]++;
            _bannerAlive[b]++;
        }

        for (int p = 0; p < PlayerCount; p++)
            if (armyCount[p] > 0)
                _armyCentre[p] = new FixVec2(
                    Fix.FromRaw(sums[p * 2] / armyCount[p]),
                    Fix.FromRaw(sums[p * 2 + 1] / armyCount[p]));

        for (int b = 0; b < _banners.Length; b++)
            if (_bannerAlive[b] > 0)
                _bannerCentre[b] = new FixVec2(
                    Fix.FromRaw(sums[(PlayerCount + b) * 2] / _bannerAlive[b]),
                    Fix.FromRaw(sums[(PlayerCount + b) * 2 + 1] / _bannerAlive[b]));
    }

    /// <summary>Pushes overlapping soldiers apart so that bodies take up room.</summary>
    private void Separate()
    {
        Fix minSquared = MinSeparation * MinSeparation;
        Fix ranksSquared = RanksSeparation * RanksSeparation;
        Fix half = Fix.FromRatio(1, 2);
        Fix nudge = Fix.FromRatio(1, 20);

        for (int i = 0; i < UnitCount; i++)
        {
            _push[i] = FixVec2.Zero;
            ref readonly Unit unit = ref _units[i];
            if (!unit.Alive) continue;

            int cx = CellOf(unit.Position.X), cy = CellOf(unit.Position.Y);
            FixVec2 push = FixVec2.Zero;
            for (int y = Math.Max(cy - 1, 0); y <= Math.Min(cy + 1, CellsPerSide - 1); y++)
                for (int x = Math.Max(cx - 1, 0); x <= Math.Min(cx + 1, CellsPerSide - 1); x++)
                {
                    int cell = y * CellsPerSide + x;
                    for (int k = _cellStart[cell]; k < _cellStart[cell + 1]; k++)
                    {
                        int j = _cellItems[k];
                        if (j == i) continue;
                        if (_anyEthereal && _units[j].Owner != unit.Owner
                            && (_abilityByType[unit.TypeIndex] == Ability.Ethereal || _abilityByType[_units[j].TypeIndex] == Ability.Ethereal))
                            continue;
                        FixVec2 away = unit.Position - _units[j].Position;
                        Fix d2 = away.LengthSquared;
                        if (d2 >= minSquared) continue;
                        // Men of one squad in formation can slip past each other to reach their places.
                        bool ranks = _units[j].Squad == unit.Squad && _squadHasFrame[unit.Squad];
                        if (ranks && d2 >= ranksSquared) continue;
                        Fix room = ranks ? RanksSeparation : MinSeparation;
                        if (d2 == Fix.Zero)
                        {
                            // Exactly stacked: split by id so the pair agrees on who goes where.
                            push += new FixVec2(i < j ? nudge : -nudge, Fix.Zero);
                            continue;
                        }
                        Fix d = Fix.Sqrt(d2);
                        push += away * ((room - d) * half) / d;
                    }
                }
            _push[i] = push;
        }

        for (int i = 0; i < UnitCount; i++)
        {
            if (!_units[i].Alive) continue;
            FixVec2 push = _push[i];
            if (push.X == Fix.Zero && push.Y == Fix.Zero) continue;
            _units[i].Position = Clamp(_units[i].Position + push);
        }
    }

    private void ApplyDamage(Fix ringRadius)
    {
        bool secondMark = Tick % TicksPerSecond == 0;
        int bleed = 0;
        if (secondMark && Tick >= RingClosedTick)
            bleed = 1 + (Tick - RingClosedTick) / TicksPerSecond / 5;
        Fix ringSquared = ringRadius * ringRadius;

        for (int i = 0; i < UnitCount; i++)
        {
            ref Unit unit = ref _units[i];
            if (!unit.Alive) continue;

            int damage = _pendingDamage[i];
            bool struck = damage > 0;
            if (_slowed[i])
            {
                _slowed[i] = false;
                unit.SlowUntil = Tick + 1 + SlowTicks;
            }
            if (secondMark)
            {
                damage += bleed;
                if (unit.Position.LengthSquared > ringSquared)
                    damage += _crowBanner[unit.Owner] ? (RingDamagePerSecond + 1) / 2 : RingDamagePerSecond;
            }
            if (damage == 0) continue;

            // The crows count as a blow: nothing rests or mends while they are at it.
            if (!struck) unit.LastHit = Tick;
            unit.Health -= damage;
            if (unit.Health > 0) continue;

            unit.Health = 0;
            unit.Alive = false;
            _alive[unit.Owner]--;
            RecordDeath(i, struck ? _lastAttacker[i] : -1);
            OnDeath(i, struck ? _lastAttacker[i] : -1);
        }

        ResolveWiped();
        for (int p = 0; p < PlayerCount; p++)
            if (_alive[p] == 0 && _eliminatedAtTick[p] < 0) _eliminatedAtTick[p] = Tick;
    }

    private void BuildGrid()
    {
        Array.Clear(_cellStart);
        for (int i = 0; i < UnitCount; i++)
        {
            if (!_units[i].Alive) continue;
            _cellStart[CellIndex(_units[i].Position) + 1]++;
        }
        for (int c = 0; c < _cellFill.Length; c++)
        {
            _cellStart[c + 1] += _cellStart[c];
            _cellFill[c] = _cellStart[c];
        }
        for (int i = 0; i < UnitCount; i++)
        {
            if (!_units[i].Alive) continue;
            _cellItems[_cellFill[CellIndex(_units[i].Position)]++] = i;
        }
    }

    private static int CellOf(Fix coordinate)
    {
        int cell = (int)((coordinate.Raw + ((long)FieldHalf << Fix.FractionBits)) >> (Fix.FractionBits + CellShift));
        return cell < 0 ? 0 : cell >= CellsPerSide ? CellsPerSide - 1 : cell;
    }

    private static int CellIndex(FixVec2 position) => CellOf(position.Y) * CellsPerSide + CellOf(position.X);

    /// <summary>
    /// Nearest living enemy within <paramref name="maxRadius"/>, or -1. Searches grid cells in
    /// widening rings and stops once nothing closer can exist. Ties go to the lower id.
    /// </summary>
    internal int NearestEnemy(int self, Fix maxRadius, out Fix bestDistanceSquared)
    {
        int team = _team[_units[self].Owner];
        FixVec2 position = _units[self].Position;
        int cx = CellOf(position.X), cy = CellOf(position.Y);
        int maxRing = (maxRadius.ToInt() >> CellShift) + 1;
        int best = -1;
        bestDistanceSquared = Fix.Zero;

        for (int ring = 0; ring <= maxRing; ring++)
        {
            int y0 = cy - ring, y1 = cy + ring, x0 = cx - ring, x1 = cx + ring;
            for (int y = Math.Max(y0, 0); y <= Math.Min(y1, CellsPerSide - 1); y++)
            {
                bool edgeRow = y == y0 || y == y1;
                for (int x = Math.Max(x0, 0); x <= Math.Min(x1, CellsPerSide - 1); x++)
                {
                    if (!edgeRow && x != x0 && x != x1) continue;
                    int cell = y * CellsPerSide + x;
                    for (int k = _cellStart[cell]; k < _cellStart[cell + 1]; k++)
                    {
                        int j = _cellItems[k];
                        if (_team[_units[j].Owner] == team) continue;
                        Fix d = (_units[j].Position - position).LengthSquared;
                        if (best < 0 || d < bestDistanceSquared || (d == bestDistanceSquared && j < best))
                        {
                            best = j;
                            bestDistanceSquared = d;
                        }
                    }
                }
            }

            // Everything within ring * cellSize of this unit has now been seen.
            if (best >= 0)
            {
                Fix covered = Fix.FromInt(ring << CellShift);
                if (bestDistanceSquared <= covered * covered) break;
            }
        }

        if (best >= 0 && bestDistanceSquared > maxRadius * maxRadius) best = -1;
        return best;
    }

    /// <summary>The slow, obviously correct search, kept to check the grid against.</summary>
    internal int NearestEnemyBruteForce(int self, Fix maxRadius, out Fix bestDistanceSquared)
    {
        int best = -1;
        bestDistanceSquared = Fix.Zero;
        int owner = _units[self].Owner;
        FixVec2 position = _units[self].Position;

        for (int j = 0; j < UnitCount; j++)
        {
            ref readonly Unit other = ref _units[j];
            if (!other.Alive || _team[other.Owner] == _team[owner]) continue;
            Fix d = (other.Position - position).LengthSquared;
            if (best < 0 || d < bestDistanceSquared)
            {
                best = j;
                bestDistanceSquared = d;
            }
        }
        if (best >= 0 && bestDistanceSquared > maxRadius * maxRadius) best = -1;
        return best;
    }

    /// <summary>Rebuilds the lookup grid from current positions. Step does this itself; tests call it directly.</summary>
    internal void RebuildGridForTest() => BuildGrid();

    private static FixVec2 Clamp(FixVec2 position)
    {
        Fix x = position.X, y = position.Y;
        if (x > FieldLimit) x = FieldLimit; else if (x < -FieldLimit) x = -FieldLimit;
        if (y > FieldLimit) y = FieldLimit; else if (y < -FieldLimit) y = -FieldLimit;
        return new FixVec2(x, y);
    }

    private void EnsureCapacity(int needed)
    {
        if (needed <= _units.Length) return;
        int size = Math.Max(needed, _units.Length * 2);
        Array.Resize(ref _units, size);
        Array.Resize(ref _pendingDamage, size);
        Array.Resize(ref _lastAttacker, size);
        Array.Resize(ref _push, size);
        Array.Resize(ref _nextPosition, size);
        Array.Resize(ref _slowed, size);
        Array.Resize(ref _cellItems, size);
        Array.Resize(ref _rank, size);
    }

    private static void Mix(ref ulong hash, ulong value)
    {
        for (int shift = 0; shift < 64; shift += 8)
        {
            hash ^= (value >> shift) & 0xFF;
            hash = unchecked(hash * 1099511628211UL);
        }
    }
}
