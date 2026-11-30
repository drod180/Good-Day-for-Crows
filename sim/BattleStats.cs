namespace Crows.Sim;

/// <summary>What became of one squad. Read after or during a battle to score missions.</summary>
public readonly record struct SquadRecord(
    int Owner,
    int Banner,
    int TypeIndex,
    int Alive,
    int DestroyedAtTick,
    int DestroyedByOwner,
    int DestroyedByBanner,
    bool Extra = false);

// The counters every mission is scored from (design doc, "What the simulation must record").
//
// Supply is counted in "value": one soldier is worth supply * ValueScale / squadSize, where
// ValueScale is chosen so that this is always a whole number. A full squad is therefore worth
// exactly supply * ValueScale, and shares of an army's supply can be compared without rounding.
public sealed partial class Battle
{
    public const int CentreMarkTick = 30 * TicksPerSecond;
    public const int ZoneRadius = 10;
    public const int CentreRadius = 10;

    private const int OrderCount = 3;
    private const int DirectionCount = 4;
    private const int KillSlots = OrderCount * DirectionCount;

    private static readonly Fix ZoneRadiusSquared = Fix.FromInt(ZoneRadius * ZoneRadius);
    private static readonly Fix CentreRadiusSquared = Fix.FromInt(CentreRadius * CentreRadius);
    // Bases stand on a ring of radius 45, so nothing nearer the centre than this is in any zone.
    private static readonly Fix ZoneInnerSquared = Fix.FromInt((45 - ZoneRadius) * (45 - ZoneRadius));

    private long[] _valueByType = Array.Empty<long>();
    private int[] _roleByType = Array.Empty<int>();
    private bool[] _meleeByType = Array.Empty<bool>();
    private int _roleCount;

    // Game state: all of it goes into StateHash.
    private long[] _fieldedValue = Array.Empty<long>();
    private int[] _bannerKillCount = Array.Empty<int>();
    private long[] _bannerKillValue = Array.Empty<long>();
    private int[] _bannerKillCountBy = Array.Empty<int>();
    private long[] _bannerKillValueBy = Array.Empty<long>();
    private int[] _bannerDeathCount = Array.Empty<int>();
    private long[] _bannerDeathValue = Array.Empty<long>();
    private int[] _bannerHoldContactTicks = Array.Empty<int>();
    private int[] _bannerOrderChanges = Array.Empty<int>();
    private int[] _bannerFormationChanges = Array.Empty<int>();
    private int[] _bannerReachedZoneTick = Array.Empty<int>();
    private bool[] _bannerFellBackAfterZone = Array.Empty<bool>();
    private long[] _killValueByRole = Array.Empty<long>();
    private long[] _peakZoneValue = Array.Empty<long>();
    private int[] _centreCountAtMark = Array.Empty<int>();
    private int _firstKillUnit = -1;
    private int _firstKillTick = -1;
    private int[] _squadAlive = new int[32];
    private int[] _squadDestroyedTick = new int[32];
    private int[] _squadDestroyedBy = new int[32];

    // Scratch, rebuilt every tick.
    private bool[] _bannerContact = Array.Empty<bool>();
    private long[] _zoneNow = Array.Empty<long>();

    /// <summary>Value of one supply point. See the note at the top of this file.</summary>
    public long ValueScale { get; private set; }

    private void InitStats()
    {
        long scale = 1;
        foreach (var def in _defs)
        {
            scale = scale / Gcd(scale, def.SquadSize) * def.SquadSize;
            if (scale > 1_000_000_000)
                throw new InvalidDataException("Squad sizes are too varied to count supply in whole numbers.");
        }
        ValueScale = scale;

        _valueByType = _defs.Select(d => d.Supply * scale / d.SquadSize).ToArray();
        _roleByType = _defs.Select(d => Array.IndexOf(GameData.Roles, d.Role)).ToArray();
        _meleeByType = _defs.Select(d => d.Range == UnitRange.Melee).ToArray();
        _roleCount = GameData.Roles.Length;

        int banners = _banners.Length;
        _fieldedValue = new long[PlayerCount];
        _bannerKillCount = new int[banners];
        _bannerKillValue = new long[banners];
        _bannerKillCountBy = new int[banners * KillSlots];
        _bannerKillValueBy = new long[banners * KillSlots];
        _bannerDeathCount = new int[banners];
        _bannerDeathValue = new long[banners];
        _bannerHoldContactTicks = new int[banners];
        _bannerOrderChanges = new int[banners];
        _bannerFormationChanges = new int[banners];
        _bannerReachedZoneTick = new int[banners];
        Array.Fill(_bannerReachedZoneTick, -1);
        _bannerFellBackAfterZone = new bool[banners];
        _killValueByRole = new long[PlayerCount * _roleCount];
        _peakZoneValue = new long[PlayerCount];
        _centreCountAtMark = new int[PlayerCount];
        _bannerContact = new bool[banners];
        _zoneNow = new long[PlayerCount * PlayerCount];
    }

    // ---- Reading the counters -------------------------------------------------------------

    /// <summary>Supply value this player brought to the field.</summary>
    public long FieldedValue(int owner) => _fieldedValue[owner];

    /// <summary>Supply value of this player's soldiers still alive.</summary>
    public long AliveValue(int owner)
    {
        long total = 0;
        for (int s = 0; s < _nextSquad; s++)
            if (_squadOwner[s] == owner && !_squadExtra[s]) total += _squadAlive[s] * _valueByType[_squadType[s]];
        return total;
    }

    /// <summary><paramref name="value"/> as a whole percentage of this player's fielded supply, rounded down.</summary>
    public int PercentOfSupply(int owner, long value) =>
        _fieldedValue[owner] == 0 ? 0 : (int)(value * 100 / _fieldedValue[owner]);

    public int KillCount(int owner, int banner) => _bannerKillCount[owner * BannersPerPlayer + banner];
    public long KillValue(int owner, int banner) => _bannerKillValue[owner * BannersPerPlayer + banner];

    /// <summary>Supply value of everything this player's army killed.</summary>
    public long KillValue(int owner)
    {
        long total = 0;
        for (int b = 0; b < BannersPerPlayer; b++) total += KillValue(owner, b);
        return total;
    }

    /// <summary>Kills a banner made while it was under this order and direction.</summary>
    public int KillCountUnder(int owner, int banner, Order order, Direction direction) =>
        _bannerKillCountBy[KillSlot(owner * BannersPerPlayer + banner, order, direction)];

    /// <summary>Supply value a banner killed while it was under this order and direction.</summary>
    public long KillValueUnder(int owner, int banner, Order order, Direction direction) =>
        _bannerKillValueBy[KillSlot(owner * BannersPerPlayer + banner, order, direction)];

    /// <summary>Supply value killed by this player's units of one role (an index into GameData.Roles).</summary>
    public long KillValueByRole(int owner, int role) => _killValueByRole[owner * _roleCount + role];

    /// <summary>Soldiers a banner has lost, to enemies or to the crows.</summary>
    public int DeathCount(int owner, int banner) => _bannerDeathCount[owner * BannersPerPlayer + banner];
    public long DeathValue(int owner, int banner) => _bannerDeathValue[owner * BannersPerPlayer + banner];

    /// <summary>Ticks a banner spent under Hold with an enemy inside its reach.</summary>
    public int HoldContactTicks(int owner, int banner) => _bannerHoldContactTicks[owner * BannersPerPlayer + banner];

    /// <summary>Times a banner's order or direction changed after the opening orders.</summary>
    public int OrderChanges(int owner, int banner) => _bannerOrderChanges[owner * BannersPerPlayer + banner];

    /// <summary>Times a banner's formation changed after the opening formation.</summary>
    public int FormationChanges(int owner, int banner) => _bannerFormationChanges[owner * BannersPerPlayer + banner];

    /// <summary>The most supply value this player ever had inside one enemy deployment zone at once.</summary>
    public long PeakValueInEnemyZone(int owner) => _peakZoneValue[owner];

    /// <summary>The tick a banner first had a soldier inside an enemy deployment zone, or -1.</summary>
    public int ReachedEnemyZoneTick(int owner, int banner) => _bannerReachedZoneTick[owner * BannersPerPlayer + banner];

    /// <summary>True once a banner that reached an enemy zone has since been ordered to fall back.</summary>
    public bool FellBackAfterZone(int owner, int banner) => _bannerFellBackAfterZone[owner * BannersPerPlayer + banner];

    /// <summary>Soldiers this player had in the centre of the field at the 30 s mark.</summary>
    public int CentreCountAtMark(int owner) => _centreCountAtMark[owner];

    /// <summary>The unit that made the first kill of the battle, or -1 if nobody has been killed by an enemy.</summary>
    public int FirstKillUnit => _firstKillUnit;
    public int FirstKillOwner => _firstKillUnit < 0 ? -1 : _units[_firstKillUnit].Owner;
    public int FirstKillTick => _firstKillTick;

    public int SquadCount => _nextSquad;

    public SquadRecord Squad(int squad)
    {
        int by = _squadDestroyedBy[squad];
        return new SquadRecord(
            _squadOwner[squad], _squadBanner[squad], _squadType[squad], _squadAlive[squad],
            _squadDestroyedTick[squad],
            by < 0 ? -1 : by / BannersPerPlayer,
            by < 0 ? -1 : by % BannersPerPlayer,
            _squadExtra[squad]);
    }

    /// <summary>Squads of a banner with at least one soldier alive.</summary>
    public int SquadsAlive(int owner, int banner)
    {
        int count = 0;
        for (int s = 0; s < _nextSquad; s++)
            if (_squadOwner[s] == owner && _squadBanner[s] == banner && _squadAlive[s] > 0 && !_squadExtra[s]) count++;
        return count;
    }

    // ---- Keeping the counters -------------------------------------------------------------

    private static int KillSlot(int bannerIndex, Order order, Direction direction) =>
        bannerIndex * KillSlots + (int)order * DirectionCount + (int)direction;

    /// <summary>Called for every soldier that dies. <paramref name="attacker"/> is the unit that struck it, or -1 for the crows.</summary>
    private void RecordDeath(int victim, int attacker)
    {
        ref readonly Unit dead = ref _units[victim];
        long value = _valueByType[dead.TypeIndex];
        int victimBanner = dead.Owner * BannersPerPlayer + dead.Banner;
        _bannerDeathCount[victimBanner]++;
        _bannerDeathValue[victimBanner] += value;

        int killerBanner = -1;
        if (attacker >= 0)
        {
            ref readonly Unit killer = ref _units[attacker];
            killerBanner = killer.Owner * BannersPerPlayer + killer.Banner;
            ref readonly BannerState state = ref _banners[killerBanner];
            int slot = KillSlot(killerBanner, state.Order, state.Direction);

            _kills[killer.Owner]++;
            _bannerKillCount[killerBanner]++;
            _bannerKillValue[killerBanner] += value;
            _bannerKillCountBy[slot]++;
            _bannerKillValueBy[slot] += value;
            _killValueByRole[killer.Owner * _roleCount + _roleByType[killer.TypeIndex]] += value;

            if (_firstKillUnit < 0)
            {
                _firstKillUnit = attacker;
                _firstKillTick = Tick;
            }
        }

        if (--_squadAlive[dead.Squad] == 0)
        {
            _squadDestroyedTick[dead.Squad] = Tick;
            _squadDestroyedBy[dead.Squad] = killerBanner;
            OnSquadDestroyed(dead.Squad, killerBanner, attacker);
        }
    }

    /// <summary>End-of-tick bookkeeping: time spent holding in contact, and who stands where.</summary>
    private void RecordTick()
    {
        for (int b = 0; b < _banners.Length; b++)
        {
            if (_bannerContact[b] && _banners[b].Order == Order.Hold) _bannerHoldContactTicks[b]++;
            _bannerContact[b] = false;
        }

        Array.Clear(_zoneNow);
        bool mark = Tick == CentreMarkTick;

        for (int i = 0; i < UnitCount; i++)
        {
            ref readonly Unit unit = ref _units[i];
            if (!unit.Alive) continue;

            Fix fromCentre = unit.Position.LengthSquared;
            if (fromCentre <= CentreRadiusSquared)
            {
                if (mark) _centreCountAtMark[unit.Owner]++;
                continue;
            }
            if (fromCentre < ZoneInnerSquared) continue;

            for (int p = 0; p < PlayerCount; p++)
            {
                if (_team[p] == _team[unit.Owner]) continue;
                if ((unit.Position - _homes[p]).LengthSquared > ZoneRadiusSquared) continue;
                _zoneNow[unit.Owner * PlayerCount + p] += _valueByType[unit.TypeIndex];
                int banner = unit.Owner * BannersPerPlayer + unit.Banner;
                if (_bannerReachedZoneTick[banner] < 0) _bannerReachedZoneTick[banner] = Tick;
                break; // zones do not overlap
            }
        }

        for (int owner = 0; owner < PlayerCount; owner++)
            for (int p = 0; p < PlayerCount; p++)
                if (_zoneNow[owner * PlayerCount + p] > _peakZoneValue[owner])
                    _peakZoneValue[owner] = _zoneNow[owner * PlayerCount + p];
    }

    private void HashStats(ref ulong hash)
    {
        for (int p = 0; p < PlayerCount; p++)
        {
            Mix(ref hash, (ulong)_fieldedValue[p]);
            Mix(ref hash, (ulong)_peakZoneValue[p]);
            Mix(ref hash, (ulong)_centreCountAtMark[p]);
        }
        for (int b = 0; b < _banners.Length; b++)
        {
            Mix(ref hash, (ulong)_bannerKillCount[b]);
            Mix(ref hash, (ulong)_bannerKillValue[b]);
            Mix(ref hash, (ulong)_bannerDeathCount[b]);
            Mix(ref hash, (ulong)_bannerDeathValue[b]);
            Mix(ref hash, (ulong)_bannerHoldContactTicks[b]);
            Mix(ref hash, (ulong)_bannerOrderChanges[b]);
            Mix(ref hash, (ulong)_bannerFormationChanges[b]);
            Mix(ref hash, (ulong)_bannerReachedZoneTick[b]);
            Mix(ref hash, _bannerFellBackAfterZone[b] ? 1UL : 0UL);
        }
        for (int k = 0; k < _bannerKillCountBy.Length; k++)
        {
            Mix(ref hash, (ulong)_bannerKillCountBy[k]);
            Mix(ref hash, (ulong)_bannerKillValueBy[k]);
        }
        for (int k = 0; k < _killValueByRole.Length; k++) Mix(ref hash, (ulong)_killValueByRole[k]);
        Mix(ref hash, (ulong)_firstKillUnit);
        Mix(ref hash, (ulong)_firstKillTick);
        for (int s = 0; s < _nextSquad; s++)
        {
            Mix(ref hash, (ulong)_squadAlive[s]);
            Mix(ref hash, (ulong)_squadDestroyedTick[s]);
            Mix(ref hash, (ulong)_squadDestroyedBy[s]);
        }
    }

    private static long Gcd(long a, long b)
    {
        while (b != 0) (a, b) = (b, a % b);
        return a;
    }
}
