using System.Text.Json;
using System.Text.Json.Serialization;

namespace Crows.Sim;

public enum UnitRange { Melee, Short, Long, VeryLong }
public enum UnitSpeed { Slow, Medium, Fast, VeryFast }

public sealed record AbilityDef(string Id, string Text);

public sealed record UnitDef(
    string Id,
    string Name,
    string Faction,
    string Role,
    bool Common,
    int SquadSize,
    int Supply,
    int Health,
    int Damage,
    bool Area,
    UnitRange Range,
    UnitSpeed Speed,
    string[] Tags,
    AbilityDef? Ability)
{
    /// <summary>Ids of the upgrades this unit carries for the player fielding it. Never set in the data file.</summary>
    public string[] Upgrades { get; init; } = Array.Empty<string>();
}

public sealed record MissionDef(
    string Id,
    string Name,
    string Shape,
    string Objective,
    string? Metric,
    int[]? Tiers,
    string[]? Parts,
    int? Target,
    string[] Needs,
    string? Lock,
    MissionReward? Reward = null);

public sealed record MissionReward(string Type, string? Faction, int? Count);
public sealed record SlotStep(int FromRound, int Slots);
public sealed record SealStep(int MinSeals, int Offers, int Picks, string MaxRarity, bool RarityBump, bool Reroll, bool GuaranteedRare);
public sealed record OfferLimits(int Doctrines, int Relics, int Heroes);
public sealed record RarityOdds(int FromRound, int Common, int Uncommon, int Rare);
public sealed record AllegianceRules(int PointsNeeded, int PointsPerUnitOrDoctrine, int PointsPerCampaign, int MaxAllegiances);

public sealed record UpgradeDef(string Id, string Name, string Unit, string Effect, string Rarity);
public sealed record DoctrineDef(string Id, string Name, string? Faction, string Effect, string Rarity);
public sealed record RelicDef(string Id, string Name, string Effect);
public sealed record HeroDef(string Id, string Name, string Faction, string Aura);

public sealed record UnitFile(int Version, UnitDef[] Units);
public sealed record MissionFile(
    int Version,
    SlotStep[] SlotsByRound,
    int ExtraOffersBeyondSlots,
    SealStep[] SealLadder,
    MissionDef[] Missions);

public sealed record OfferFile(
    int Version,
    OfferLimits Limits,
    int OnBuildShare,
    int HeroFromRound,
    RarityOdds[] RarityOdds,
    Dictionary<string, string> RecruitRarityByRole,
    AllegianceRules Allegiance,
    UpgradeDef[] Upgrades,
    DoctrineDef[] Doctrines,
    RelicDef[] Relics,
    HeroDef[] Heroes);

/// <summary>Everything loaded from the data folder. Loaded once at match start.</summary>
public sealed class GameData
{
    public static readonly string[] Factions = { "crown", "grave", "horde" };
    public static readonly string[] Roles = { "chaff", "line", "ranged", "shock", "heavy", "caster" };
    public static readonly string[] MissionShapes = { "graded", "all_or_nothing", "multi_part", "campaign" };
    public static readonly string[] Rarities = { "common", "uncommon", "rare" };

    public required UnitDef[] Units { get; init; }
    public required MissionDef[] Missions { get; init; }
    public required MissionFile MissionRules { get; init; }
    public required OfferFile Offers { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) },
    };

    public static GameData Load(string dataDirectory)
    {
        var data = new GameData
        {
            Units = Read<UnitFile>(dataDirectory, "units.json").Units,
            MissionRules = Read<MissionFile>(dataDirectory, "missions.json"),
            Missions = Read<MissionFile>(dataDirectory, "missions.json").Missions,
            Offers = Read<OfferFile>(dataDirectory, "offers.json"),
        };
        var problems = data.Validate();
        if (problems.Count > 0)
            throw new InvalidDataException("Game data is invalid:\n" + string.Join("\n", problems));
        return data;
    }

    /// <summary>
    /// A hash of the data files, ignoring line endings. Machines in one game must hold the
    /// same data, or their simulations part ways on the first tick.
    /// </summary>
    public static ulong HashFiles(string dataDirectory)
    {
        ulong hash = 14695981039346656037UL;
        foreach (string file in new[] { "units.json", "missions.json", "offers.json" })
            foreach (char c in File.ReadAllText(Path.Combine(dataDirectory, file)))
            {
                if (c == (char)13) continue;
                hash = unchecked((hash ^ c) * 1099511628211UL);
            }
        return hash;
    }

    public UnitDef Unit(string id) =>
        Array.Find(Units, u => u.Id == id) ?? throw new KeyNotFoundException($"No unit '{id}'");

    public int UnitIndex(string id)
    {
        int index = Array.FindIndex(Units, u => u.Id == id);
        return index >= 0 ? index : throw new KeyNotFoundException($"No unit '{id}'");
    }

    /// <summary>Returns a list of human-readable problems; empty when the data is sound.</summary>
    public List<string> Validate()
    {
        var problems = new List<string>();

        CheckUnique(Units.Select(u => u.Id), "unit", problems);
        CheckUnique(Missions.Select(m => m.Id), "mission", problems);
        CheckUnique(Offers.Upgrades.Select(u => u.Id), "upgrade", problems);
        CheckUnique(Offers.Doctrines.Select(d => d.Id), "doctrine", problems);
        CheckUnique(Offers.Relics.Select(r => r.Id), "relic", problems);
        CheckUnique(Offers.Heroes.Select(h => h.Id), "hero", problems);

        foreach (var u in Units)
        {
            if (!Factions.Contains(u.Faction)) problems.Add($"unit {u.Id}: unknown faction '{u.Faction}'");
            if (!Roles.Contains(u.Role)) problems.Add($"unit {u.Id}: unknown role '{u.Role}'");
            if (u.SquadSize <= 0 || u.Supply <= 0 || u.Health <= 0 || u.Damage < 0)
                problems.Add($"unit {u.Id}: squad size, supply and health must be positive");
            if (u.Common != (u.Role == "chaff")) problems.Add($"unit {u.Id}: only chaff units are common");
            if (u.Common && u.Ability is not null) problems.Add($"unit {u.Id}: common units have no ability");
        }

        foreach (var faction in Factions)
            foreach (var role in Roles)
            {
                int count = Units.Count(u => u.Faction == faction && u.Role == role);
                if (count != 1) problems.Add($"faction {faction} has {count} units in role {role}; expected 1");
            }

        foreach (var m in Missions)
        {
            if (!MissionShapes.Contains(m.Shape)) problems.Add($"mission {m.Id}: unknown shape '{m.Shape}'");
            if (m.Shape == "graded" && m.Tiers?.Length != 3) problems.Add($"mission {m.Id}: graded missions need 3 tiers");
            if (m.Shape == "multi_part" && (m.Parts is null || m.Parts.Length < 2))
                problems.Add($"mission {m.Id}: multi-part missions need at least 2 parts");
            if (m.Shape == "campaign" && m.Target is null) problems.Add($"mission {m.Id}: campaign missions need a target");
        }

        if (MissionRules.SlotsByRound is not { Length: > 0 } || MissionRules.SlotsByRound[0].FromRound != 1)
            problems.Add("missions: slotsByRound must start at round 1");
        if (MissionRules.SealLadder is not { Length: > 0 } || MissionRules.SealLadder[0].MinSeals != 0)
            problems.Add("missions: sealLadder must start at 0 seals");
        else
            foreach (var step in MissionRules.SealLadder)
            {
                if (!Rarities.Contains(step.MaxRarity)) problems.Add($"seal ladder: unknown rarity '{step.MaxRarity}'");
                if (step.Picks < 1 || step.Picks > step.Offers) problems.Add("seal ladder: picks must be between 1 and offers");
            }

        if (Offers.RarityOdds is not { Length: > 0 } || Offers.RarityOdds[0].FromRound != 1)
            problems.Add("offers: rarityOdds must start at round 1");
        else
            foreach (var odds in Offers.RarityOdds)
                if (odds.Common + odds.Uncommon + odds.Rare != 100)
                    problems.Add($"offers: rarity odds from round {odds.FromRound} must add up to 100");

        if (Offers.RecruitRarityByRole is null)
            problems.Add("offers: recruitRarityByRole is missing");
        else
            foreach (var role in Roles)
                if (!Offers.RecruitRarityByRole.TryGetValue(role, out var rarity) || !Rarities.Contains(rarity))
                    problems.Add($"offers: role '{role}' needs a recruit rarity");

        foreach (var up in Offers.Upgrades)
        {
            if (Units.All(u => u.Id != up.Unit)) problems.Add($"upgrade {up.Id}: unknown unit '{up.Unit}'");
            if (!Rarities.Contains(up.Rarity)) problems.Add($"upgrade {up.Id}: unknown rarity '{up.Rarity}'");
        }

        foreach (var d in Offers.Doctrines)
        {
            if (d.Faction is not null && !Factions.Contains(d.Faction))
                problems.Add($"doctrine {d.Id}: unknown faction '{d.Faction}'");
            if (!Rarities.Contains(d.Rarity)) problems.Add($"doctrine {d.Id}: unknown rarity '{d.Rarity}'");
        }

        foreach (var h in Offers.Heroes)
            if (!Factions.Contains(h.Faction)) problems.Add($"hero {h.Id}: unknown faction '{h.Faction}'");

        return problems;
    }

    private static void CheckUnique(IEnumerable<string> ids, string kind, List<string> problems)
    {
        foreach (var group in ids.GroupBy(id => id).Where(g => g.Count() > 1))
            problems.Add($"duplicate {kind} id '{group.Key}'");
    }

    private static T Read<T>(string directory, string file)
    {
        string path = Path.Combine(directory, file);
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options)
            ?? throw new InvalidDataException($"{path} is empty");
    }
}
