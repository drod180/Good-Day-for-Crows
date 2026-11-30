namespace Crows.Sim;

public enum OfferKind { Recruit, Upgrade, Doctrine }

/// <summary>One card in a draft. <see cref="Id"/> is a unit, upgrade or doctrine id, by <see cref="Kind"/>.</summary>
public sealed record Offer(OfferKind Kind, string Id, string Name, string Rarity, string Text);

/// <summary>The offers one player chooses from after a battle.</summary>
public sealed class DraftSet
{
    internal readonly List<Offer> OfferList = new();
    internal readonly List<int> TakenList = new();
    internal SealStep Step = null!;

    public int Seals { get; internal init; }
    public IReadOnlyList<Offer> Offers => OfferList;
    /// <summary>Indexes into <see cref="Offers"/> already picked.</summary>
    public IReadOnlyList<int> Taken => TakenList;
    public int Picks => Step.Picks;
    public int PicksLeft => Math.Min(Step.Picks, OfferList.Count) - TakenList.Count;
    /// <summary>Rerolls this draft grants, on top of the player's free one for the match.</summary>
    public int Rerolls { get; internal set; }
}

// The draft: what is offered after each battle and what taking it does.
//
// Only offers the simulation can honour are dealt. Recruits always work. Upgrades and
// doctrines work when their effect is a plain change to a unit's numbers or to a match rule;
// those that need abilities, faction rules or relics wait until those exist.
public sealed partial class Match
{
    /// <summary>Upgrades that work today: percent of health kept, and bodies added to the squad.</summary>
    private static readonly (string Id, int HealthPercent, int ExtraBodies)[] UnitUpgrades =
    {
        ("drilled_levy", 150, 0),
        ("barded_horses", 150, 0),
        ("thrall_tide", 100, 8),
        ("great_wolves", 100, 4),
    };

    private static readonly string[] WorkingDoctrines = { "free_company", "deep_reserves", "war_council", "quartermaster" };

    public static bool UpgradeWorks(string id) => Array.Exists(UnitUpgrades, u => u.Id == id);
    public static bool DoctrineWorks(string id) => Array.IndexOf(WorkingDoctrines, id) >= 0;

    public DraftSet? Draft(int player) => _drafts[player];

    /// <summary>True once a faction's signature rule would be switched on for this player.</summary>
    public bool HasAllegiance(int player, int faction) =>
        _players[player].Allegiance[faction] >= _data.Offers.Allegiance.PointsNeeded;

    /// <summary>Takes one offer from the player's draft. Returns false if it cannot be taken.</summary>
    public bool Pick(int player, int offerIndex)
    {
        Require(MatchPhase.Draft);
        DraftSet? draft = _drafts[player];
        if (draft is null || draft.PicksLeft <= 0) return false;
        if (offerIndex < 0 || offerIndex >= draft.OfferList.Count || draft.TakenList.Contains(offerIndex)) return false;

        PlayerState state = _players[player];
        Offer offer = draft.OfferList[offerIndex];
        AllegianceRules allegiance = _data.Offers.Allegiance;

        switch (offer.Kind)
        {
            case OfferKind.Recruit:
            {
                UnitDef unit = _data.Unit(offer.Id);
                state.RosterList.Add(new RosterSquad { Unit = _data.UnitIndex(offer.Id), Banner = UsualBanner(unit.Role) });
                if (!unit.Common)
                    AddAllegiance(state, Array.IndexOf(GameData.Factions, unit.Faction), allegiance.PointsPerUnitOrDoctrine);
                break;
            }

            case OfferKind.Upgrade:
                state.UpgradeList.Add(offer.Id);
                break;

            case OfferKind.Doctrine:
            {
                state.DoctrineList.Add(offer.Id);
                string? faction = Array.Find(_data.Offers.Doctrines, d => d.Id == offer.Id)!.Faction;
                if (faction is not null)
                    AddAllegiance(state, Array.IndexOf(GameData.Factions, faction), allegiance.PointsPerUnitOrDoctrine);
                break;
            }
        }

        draft.TakenList.Add(offerIndex);
        return true;
    }

    /// <summary>
    /// Deals the player's draft again. Uses a reroll the draft grants if it has one, and
    /// otherwise the player's free reroll for the match. Not allowed once a pick is made.
    /// </summary>
    public bool Reroll(int player)
    {
        Require(MatchPhase.Draft);
        DraftSet? draft = _drafts[player];
        PlayerState state = _players[player];
        if (draft is null || draft.TakenList.Count > 0) return false;

        if (draft.Rerolls > 0) draft.Rerolls--;
        else if (state.FreeRerolls > 0) state.FreeRerolls--;
        else return false;

        FillDraft(state, draft);
        return true;
    }

    /// <summary>Vanguard for chaff and line, main body for shock and heavy, reserve for ranged and casters.</summary>
    public static int UsualBanner(string role) => role switch
    {
        "shock" or "heavy" => 1,
        "ranged" or "caster" => 2,
        _ => 0,
    };

    private DraftSet BuildDraft(PlayerState player, int seals)
    {
        SealStep step = StepFor(_data.MissionRules.SealLadder, s => s.MinSeals, seals);
        var draft = new DraftSet
        {
            Seals = seals,
            Step = step,
            Rerolls = (step.Reroll ? 1 : 0) + (player.DoctrineList.Contains("quartermaster") ? 1 : 0),
        };
        FillDraft(player, draft);
        return draft;
    }

    private sealed record Candidate(Offer Offer, int Rarity, bool OnBuild);

    private void FillDraft(PlayerState player, DraftSet draft)
    {
        draft.OfferList.Clear();
        SealStep step = draft.Step;
        List<Candidate> pool = Candidates(player);
        int maxRarity = Array.IndexOf(GameData.Rarities, step.MaxRarity);
        RarityOdds odds = StepFor(_data.Offers.RarityOdds, o => o.FromRound, Round);

        for (int slot = 0; slot < step.Offers; slot++)
        {
            int roll = _rng.NextInt(100);
            int rarity = roll < odds.Common ? 0 : roll < odds.Common + odds.Uncommon ? 1 : 2;
            if (step.GuaranteedRare && slot == 1) rarity = 2;
            if (step.RarityBump && slot == step.Offers - 1) rarity++; // a rarity bump moves one offer up a tier
            rarity = Math.Min(rarity, maxRarity);
            bool onBuild = _rng.NextInt(100) < _data.Offers.OnBuildShare;

            // Every set holds at least one recruit, so no draft leaves you unable to grow.
            Candidate? pick = PickCandidate(pool, draft, recruitOnly: slot == 0, rarity, onBuild, maxRarity);
            if (pick is not null) draft.OfferList.Add(pick.Offer);
        }
    }

    /// <summary>
    /// Finds an offer as close to the roll as the pool allows: the rolled rarity on the rolled
    /// side of the build, then that rarity either side, then lower rarities, then higher ones.
    /// </summary>
    private Candidate? PickCandidate(List<Candidate> pool, DraftSet draft, bool recruitOnly, int rarity, bool onBuild, int maxRarity)
    {
        var open = pool
            .Where(c => (!recruitOnly || c.Offer.Kind == OfferKind.Recruit) && !draft.OfferList.Contains(c.Offer))
            .ToList();

        var exact = open.Where(c => c.Rarity == rarity && c.OnBuild == onBuild).ToList();
        if (exact.Count > 0) return exact[_rng.NextInt(exact.Count)];

        for (int r = rarity; r >= 0; r--)
        {
            var at = open.Where(c => c.Rarity == r).ToList();
            if (at.Count > 0) return at[_rng.NextInt(at.Count)];
        }
        for (int r = rarity + 1; r <= maxRarity; r++)
        {
            var at = open.Where(c => c.Rarity == r).ToList();
            if (at.Count > 0) return at[_rng.NextInt(at.Count)];
        }
        return null;
    }

    /// <summary>Everything that could be offered to this player right now, in data-file order.</summary>
    private List<Candidate> Candidates(PlayerState player)
    {
        var pool = new List<Candidate>();
        OfferFile offers = _data.Offers;

        foreach (string id in _rules.UnitPool)
        {
            UnitDef unit = _data.Unit(id);
            string rarity = offers.RecruitRarityByRole[unit.Role];
            int faction = Array.IndexOf(GameData.Factions, unit.Faction);
            bool owned = player.RosterList.Any(s => _data.Units[s.Unit].Id == id);
            bool onBuild = owned || (!unit.Common && player.Allegiance[faction] > 0);
            string text = $"A squad of {unit.SquadSize} joins you ({unit.Supply} supply)";
            pool.Add(new Candidate(new Offer(OfferKind.Recruit, id, unit.Name, rarity, text), RarityIndex(rarity), onBuild));
        }

        // No dead cards: an upgrade is only offered for a unit you own, and never twice.
        foreach (UpgradeDef upgrade in offers.Upgrades)
        {
            if (!UpgradeWorks(upgrade.Id) || player.UpgradeList.Contains(upgrade.Id)) continue;
            if (!player.RosterList.Any(s => _data.Units[s.Unit].Id == upgrade.Unit)) continue;
            string text = $"{_data.Unit(upgrade.Unit).Name}: {upgrade.Effect}";
            pool.Add(new Candidate(new Offer(OfferKind.Upgrade, upgrade.Id, upgrade.Name, upgrade.Rarity, text), RarityIndex(upgrade.Rarity), true));
        }

        if (player.DoctrineList.Count < offers.Limits.Doctrines)
            foreach (DoctrineDef doctrine in offers.Doctrines)
            {
                if (!DoctrineWorks(doctrine.Id) || player.DoctrineList.Contains(doctrine.Id)) continue;
                bool onBuild = doctrine.Faction is not null
                    && player.Allegiance[Array.IndexOf(GameData.Factions, doctrine.Faction)] > 0;
                pool.Add(new Candidate(
                    new Offer(OfferKind.Doctrine, doctrine.Id, doctrine.Name, doctrine.Rarity, doctrine.Effect),
                    RarityIndex(doctrine.Rarity), onBuild));
            }

        return pool;
    }

    private static int RarityIndex(string rarity) => Array.IndexOf(GameData.Rarities, rarity);

    /// <summary>
    /// Adds allegiance points. A player may hold at most two allegiances, so points toward a
    /// third faction are lost once two have reached the threshold.
    /// </summary>
    private void AddAllegiance(PlayerState player, int faction, int points)
    {
        if (faction < 0) return;
        AllegianceRules rules = _data.Offers.Allegiance;
        int held = player.Allegiance.Count(p => p >= rules.PointsNeeded);
        if (player.Allegiance[faction] < rules.PointsNeeded && held >= rules.MaxAllegiances) return;
        player.Allegiance[faction] += points;
    }

    /// <summary>A unit as this player fields it, with their upgrades and doctrines applied.</summary>
    public UnitDef EffectiveUnit(PlayerState player, UnitDef unit)
    {
        int health = unit.Health, size = unit.SquadSize, damage = unit.Damage;

        foreach (string owned in player.UpgradeList)
        {
            if (Array.Find(_data.Offers.Upgrades, u => u.Id == owned)?.Unit != unit.Id) continue;
            var effect = Array.Find(UnitUpgrades, u => u.Id == owned);
            if (effect.Id is null) continue;
            health = health * effect.HealthPercent / 100;
            size += effect.ExtraBodies;
        }

        // Free Company: while you hold no allegiance, common units gain +25% health and damage.
        bool sworn = player.Allegiance.Any(p => p >= _data.Offers.Allegiance.PointsNeeded);
        if (unit.Common && !sworn && player.DoctrineList.Contains("free_company"))
        {
            health = (health * 125 + 50) / 100;
            damage = (damage * 125 + 50) / 100;
        }

        return unit with { Health = health, SquadSize = size, Damage = damage };
    }
}
