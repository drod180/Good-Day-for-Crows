namespace Crows.Sim;

public enum Ability : byte
{
    None, ShieldsUp, SteadyAim, Charge, MinimumRange, Aegis, Deathless, Unhurried, Ethereal,
    Gorge, DarkCraft, Frenzy, Skirmish, PackHunters, Regenerate, WarDrums,
}

public enum HeroKind : byte { None, Marshal, LanceCaptain, GraveWarden, PaleLady, Warboss, Beastmaster }

/// <summary>What one seat brings to a battle beyond its squads: its side, faction rules, doctrines, relics and hero.</summary>
public sealed class SeatSetup
{
    /// <summary>Seats with the same team do not fight each other. -1 means the seat is on its own.</summary>
    public int Team = -1;
    /// <summary>Strength of each faction rule, in <see cref="GameData.Factions"/> order: 0 off, 1 split, 2 sworn.</summary>
    public int[] Faction = new int[3];
    public string[] Doctrines = Array.Empty<string>();
    public string[] Relics = Array.Empty<string>();
    public string? Hero;
    /// <summary>Unit types the dead rise as for this seat, or -1 if the seat raises nobody.</summary>
    public int ThrallType = -1;
    public int GraveGuardType = -1;
}

public enum BattleEventKind : byte { Shot, Blast, Raise, Charge, Heal }

/// <summary>Something worth drawing that happened this tick. Not game state: hosts read it and it is thrown away.</summary>
public readonly record struct BattleEvent(BattleEventKind Kind, int Owner, FixVec2 From, FixVec2 To);

public struct Corpse
{
    public FixVec2 Position;
    public int Raised;
    public bool Gone;
}

// Everything beyond plain marching and striking: unit abilities, upgrades, area damage,
// charges, corpses, the three faction rules, doctrines, relics and heroes.
//
// Faction rules (design doc, "Roster and factions"):
//   Discipline  a banner gains a level each command beat it keeps its formation: +3% damage and
//               armour per level, to 5 levels sworn or 2 split. Lost on a formation change or
//               once half the banner's squads are gone.
//   Harvest     each command beat, up to 6 corpses (3 split) near your soldiers rise as bone thralls.
//   Bloodlust   each squad a banner destroys gives it a stack: +10% damage and +3% speed, to 10 stacks
//               sworn or 4 split. A banner under Hold loses 2 stacks a beat.
public sealed partial class Battle
{
    public const int ChargeRunTicks = 3 * TicksPerSecond;
    public const int SlowTicks = 2 * TicksPerSecond;
    public const int ForcedMarchTicks = 15 * TicksPerSecond;
    public const int ArmouredPercent = 25;
    /// <summary>Damage and armour a banner gains per level of Discipline.</summary>
    public const int DisciplinePercent = 3;
    /// <summary>Damage a banner gains per stack of Bloodlust.</summary>
    public const int BloodlustPercent = 10;
    public const int MaxArmourPercent = 75;

    private static readonly Fix SlowFactor = Fix.FromRatio(6, 10);
    private static readonly Fix ColdFactor = Fix.FromRatio(3, 4);
    private static readonly Fix SkirmishKeep = Fix.FromInt(4);
    /// <summary>Skirmishers give ground slower than they run, so a determined charge catches them.</summary>
    private static readonly Fix SkirmishPace = Fix.FromRatio(1, 2);
    private static readonly Fix HarvestReach = Fix.FromInt(6);
    private static readonly Fix GorgeReach = Fix.FromInt(5);
    private static readonly Fix CleaveReach = Fix.FromRatio(3, 2);
    private static readonly Fix RearSearch = Fix.FromInt(20);
    private static readonly Fix KegRadius = Fix.FromInt(5);
    private const int KegDamage = 40;

    // Per unit type.
    private Ability[] _abilityByType = Array.Empty<Ability>();
    private int[] _armourByType = Array.Empty<int>();
    private int[] _missileTakenByType = Array.Empty<int>();
    private int[] _intervalByType = Array.Empty<int>();
    private int[] _fightBonusByType = Array.Empty<int>();
    private int[] _corpsesByType = Array.Empty<int>();
    private bool[] _ignoreArmourByType = Array.Empty<bool>();
    private bool[] _slowOnHitByType = Array.Empty<bool>();
    private bool[] _cleaveByType = Array.Empty<bool>();
    private bool[] _heavyByType = Array.Empty<bool>();
    private bool[] _shockByType = Array.Empty<bool>();
    private bool[] _softTargetByType = Array.Empty<bool>();
    private bool[] _noCorpseByType = Array.Empty<bool>();
    private Fix[] _areaByType = Array.Empty<Fix>();
    private Fix[] _minRangeByType = Array.Empty<Fix>();
    private int[] _dealtByType = Array.Empty<int>();
    private int[] _chargeRunByType = Array.Empty<int>();
    private int[] _healOnKillByType = Array.Empty<int>();
    private bool[] _antiBigByType = Array.Empty<bool>();
    private bool[] _alwaysFrenzyByType = Array.Empty<bool>();
    private bool[] _unbreakingByType = Array.Empty<bool>();
    private bool[] _greaterAegisByType = Array.Empty<bool>();
    private bool[] _blackCandleByType = Array.Empty<bool>();
    private bool[] _rangedRoleByType = Array.Empty<bool>();
    private bool _anyEthereal, _anyDrums, _anyUpkeep, _anyAegis, _anyDarkCraft;

    // Per seat, fixed for the battle.
    private int[] _team = Array.Empty<int>();
    private int[] _disciplineCap = Array.Empty<int>();
    private int[] _harvest = Array.Empty<int>();
    private int[] _lustCap = Array.Empty<int>();
    private bool[] _shieldBrothers = Array.Empty<bool>();
    private bool[] _freshReserves = Array.Empty<bool>();
    private bool[] _chivalry = Array.Empty<bool>();
    private bool[] _massGraves = Array.Empty<bool>();
    private bool[] _coldAgainst = Array.Empty<bool>();
    private bool[] _deadDontRest = Array.Empty<bool>();
    private bool[] _bloodTide = Array.Empty<bool>();
    private bool[] _mightMakesRight = Array.Empty<bool>();
    private bool[] _forcedMarch = Array.Empty<bool>();
    private bool[] _crowBanner = Array.Empty<bool>();
    private bool[] _horn = Array.Empty<bool>();
    private bool[] _powderKeg = Array.Empty<bool>();
    private bool[] _fieldSurgeon = Array.Empty<bool>();
    private bool[] _holdFast = Array.Empty<bool>();
    private bool[] _kingsArchers = Array.Empty<bool>();
    private HeroKind[] _heroKind = Array.Empty<HeroKind>();
    private int[] _thrallType = Array.Empty<int>();
    private int[] _graveGuardType = Array.Empty<int>();
    private bool _anyShieldBrothers, _anyCold;

    // Game state: all of it goes into StateHash.
    private int[] _heroUnit = Array.Empty<int>();
    private bool[] _hornUsed = Array.Empty<bool>();
    private bool[] _kegUsed = Array.Empty<bool>();
    private int[] _surgeonSquad = Array.Empty<int>();
    private int[] _surgeonTick = Array.Empty<int>();
    private int[] _discipline = Array.Empty<int>();
    private int[] _stacks = Array.Empty<int>();
    private int[] _bannerSquadsStart = Array.Empty<int>();
    private bool[] _bannerFought = Array.Empty<bool>();
    private int[] _drumsUntil = Array.Empty<int>();
    private int[] _hornUntil = Array.Empty<int>();
    private int[] _risenSquad = Array.Empty<int>();
    private int[] _squadSize = new int[32];
    private bool[] _squadExtra = new bool[32];
    private bool[] _squadDeathlessUsed = new bool[32];
    private int[] _aegisUntil = new int[32];
    private int[] _fightA = new int[32];
    private int[] _fightATick = new int[32];
    private int[] _fightB = new int[32];
    private int[] _fightBTick = new int[32];
    private FixVec2[] _squadLastDeath = new FixVec2[32];
    private Corpse[] _corpses = new Corpse[256];
    private int _corpseCount;
    private readonly int[] _corpseDensity = new int[CellsPerSide * CellsPerSide];
    private int _kegOwner = -1, _kegUnit = -1;
    private FixVec2 _kegAt;

    // Scratch, rebuilt as needed.
    private int[] _found = new int[256];
    private Fix[] _bannerSpeed = Array.Empty<Fix>();
    private int[] _bannerDealt = Array.Empty<int>();
    private int[] _bannerHealthiest = Array.Empty<int>();
    private bool[] _formationChangedNow = Array.Empty<bool>();
    private readonly List<int> _wiped = new();

    /// <summary>What happened this tick that a host may want to draw. Cleared at the start of each step.</summary>
    public List<BattleEvent> Events { get; } = new();

    public int Team(int owner) => _team[owner];
    public int Discipline(int owner, int banner) => _discipline[owner * BannersPerPlayer + banner];
    public int Bloodlust(int owner, int banner) => EffectiveStacks(owner * BannersPerPlayer + banner);
    public int HeroUnit(int owner) => _heroUnit[owner];
    public HeroKind Hero(int owner) => _heroKind[owner];
    public ReadOnlySpan<Corpse> Corpses => _corpses.AsSpan(0, _corpseCount);
    public int SquadSize(int squad) => _squadSize[squad];
    public Ability AbilityOf(int typeIndex) => _abilityByType[typeIndex];

    private void InitAbilities(IReadOnlyList<SeatSetup>? setups)
    {
        int types = _defs.Length;
        _abilityByType = new Ability[types];
        _armourByType = new int[types];
        _missileTakenByType = new int[types];
        _intervalByType = new int[types];
        _fightBonusByType = new int[types];
        _corpsesByType = new int[types];
        _ignoreArmourByType = new bool[types];
        _slowOnHitByType = new bool[types];
        _cleaveByType = new bool[types];
        _heavyByType = new bool[types];
        _shockByType = new bool[types];
        _softTargetByType = new bool[types];
        _noCorpseByType = new bool[types];
        _areaByType = new Fix[types];
        _minRangeByType = new Fix[types];
        _dealtByType = new int[types];
        _chargeRunByType = new int[types];
        _healOnKillByType = new int[types];
        _antiBigByType = new bool[types];
        _alwaysFrenzyByType = new bool[types];
        _unbreakingByType = new bool[types];
        _greaterAegisByType = new bool[types];
        _blackCandleByType = new bool[types];
        _rangedRoleByType = new bool[types];

        for (int t = 0; t < types; t++)
        {
            UnitDef def = _defs[t];
            bool Has(string upgrade) => Array.IndexOf(def.Upgrades, upgrade) >= 0;
            Ability ability = AbilityFromId(def.Ability?.Id);
            bool melee = def.Range == UnitRange.Melee;

            _abilityByType[t] = ability;
            _armourByType[t] = Has("plate_harness") || Has("bone_plating") ? 50 : Array.IndexOf(def.Tags, "armoured") >= 0 ? ArmouredPercent : 0;
            _missileTakenByType[t] = Has("pavises") || Has("thick_hide") ? 50 : 100;
            _intervalByType[t] = ability == Ability.MinimumRange ? 4 * AttackIntervalTicks
                : def.Area || !melee ? AttackIntervalTicks * 3 / 2 : AttackIntervalTicks;
            if (Has("counterweight")) _intervalByType[t] = _intervalByType[t] * 2 / 3;
            if (Has("massed_volleys")) _intervalByType[t] = AttackIntervalTicks * 3;
            if (Has("arrow_storm")) _intervalByType[t] = _intervalByType[t] * 3 / 4;
            _fightBonusByType[t] = Has("backstabbers") ? 200 : ability == Ability.PackHunters ? 150 : 100;
            _corpsesByType[t] = Has("grave_blades") ? 2 : 1;
            _ignoreArmourByType[t] = Has("bodkin_arrows") || Has("poisoned_stones");
            _slowOnHitByType[t] = Has("grasping_dead") || Has("goblin_nets") || Has("barbed_arrows") || Has("hamstring");
            _cleaveByType[t] = Has("cleavers");
            _heavyByType[t] = def.Role == "heavy";
            _shockByType[t] = def.Role == "shock";
            _softTargetByType[t] = def.Role is "ranged" or "caster";
            _noCorpseByType[t] = Array.IndexOf(def.Tags, "siege") >= 0;
            _areaByType[t] = def.Area ? Fix.FromRatio(melee ? 5 : 6, 2) : Fix.Zero;
            _minRangeByType[t] = ability == Ability.MinimumRange ? Fix.FromInt(8) : Fix.Zero;
            if (Has("massed_volleys")) _areaByType[t] = Fix.FromRatio(3, 2);
            if (Has("scatter_shot")) _areaByType[t] = _areaByType[t] * Fix.FromRatio(3, 2);
            _dealtByType[t] = Has("whetstone") || Has("fletchers_kit") ? 115 : 100;
            _chargeRunByType[t] = Has("couched_lances") ? TicksPerSecond : ChargeRunTicks;
            _healOnKillByType[t] = Has("soul_drinkers") ? 10 : 0;
            _antiBigByType[t] = Has("halberds");
            _alwaysFrenzyByType[t] = Has("berserkers");
            _unbreakingByType[t] = Has("unbreaking");
            _greaterAegisByType[t] = Has("greater_aegis");
            _blackCandleByType[t] = Has("black_candle");
            _rangedRoleByType[t] = def.Role == "ranged";
            if (Has("plate_harness")) _speedByType[t] = _speedByType[t] * Fix.FromRatio(9, 10);

            _anyEthereal |= ability == Ability.Ethereal;
            _anyDrums |= ability == Ability.WarDrums;
            _anyAegis |= ability == Ability.Aegis;
            _anyDarkCraft |= ability == Ability.DarkCraft;
            _anyUpkeep |= ability is Ability.Regenerate or Ability.Gorge;
        }

        int seats = PlayerCount, banners = _banners.Length;
        _team = new int[seats];
        _disciplineCap = new int[seats];
        _harvest = new int[seats];
        _lustCap = new int[seats];
        _shieldBrothers = new bool[seats];
        _freshReserves = new bool[seats];
        _chivalry = new bool[seats];
        _massGraves = new bool[seats];
        _coldAgainst = new bool[seats];
        _deadDontRest = new bool[seats];
        _bloodTide = new bool[seats];
        _mightMakesRight = new bool[seats];
        _forcedMarch = new bool[seats];
        _crowBanner = new bool[seats];
        _horn = new bool[seats];
        _powderKeg = new bool[seats];
        _fieldSurgeon = new bool[seats];
        _holdFast = new bool[seats];
        _kingsArchers = new bool[seats];
        var redMist = new bool[seats];
        _heroKind = new HeroKind[seats];
        _thrallType = new int[seats];
        _graveGuardType = new int[seats];
        _heroUnit = new int[seats];
        _hornUsed = new bool[seats];
        _kegUsed = new bool[seats];
        _surgeonSquad = new int[seats];
        _surgeonTick = new int[seats];
        Array.Fill(_heroUnit, -1);
        Array.Fill(_surgeonSquad, -1);
        Array.Fill(_thrallType, -1);
        Array.Fill(_graveGuardType, -1);

        var cold = new bool[seats];
        for (int p = 0; p < seats; p++)
        {
            SeatSetup? setup = setups is not null && p < setups.Count ? setups[p] : null;
            _team[p] = setup is null || setup.Team < 0 ? MaxPlayers + p : setup.Team;
            if (setup is null) continue;

            bool Doctrine(string id) => Array.IndexOf(setup.Doctrines, id) >= 0;
            bool Relic(string id) => Array.IndexOf(setup.Relics, id) >= 0;
            _disciplineCap[p] = setup.Faction[0] switch { 2 => 5, 1 => 2, _ => 0 };
            _harvest[p] = setup.Faction[1] switch { 2 => 6, 1 => 3, _ => 0 };
            _lustCap[p] = setup.Faction[2] switch { 2 => 10, 1 => 4, _ => 0 };
            _shieldBrothers[p] = Doctrine("shield_brothers");
            _freshReserves[p] = Doctrine("fresh_reserves");
            _chivalry[p] = Doctrine("chivalry");
            _massGraves[p] = Doctrine("mass_graves");
            cold[p] = Doctrine("cold_ground");
            _deadDontRest[p] = Doctrine("the_dead_dont_rest");
            _bloodTide[p] = Doctrine("blood_tide");
            _mightMakesRight[p] = Doctrine("might_makes_right");
            _forcedMarch[p] = Doctrine("forced_march");
            _crowBanner[p] = Relic("crow_banner");
            _horn[p] = Relic("horn_of_the_last_stand");
            _powderKeg[p] = Relic("powder_keg");
            _fieldSurgeon[p] = Relic("field_surgeon");
            _holdFast[p] = Doctrine("hold_fast");
            _kingsArchers[p] = Doctrine("kings_archers");
            if (Doctrine("bone_tithe")) _harvest[p] += 3;
            if (Doctrine("red_mist"))
            {
                redMist[p] = true;
                _lustCap[p] = Math.Max(_lustCap[p], 4); // the mist needs no oath
            }
            _heroKind[p] = HeroFromId(setup.Hero);
            _thrallType[p] = setup.ThrallType;
            _graveGuardType[p] = setup.GraveGuardType;
            _anyShieldBrothers |= _shieldBrothers[p];
        }
        for (int p = 0; p < seats; p++)
            for (int other = 0; other < seats; other++)
                if (cold[other] && _team[other] != _team[p]) _coldAgainst[p] = _anyCold = true;

        _discipline = new int[banners];
        _stacks = new int[banners];
        for (int b = 0; b < banners; b++)
            if (redMist[b / BannersPerPlayer]) _stacks[b] = 3;
        _bannerSquadsStart = new int[banners];
        _bannerFought = new bool[banners];
        _drumsUntil = new int[banners];
        _hornUntil = new int[banners];
        _risenSquad = new int[banners * 2];
        Array.Fill(_risenSquad, -1);
        _bannerSpeed = new Fix[banners];
        _bannerDealt = new int[banners];
        _bannerHealthiest = new int[banners];
        _formationChangedNow = new bool[banners];
        Array.Fill(_bannerSpeed, Fix.One);
        Array.Fill(_bannerDealt, 1000);
    }

    public static Ability AbilityFromId(string? id) => id switch
    {
        "shields_up" => Ability.ShieldsUp,
        "steady_aim" => Ability.SteadyAim,
        "charge" => Ability.Charge,
        "minimum_range" => Ability.MinimumRange,
        "aegis" => Ability.Aegis,
        "deathless" => Ability.Deathless,
        "unhurried" => Ability.Unhurried,
        "ethereal" => Ability.Ethereal,
        "gorge" => Ability.Gorge,
        "dark_craft" => Ability.DarkCraft,
        "frenzy" => Ability.Frenzy,
        "skirmish" => Ability.Skirmish,
        "pack_hunters" => Ability.PackHunters,
        "regenerate" => Ability.Regenerate,
        "war_drums" => Ability.WarDrums,
        _ => Ability.None,
    };

    public static HeroKind HeroFromId(string? id) => id switch
    {
        "the_marshal" => HeroKind.Marshal,
        "the_lance_captain" => HeroKind.LanceCaptain,
        "the_grave_warden" => HeroKind.GraveWarden,
        "the_pale_lady" => HeroKind.PaleLady,
        "the_warboss" => HeroKind.Warboss,
        "the_beastmaster" => HeroKind.Beastmaster,
        _ => HeroKind.None,
    };

    /// <summary>Adds the seat's hero as a squad of one. It fights like any soldier; its aura lasts while it lives.</summary>
    public int AddHero(int owner, int banner, int typeIndex, FixVec2 center)
    {
        int squad = AddSquad(owner, banner, typeIndex, center);
        _squadExtra[squad] = true;
        _heroUnit[owner] = UnitCount - 1;
        return squad;
    }

    private bool HeroIn(int bannerIndex, HeroKind kind)
    {
        int owner = bannerIndex / BannersPerPlayer;
        if (_heroKind[owner] != kind) return false;
        int hero = _heroUnit[owner];
        return hero >= 0 && _units[hero].Alive && _units[hero].Banner == bannerIndex % BannersPerPlayer;
    }

    private int EffectiveStacks(int bannerIndex)
    {
        int owner = bannerIndex / BannersPerPlayer;
        int cap = _lustCap[owner];
        if (cap == 0) return 0;
        int stacks = _stacks[bannerIndex];
        if (_bloodTide[owner])
        {
            int others = 0;
            for (int b = owner * BannersPerPlayer; b < (owner + 1) * BannersPerPlayer; b++)
                if (b != bannerIndex) others += _stacks[b];
            stacks += others / 2;
        }
        return Math.Min(stacks, cap);
    }

    /// <summary>Works out what each banner's rules do to its speed and its blows this tick.</summary>
    private void ComputeBannerMods()
    {
        for (int b = 0; b < _banners.Length; b++)
        {
            int owner = b / BannersPerPlayer;
            long speed = _banners[b].Formation == Formation.ShieldWall ? 750 : 1000;
            long dealt = 1000;
            int stacks = EffectiveStacks(b);
            if (stacks > 0)
            {
                speed = speed * (100 + 3 * stacks) / 100;
                dealt = dealt * (100 + BloodlustPercent * stacks) / 100;
            }
            dealt = dealt * (100 + DisciplinePercent * _discipline[b]) / 100;
            if (_hornUntil[b] > Tick) dealt *= 2;
            if (_drumsUntil[b] > Tick) speed = speed * 130 / 100;
            if (_forcedMarch[owner] && Tick < ForcedMarchTicks) speed = speed * 125 / 100;
            _bannerSpeed[b] = Fix.FromRatio((int)speed, 1000);
            _bannerDealt[b] = (int)dealt;
        }

        if (!_anyShieldBrothers) return;
        Array.Fill(_bannerHealthiest, -1);
        for (int i = 0; i < UnitCount; i++)
        {
            ref readonly Unit unit = ref _units[i];
            if (!unit.Alive || !_shieldBrothers[unit.Owner]) continue;
            int b = unit.Owner * BannersPerPlayer + unit.Banner;
            int best = _bannerHealthiest[b];
            if (best < 0 || unit.Health > _units[best].Health) _bannerHealthiest[b] = i;
        }
    }

    // ---- Striking ---------------------------------------------------------------------------

    private void Strike(int self, int target, int bannerIndex)
    {
        ref Unit unit = ref _units[self];
        if (unit.Cooldown != 0) return;
        int type = unit.TypeIndex;
        if (_defs[type].Damage == 0) return;

        ref readonly BannerState banner = ref _banners[bannerIndex];
        Ability ability = _abilityByType[type];
        bool melee = _meleeByType[type];
        int victimSquad = _units[target].Squad;
        FixVec2 at = _units[target].Position;

        // Everything the striker brings, in thousandths.
        long power = 1000;
        if (banner.Order == Order.FallBack && ability != Ability.Unhurried) power /= 2;
        power = power * DamageDealtPercent(banner.Formation, melee) / 100;
        power = power * _bannerDealt[bannerIndex] / 1000;
        if ((_shockByType[type] && _chivalry[unit.Owner]) || (_rangedRoleByType[type] && _kingsArchers[unit.Owner]))
            power = power * (100 + DisciplinePercent * _discipline[bannerIndex]) / 100;
        power = power * _dealtByType[type] / 100;
        if (ability == Ability.SteadyAim && banner.Order == Order.Hold) power = power * 130 / 100;
        if (_fightBonusByType[type] > 100 && InAnotherFight(victimSquad, unit.Squad))
            power = power * _fightBonusByType[type] / 100;

        long first = power;
        if (_antiBigByType[type] && (_heavyByType[_units[target].TypeIndex] || _shockByType[_units[target].TypeIndex])) first = power * 2;
        if (ability == Ability.Charge && unit.Run >= _chargeRunByType[type])
        {
            // A wall of shields takes the shock out of a charge; a thin line breaks to it.
            Formation theirs = _banners[_units[target].Owner * BannersPerPlayer + _units[target].Banner].Formation;
            first = power * (theirs == Formation.ShieldWall ? 150 : theirs == Formation.Line ? 400 : 300) / 100;
            Events.Add(new BattleEvent(BattleEventKind.Charge, unit.Owner, unit.Position, at));
        }

        Fix area = _areaByType[type];
        if (area > Fix.Zero)
        {
            int count = CollectEnemies(at, area, _team[unit.Owner]);
            for (int k = 0; k < count; k++)
                Hit(_found[k], DamageTo(power, type, _found[k], melee, area: true), self);
            Events.Add(new BattleEvent(BattleEventKind.Blast, unit.Owner, unit.Position, at));
        }
        else
        {
            Hit(target, DamageTo(first, type, target, melee, area: false), self);
            if (_cleaveByType[type])
            {
                int count = CollectEnemies(at, CleaveReach, _team[unit.Owner]);
                int other = -1;
                Fix best = Fix.Zero;
                for (int k = 0; k < count; k++)
                {
                    int j = _found[k];
                    if (j == target) continue;
                    Fix d = (_units[j].Position - at).LengthSquared;
                    if (other < 0 || d < best || (d == best && j < other)) { other = j; best = d; }
                }
                if (other >= 0) Hit(other, DamageTo(power, type, other, melee, area: false), self);
            }
            if (!melee) Events.Add(new BattleEvent(BattleEventKind.Shot, unit.Owner, unit.Position, at));
        }

        int interval = _intervalByType[type];
        if (ability == Ability.Frenzy && (_alwaysFrenzyByType[type] || _squadAlive[unit.Squad] * 2 < _squadSize[unit.Squad])) interval = interval * 7 / 10;
        if (_drumsUntil[bannerIndex] > Tick) interval = interval * 7 / 10;
        unit.Cooldown = interval;
        unit.Run = 0;
    }

    /// <summary>What a blow of this power does to one soldier, after formation, order, armour and shields.</summary>
    private int DamageTo(long power, int attackerType, int victim, bool melee, bool area)
    {
        ref readonly Unit unit = ref _units[victim];
        int type = unit.TypeIndex;
        int bannerIndex = unit.Owner * BannersPerPlayer + unit.Banner;
        ref readonly BannerState banner = ref _banners[bannerIndex];

        if (!melee && !area && _aegisUntil[unit.Squad] > Tick) return 0;

        power = power * DamageTakenPercent(banner.Formation, melee) / 100;
        if (!melee && banner.Formation == Formation.ShieldWall && _abilityByType[type] == Ability.ShieldsUp) power /= 2;
        if (area && banner.Formation == Formation.Loose) power /= 2;
        if (banner.Order == Order.Hold)
        {
            if (melee) power = power * (_holdFast[unit.Owner] ? 65 : 85) / 100;
            else if (_holdFast[unit.Owner]) power = power * 85 / 100;
        }
        if (!melee) power = power * _missileTakenByType[type] / 100;
        if (!_ignoreArmourByType[attackerType])
        {
            int level = _discipline[bannerIndex];
            if ((_shockByType[type] && _chivalry[unit.Owner]) || (_rangedRoleByType[type] && _kingsArchers[unit.Owner])) level *= 2;
            int armour = Math.Min(_armourByType[type] + DisciplinePercent * level, MaxArmourPercent);
            power = power * (100 - armour) / 100;
        }

        // Round to nearest; a weapon that can hurt always does at least 1.
        int damage = (int)((_defs[attackerType].Damage * power + 500) / 1000);
        return damage == 0 ? 1 : damage;
    }

    private void Hit(int victim, int damage, int attacker)
    {
        if (damage <= 0) return;
        ref Unit unit = ref _units[victim];
        int bannerIndex = unit.Owner * BannersPerPlayer + unit.Banner;
        ref readonly Unit striker = ref _units[attacker];

        if (_shieldBrothers[unit.Owner] && _banners[bannerIndex].Formation == Formation.ShieldWall)
        {
            // Shield brothers: half of every blow lands on the banner's freshest soldier instead.
            int other = _bannerHealthiest[bannerIndex];
            if (other >= 0 && other != victim && _units[other].Alive)
            {
                int shared = damage / 2;
                _pendingDamage[other] += shared;
                _lastAttacker[other] = attacker;
                damage -= shared;
            }
        }

        _pendingDamage[victim] += damage;
        _lastAttacker[victim] = attacker;
        unit.LastHit = Tick;
        if (_slowOnHitByType[striker.TypeIndex]) _slowed[victim] = true;

        NoteFight(unit.Squad, striker.Squad);
        NoteFight(striker.Squad, unit.Squad);
        _bannerFought[bannerIndex] = true;
        _bannerFought[striker.Owner * BannersPerPlayer + striker.Banner] = true;
    }

    private void NoteFight(int squad, int with)
    {
        if (_fightA[squad] == with) { _fightATick[squad] = Tick; return; }
        if (_fightB[squad] == with) { _fightBTick[squad] = Tick; return; }
        // Replace the older of the two remembered opponents.
        if (_fightATick[squad] <= _fightBTick[squad]) { _fightA[squad] = with; _fightATick[squad] = Tick; }
        else { _fightB[squad] = with; _fightBTick[squad] = Tick; }
    }

    /// <summary>True if the squad has traded blows with some squad other than <paramref name="asker"/> in the last second.</summary>
    private bool InAnotherFight(int squad, int asker)
    {
        int since = Tick - TicksPerSecond;
        return (_fightA[squad] != asker && _fightA[squad] >= 0 && _fightATick[squad] >= since)
            || (_fightB[squad] != asker && _fightB[squad] >= 0 && _fightBTick[squad] >= since);
    }

    // ---- Searching the grid -----------------------------------------------------------------

    /// <summary>Fills <see cref="_found"/> with living soldiers not on <paramref name="team"/> within the radius, in grid order.</summary>
    private int CollectEnemies(FixVec2 centre, Fix radius, int team)
    {
        int reach = (radius.ToInt() >> CellShift) + 1;
        int cx = CellOf(centre.X), cy = CellOf(centre.Y);
        Fix radiusSquared = radius * radius;
        int count = 0;
        for (int y = Math.Max(cy - reach, 0); y <= Math.Min(cy + reach, CellsPerSide - 1); y++)
            for (int x = Math.Max(cx - reach, 0); x <= Math.Min(cx + reach, CellsPerSide - 1); x++)
            {
                int cell = y * CellsPerSide + x;
                for (int k = _cellStart[cell]; k < _cellStart[cell + 1]; k++)
                {
                    int j = _cellItems[k];
                    if (_team[_units[j].Owner] == team || !_units[j].Alive) continue;
                    if ((_units[j].Position - centre).LengthSquared > radiusSquared) continue;
                    if (count == _found.Length) Array.Resize(ref _found, count * 2);
                    _found[count++] = j;
                }
            }
        return count;
    }

    /// <summary>The nearest living soldier of one owner within the radius, or -1. Ties go to the lower id.</summary>
    private int NearestOwned(FixVec2 centre, Fix radius, int owner)
    {
        int reach = (radius.ToInt() >> CellShift) + 1;
        int cx = CellOf(centre.X), cy = CellOf(centre.Y);
        Fix bestDistance = radius * radius;
        int best = -1;
        for (int y = Math.Max(cy - reach, 0); y <= Math.Min(cy + reach, CellsPerSide - 1); y++)
            for (int x = Math.Max(cx - reach, 0); x <= Math.Min(cx + reach, CellsPerSide - 1); x++)
            {
                int cell = y * CellsPerSide + x;
                for (int k = _cellStart[cell]; k < _cellStart[cell + 1]; k++)
                {
                    int j = _cellItems[k];
                    if (_units[j].Owner != owner || !_units[j].Alive) continue;
                    Fix d = (_units[j].Position - centre).LengthSquared;
                    if (d > bestDistance || (d == bestDistance && best >= 0 && j > best)) continue;
                    best = j;
                    bestDistance = d;
                }
            }
        return best;
    }

    /// <summary>The nearest enemy no closer than <paramref name="min"/> and no further than <paramref name="max"/>, or -1.</summary>
    private int NearestBeyond(int self, Fix min, Fix max, out Fix bestDistance)
    {
        FixVec2 at = _units[self].Position;
        int count = CollectEnemies(at, max, _team[_units[self].Owner]);
        Fix minSquared = min * min;
        int best = -1;
        bestDistance = Fix.Zero;
        for (int k = 0; k < count; k++)
        {
            int j = _found[k];
            Fix d = (_units[j].Position - at).LengthSquared;
            if (d < minSquared) continue;
            if (best < 0 || d < bestDistance || (d == bestDistance && j < best)) { best = j; bestDistance = d; }
        }
        return best;
    }

    /// <summary>For units that go for the rear: the nearest archer or caster in a wide search, or -1.</summary>
    private int RearTarget(int self, out Fix bestDistance)
    {
        FixVec2 at = _units[self].Position;
        int count = CollectEnemies(at, RearSearch, _team[_units[self].Owner]);
        int best = -1;
        bestDistance = Fix.Zero;
        for (int k = 0; k < count; k++)
        {
            int j = _found[k];
            if (!_softTargetByType[_units[j].TypeIndex]) continue;
            Fix d = (_units[j].Position - at).LengthSquared;
            if (best < 0 || d < bestDistance || (d == bestDistance && j < best)) { best = j; bestDistance = d; }
        }
        return best;
    }

    private static void MoveAway(ref Unit unit, FixVec2 from, Fix step)
    {
        FixVec2 delta = unit.Position - from;
        Fix distance = delta.Length;
        if (distance == Fix.Zero) return;
        unit.Position = Clamp(unit.Position + delta * step / distance);
    }

    // ---- Corpses and the risen --------------------------------------------------------------

    private void AddCorpse(FixVec2 position)
    {
        if (_corpseCount == _corpses.Length) Array.Resize(ref _corpses, _corpseCount * 2);
        _corpses[_corpseCount++] = new Corpse { Position = position };
        _corpseDensity[CellIndex(position)]++;
    }

    private void UseCorpse(int corpse, bool consume)
    {
        ref Corpse c = ref _corpses[corpse];
        if (c.Raised == 0 && !c.Gone) _corpseDensity[CellIndex(c.Position)]--;
        if (consume) c.Gone = true; else c.Raised++;
    }

    private bool CorpseOpenTo(int corpse, int owner) =>
        !_corpses[corpse].Gone && _corpses[corpse].Raised < (_massGraves[owner] ? 2 : 1);

    private int NearestCorpse(FixVec2 at, Fix reach, int owner)
    {
        Fix bestDistance = reach * reach;
        int best = -1;
        for (int c = 0; c < _corpseCount; c++)
        {
            if (!CorpseOpenTo(c, owner)) continue;
            Fix d = (_corpses[c].Position - at).LengthSquared;
            if (d > bestDistance || (d == bestDistance && best >= 0)) continue;
            best = c;
            bestDistance = d;
        }
        return best;
    }

    private int NewSquad(int owner, int banner, int typeIndex, int size, bool extra)
    {
        EnsureSquadCapacity(_nextSquad + 1);
        int squad = _nextSquad++;
        _squadOwner[squad] = owner;
        _squadBanner[squad] = banner;
        _squadType[squad] = typeIndex;
        _squadAlive[squad] = 0;
        _squadSize[squad] = size;
        _squadExtra[squad] = extra;
        _squadDestroyedTick[squad] = -1;
        _squadDestroyedBy[squad] = -1;
        _squadDeathlessUsed[squad] = false;
        _aegisUntil[squad] = 0;
        _fightA[squad] = _fightB[squad] = -1;
        _fightATick[squad] = _fightBTick[squad] = -1000;
        return squad;
    }

    private void SpawnUnit(int owner, int banner, int squad, int typeIndex, FixVec2 position)
    {
        EnsureCapacity(UnitCount + 1);
        _units[UnitCount] = new Unit
        {
            Id = UnitCount,
            Owner = owner,
            Banner = banner,
            Squad = squad,
            TypeIndex = typeIndex,
            Position = Clamp(position),
            Health = _defs[typeIndex].Health,
            Alive = true,
            LastHit = -1000,
        };
        UnitCount++;
        _alive[owner]++;
        _squadAlive[squad]++;
    }

    /// <summary>Stands a dead man up as one of the owner's risen, in the banner that raised him.</summary>
    private void Raise(int owner, int banner, bool asGuard, FixVec2 position)
    {
        int type = asGuard && _graveGuardType[owner] >= 0 ? _graveGuardType[owner] : _thrallType[owner];
        if (type < 0) return;
        int slot = (owner * BannersPerPlayer + banner) * 2 + (type == _thrallType[owner] ? 0 : 1);
        if (_risenSquad[slot] < 0) _risenSquad[slot] = NewSquad(owner, banner, type, 0, extra: true);
        int squad = _risenSquad[slot];
        if (_squadAlive[squad] == 0) { _squadDestroyedTick[squad] = -1; _squadDestroyedBy[squad] = -1; }
        SpawnUnit(owner, banner, squad, type, position);
        Events.Add(new BattleEvent(BattleEventKind.Raise, owner, position, position));
    }

    private void ReviveSquad(int squad, int count, bool atHome)
    {
        int owner = _squadOwner[squad];
        int revived = 0;
        for (int i = 0; i < UnitCount && revived < count; i++)
        {
            ref Unit unit = ref _units[i];
            if (unit.Squad != squad || unit.Alive) continue;
            unit.Alive = true;
            unit.Health = _defs[unit.TypeIndex].Health;
            unit.Cooldown = 0;
            unit.Run = 0;
            unit.SlowUntil = 0;
            unit.LastHit = Tick;
            if (atHome) unit.Position = Clamp(_homes[owner] + new FixVec2(Fix.FromInt(revived % 4 - 1), Fix.FromInt(revived / 4)));
            _alive[owner]++;
            _squadAlive[squad]++;
            revived++;
            Events.Add(new BattleEvent(BattleEventKind.Raise, owner, unit.Position, unit.Position));
        }
        if (revived > 0) { _squadDestroyedTick[squad] = -1; _squadDestroyedBy[squad] = -1; }
    }

    // ---- The command beat -------------------------------------------------------------------

    /// <summary>Everything that happens once a beat: faction rules, casters, relics. Returns true if soldiers were added.</summary>
    private bool BeatEffects()
    {
        int before = UnitCount, aliveBefore = 0;
        for (int p = 0; p < PlayerCount; p++) aliveBefore += _alive[p];

        if (Tick == 0)
            for (int s = 0; s < _nextSquad; s++)
                if (!_squadExtra[s]) _bannerSquadsStart[_squadOwner[s] * BannersPerPlayer + _squadBanner[s]]++;

        for (int b = 0; b < _banners.Length; b++)
        {
            int owner = b / BannersPerPlayer, banner = b % BannersPerPlayer;
            int squads = SquadsAlive(owner, banner);

            // Discipline.
            int cap = _disciplineCap[owner];
            if (cap > 0 && Tick > 0)
            {
                bool broken = _formationChangedNow[b] && !HeroIn(b, HeroKind.Marshal);
                if (broken || squads * 2 <= _bannerSquadsStart[b]) _discipline[b] = 0;
                else
                {
                    int gain = _freshReserves[owner] && banner == BannersPerPlayer - 1 && !_bannerFought[b] ? 2 : 1;
                    _discipline[b] = Math.Min(cap, _discipline[b] + gain);
                }
            }
            _formationChangedNow[b] = false;

            // Bloodlust drains while a banner stands still.
            if (_stacks[b] > 0 && _banners[b].Order == Order.Hold && !HeroIn(b, HeroKind.Warboss))
                _stacks[b] = Math.Max(0, _stacks[b] - 2);

            // Horn of the Last Stand.
            if (_horn[owner] && !_hornUsed[owner] && _bannerSquadsStart[b] >= 2 && squads == 1)
            {
                _hornUsed[owner] = true;
                _hornUntil[b] = Tick + BeatTicks;
            }
        }

        if (_anyAegis) CastAegis();
        if (_anyDarkCraft) DarkCraft();
        Harvest();

        // Field Surgeon: the first squad lost comes back at half strength.
        for (int p = 0; p < PlayerCount; p++)
        {
            int squad = _surgeonSquad[p];
            if (squad < 0 || Tick < _surgeonTick[p]) continue;
            _surgeonSquad[p] = -2;
            if (_eliminatedAtTick[p] < 0 && _squadAlive[squad] == 0)
                ReviveSquad(squad, Math.Max(1, _squadSize[squad] / 2), atHome: true);
        }

        int aliveAfter = 0;
        for (int p = 0; p < PlayerCount; p++) aliveAfter += _alive[p];
        return UnitCount != before || aliveAfter != aliveBefore;
    }

    /// <summary>Each court wizard shields the fullest squad of his banner from missiles until the next beat.</summary>
    private void CastAegis()
    {
        for (int i = 0; i < UnitCount; i++)
        {
            ref readonly Unit wizard = ref _units[i];
            if (!wizard.Alive || _abilityByType[wizard.TypeIndex] != Ability.Aegis) continue;
            int best = -1;
            for (int s = 0; s < _nextSquad; s++)
            {
                if (_squadOwner[s] != wizard.Owner || _squadBanner[s] != wizard.Banner || s == wizard.Squad) continue;
                if (_squadAlive[s] == 0 || _aegisUntil[s] > Tick) continue;
                if (best < 0 || _squadAlive[s] > _squadAlive[best]) best = s;
            }
            if (_greaterAegisByType[wizard.TypeIndex])
            {
                for (int s = 0; s < _nextSquad; s++)
                    if (_squadOwner[s] == wizard.Owner && _squadBanner[s] == wizard.Banner && s != wizard.Squad && _squadAlive[s] > 0)
                        _aegisUntil[s] = Tick + BeatTicks;
            }
            else if (best >= 0) _aegisUntil[best] = Tick + BeatTicks;
        }
    }

    /// <summary>Each necromancer raises the nearest corpse in his reach as a grave guard.</summary>
    private void DarkCraft()
    {
        int count = UnitCount;
        for (int i = 0; i < count; i++)
        {
            if (!_units[i].Alive || _abilityByType[_units[i].TypeIndex] != Ability.DarkCraft) continue;
            int owner = _units[i].Owner;
            for (int raised = _blackCandleByType[_units[i].TypeIndex] ? 2 : 1; raised > 0; raised--)
            {
                int corpse = NearestCorpse(_units[i].Position, _rangeByType[_units[i].TypeIndex], owner);
                if (corpse < 0) break;
                FixVec2 at = _corpses[corpse].Position;
                UseCorpse(corpse, consume: false);
                Raise(owner, _units[i].Banner, asGuard: true, at);
            }
        }
    }

    private void Harvest()
    {
        for (int owner = 0; owner < PlayerCount; owner++)
        {
            if (_thrallType[owner] < 0 || _alive[owner] == 0) continue;
            int budget = _harvest[owner];
            int wardenBanner = -1, wardenBudget = 0;
            for (int banner = 0; banner < BannersPerPlayer; banner++)
                if (HeroIn(owner * BannersPerPlayer + banner, HeroKind.GraveWarden)) { wardenBanner = banner; wardenBudget = 3; }
            if (budget + wardenBudget == 0) continue;

            int corpses = _corpseCount;
            for (int c = 0; c < corpses && budget + wardenBudget > 0; c++)
            {
                if (!CorpseOpenTo(c, owner)) continue;
                int near = NearestOwned(_corpses[c].Position, HarvestReach, owner);
                if (near < 0) continue;
                int banner = _units[near].Banner;
                if (budget > 0) budget--;
                else if (banner == wardenBanner) wardenBudget--;
                else continue;
                FixVec2 at = _corpses[c].Position;
                UseCorpse(c, consume: false);
                Raise(owner, banner, asGuard: false, at);
            }
        }
    }

    /// <summary>Once a second: trolls knit, the colossus feeds.</summary>
    private void Upkeep()
    {
        for (int i = 0; i < UnitCount; i++)
        {
            ref Unit unit = ref _units[i];
            if (!unit.Alive) continue;
            int max = _defs[unit.TypeIndex].Health;
            if (unit.Health >= max) continue;

            Ability ability = _abilityByType[unit.TypeIndex];
            if (ability == Ability.Regenerate && Tick - unit.LastHit >= 3 * TicksPerSecond)
                unit.Health = Math.Min(max, unit.Health + max / 20);
            else if (ability == Ability.Gorge)
            {
                int corpse = NearestCorpse(unit.Position, GorgeReach, unit.Owner);
                if (corpse < 0) continue;
                UseCorpse(corpse, consume: true);
                unit.Health = Math.Min(max, unit.Health + max / 20);
                Events.Add(new BattleEvent(BattleEventKind.Heal, unit.Owner, unit.Position, unit.Position));
            }
        }
    }

    // ---- Death ------------------------------------------------------------------------------

    /// <summary>Called for every soldier that dies, after the counters are kept.</summary>
    private void OnDeath(int victim, int attacker)
    {
        ref readonly Unit dead = ref _units[victim];
        int type = dead.TypeIndex;
        _squadLastDeath[dead.Squad] = dead.Position;

        if (!_noCorpseByType[type])
        {
            int corpses = attacker >= 0 ? _corpsesByType[_units[attacker].TypeIndex] : 1;
            for (int k = 0; k < corpses; k++) AddCorpse(dead.Position);
        }

        if (attacker >= 0 && _units[attacker].Alive && _healOnKillByType[_units[attacker].TypeIndex] > 0)
        {
            ref Unit killer = ref _units[attacker];
            killer.Health = Math.Min(_defs[killer.TypeIndex].Health, killer.Health + _healOnKillByType[killer.TypeIndex]);
        }

        if (_powderKeg[dead.Owner] && !_kegUsed[dead.Owner] && _heavyByType[type])
        {
            _kegUsed[dead.Owner] = true;
            _kegOwner = dead.Owner;
            _kegUnit = victim;
            _kegAt = dead.Position;
        }
    }

    /// <summary>Called when a squad's last soldier falls. <paramref name="attacker"/> is the unit that struck the blow, or -1.</summary>
    private void OnSquadDestroyed(int squad, int killerBanner, int attacker)
    {
        if (_squadExtra[squad]) return;
        _wiped.Add(squad);
        if (killerBanner < 0) return;

        int killer = killerBanner / BannersPerPlayer;
        if (_lustCap[killer] > 0)
        {
            int gain = 1;
            if (_mightMakesRight[killer] && _heavyByType[_units[attacker].TypeIndex]) gain = 2;
            if (_banners[killerBanner].Direction is Direction.Left or Direction.Right && HeroIn(killerBanner, HeroKind.Beastmaster)) gain = 2;
            _stacks[killerBanner] = Math.Min(_lustCap[killer], _stacks[killerBanner] + gain);
        }

        if (HeroIn(killerBanner, HeroKind.PaleLady))
        {
            int banner = killerBanner % BannersPerPlayer;
            for (int i = 0; i < UnitCount; i++)
            {
                ref Unit unit = ref _units[i];
                if (!unit.Alive || unit.Owner != killer || unit.Banner != banner) continue;
                int max = _defs[unit.TypeIndex].Health;
                unit.Health = Math.Min(max, unit.Health + (max * 3 + 9) / 10);
            }
            Events.Add(new BattleEvent(BattleEventKind.Heal, killer, _bannerCentre[killerBanner], _bannerCentre[killerBanner]));
        }
    }

    /// <summary>After the tick's deaths: the deathless stand again, the dead that do not rest rise, the surgeon takes note.</summary>
    private void ResolveWiped()
    {
        foreach (int squad in _wiped)
        {
            if (_squadAlive[squad] > 0) continue;
            int owner = _squadOwner[squad];
            int type = _squadType[squad];

            if (_abilityByType[type] == Ability.Deathless && !_squadDeathlessUsed[squad])
            {
                _squadDeathlessUsed[squad] = true;
                ReviveSquad(squad, _unbreakingByType[type] ? (_squadSize[squad] + 1) / 2 : (_squadSize[squad] + 2) / 3, atHome: false);
                continue;
            }

            if (_deadDontRest[owner] && _thrallType[owner] >= 0 && type != _thrallType[owner])
            {
                int rise = Math.Min(12, Math.Max(1, _squadSize[squad] / 2));
                for (int k = 0; k < rise; k++)
                {
                    var offset = new FixVec2(Fix.FromRatio(k % 4 * 2 - 3, 2), Fix.FromRatio(k / 4 * 2 - 2, 2));
                    Raise(owner, _squadBanner[squad], asGuard: false, _squadLastDeath[squad] + offset);
                }
            }

            if (_fieldSurgeon[owner] && _surgeonSquad[owner] == -1)
            {
                _surgeonSquad[owner] = squad;
                _surgeonTick[owner] = (Tick / BeatTicks + 2) * BeatTicks;
            }
        }
        _wiped.Clear();
    }

    /// <summary>The powder keg goes off a tick after its bearer dies.</summary>
    private void ApplyKeg()
    {
        if (_kegOwner < 0) return;
        int count = CollectEnemies(_kegAt, KegRadius, _team[_kegOwner]);
        for (int k = 0; k < count; k++)
        {
            _pendingDamage[_found[k]] += KegDamage;
            _lastAttacker[_found[k]] = _kegUnit;
            _units[_found[k]].LastHit = Tick;
        }
        Events.Add(new BattleEvent(BattleEventKind.Blast, _kegOwner, _kegAt, _kegAt));
        _kegOwner = -1;
    }

    private void HashAbilities(ref ulong hash)
    {
        for (int i = 0; i < UnitCount; i++)
        {
            Mix(ref hash, (ulong)_units[i].Run);
            Mix(ref hash, (ulong)_units[i].LastHit);
            Mix(ref hash, (ulong)_units[i].SlowUntil);
        }
        for (int p = 0; p < PlayerCount; p++)
        {
            Mix(ref hash, (ulong)_heroUnit[p]);
            Mix(ref hash, (_hornUsed[p] ? 1UL : 0UL) | (_kegUsed[p] ? 2UL : 0UL));
            Mix(ref hash, (ulong)_surgeonSquad[p]);
            Mix(ref hash, (ulong)_surgeonTick[p]);
        }
        for (int b = 0; b < _banners.Length; b++)
        {
            Mix(ref hash, (ulong)_discipline[b]);
            Mix(ref hash, (ulong)_stacks[b]);
            Mix(ref hash, (ulong)_bannerSquadsStart[b]);
            Mix(ref hash, _bannerFought[b] ? 1UL : 0UL);
            Mix(ref hash, (ulong)_drumsUntil[b]);
            Mix(ref hash, (ulong)_hornUntil[b]);
            Mix(ref hash, (ulong)_risenSquad[b * 2]);
            Mix(ref hash, (ulong)_risenSquad[b * 2 + 1]);
            Mix(ref hash, _formationChangedNow[b] ? 1UL : 0UL);
        }
        for (int s = 0; s < _nextSquad; s++)
        {
            Mix(ref hash, (ulong)_squadSize[s]);
            Mix(ref hash, (_squadExtra[s] ? 1UL : 0UL) | (_squadDeathlessUsed[s] ? 2UL : 0UL));
            Mix(ref hash, (ulong)_aegisUntil[s]);
            Mix(ref hash, (ulong)_fightA[s]);
            Mix(ref hash, (ulong)_fightATick[s]);
            Mix(ref hash, (ulong)_fightB[s]);
            Mix(ref hash, (ulong)_fightBTick[s]);
            Mix(ref hash, (ulong)_squadLastDeath[s].X.Raw);
            Mix(ref hash, (ulong)_squadLastDeath[s].Y.Raw);
        }
        Mix(ref hash, (ulong)_corpseCount);
        for (int c = 0; c < _corpseCount; c++)
        {
            Mix(ref hash, (ulong)_corpses[c].Position.X.Raw);
            Mix(ref hash, (ulong)_corpses[c].Position.Y.Raw);
            Mix(ref hash, (uint)_corpses[c].Raised | (_corpses[c].Gone ? 256UL : 0UL));
        }
        Mix(ref hash, (ulong)_kegOwner);
        Mix(ref hash, (ulong)_kegUnit);
        Mix(ref hash, (ulong)_kegAt.X.Raw);
        Mix(ref hash, (ulong)_kegAt.Y.Raw);
    }
}
