namespace Crows.Sim;

public enum OfferKind { Recruit, Upgrade, Doctrine, Relic, Hero }

/// <summary>One card in a draft. <see cref="Id"/> is a unit, upgrade, doctrine, relic or hero id, by <see cref="Kind"/>.</summary>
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
    public int PicksLeft => Math.Min(Step.Picks, BonusStart) - TakenList.Count(i => i < BonusStart);
    /// <summary>
    /// Offers from this index on are a reward (the relics a finished Kingmaker campaign pays).
    /// They are picked from separately and never rerolled.
    /// </summary>
    public int BonusStart { get; internal set; }
    public int BonusPicksLeft { get; internal set; }
    /// <summary>Rerolls this draft grants, on top of the player's free one for the match.</summary>
    public int Rerolls { get; internal set; }
}

// The draft: what is offered after each battle and what taking it does.
public sealed partial class Match
{
    /// <summary>Upgrades that change a unit's numbers: percent of health kept, and bodies added to the squad.</summary>
    private static readonly (string Id, int HealthPercent, int ExtraBodies)[] UnitUpgrades =
    {
        ("drilled_levy", 150, 0),
        ("barded_horses", 150, 0),
        ("thrall_tide", 100, 8),
        ("great_wolves", 100, 4),
    };

    public DraftSet? Draft(int player) => _drafts[player];

    /// <summary>True once a faction's signature rule would be switched on for this player.</summary>
    public bool HasAllegiance(int player, int faction) =>
        _players[player].Allegiance[faction] >= _data.Offers.Allegiance.PointsNeeded;

    /// <summary>
    /// Takes one offer from the player's draft. A recruit may take the place of a common squad
    /// already owned (<paramref name="replaceSquad"/> is its place in the roster), which frees
    /// that squad's supply. Returns false if the offer cannot be taken.
    /// </summary>
    public bool Pick(int player, int offerIndex, int replaceSquad = -1)
    {
        Require(MatchPhase.Draft);
        DraftSet? draft = _drafts[player];
        if (draft is null) return false;
        if (offerIndex < 0 || offerIndex >= draft.OfferList.Count || draft.TakenList.Contains(offerIndex)) return false;
        bool bonus = offerIndex >= draft.BonusStart;
        if (bonus ? draft.BonusPicksLeft <= 0 : draft.PicksLeft <= 0) return false;

        PlayerState state = _players[player];
        Offer offer = draft.OfferList[offerIndex];
        AllegianceRules allegiance = _data.Offers.Allegiance;

        switch (offer.Kind)
        {
            case OfferKind.Recruit:
            {
                UnitDef unit = _data.Unit(offer.Id);
                if (replaceSquad >= 0)
                {
                    if (replaceSquad >= state.RosterList.Count || !_data.Units[state.RosterList[replaceSquad].Unit].Common) return false;
                    state.RosterList.RemoveAt(replaceSquad);
                }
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
                if (state.DoctrineList.Count >= _data.Offers.Limits.Doctrines) return false;
                state.DoctrineList.Add(offer.Id);
                string? faction = Array.Find(_data.Offers.Doctrines, d => d.Id == offer.Id)!.Faction;
                if (faction is not null)
                    AddAllegiance(state, Array.IndexOf(GameData.Factions, faction), allegiance.PointsPerUnitOrDoctrine);
                break;
            }

            case OfferKind.Relic:
                if (state.RelicList.Count >= _data.Offers.Limits.Relics) return false;
                state.RelicList.Add(offer.Id);
                break;

            case OfferKind.Hero:
                state.Hero = offer.Id; // an army holds one hero: a new one takes the old one's place
                break;
        }

        draft.TakenList.Add(offerIndex);
        if (bonus) draft.BonusPicksLeft--;
        return true;
    }

    /// <summary>
    /// Turncoat's Purse: once per match, moves everything the player has earned with one
    /// faction they hold allegiance with to another faction. Allowed between battles.
    /// </summary>
    public bool ExchangeAllegiance(int player, int fromFaction, int toFaction)
    {
        if (Phase is not (MatchPhase.Draft or MatchPhase.Planning)) return false;
        PlayerState state = _players[player];
        int factions = GameData.Factions.Length;
        if (state.TurncoatUsed || !state.RelicList.Contains("turncoats_purse")) return false;
        if (fromFaction < 0 || fromFaction >= factions || toFaction < 0 || toFaction >= factions || fromFaction == toFaction) return false;
        if (!HasAllegiance(player, fromFaction) || HasAllegiance(player, toFaction)) return false;

        state.Allegiance[toFaction] = Math.Max(state.Allegiance[toFaction], state.Allegiance[fromFaction]);
        state.Allegiance[fromFaction] = 0;
        state.TurncoatUsed = true;
        // A hero follows a faction; one left without its faction leaves.
        if (state.Hero is not null && Array.Find(_data.Offers.Heroes, h => h.Id == state.Hero)!.Faction == GameData.Factions[fromFaction])
            state.Hero = null;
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

        // A finished Kingmaker campaign pays a choice of relics on top of the draft.
        if (player.RelicChoiceOwed > 0 && player.RelicList.Count < _data.Offers.Limits.Relics)
        {
            var relics = _data.Offers.Relics.Where(r => !player.RelicList.Contains(r.Id)).ToList();
            for (int i = 0; i < player.RelicChoiceOwed && relics.Count > 0; i++)
            {
                int pick = _rng.NextInt(relics.Count);
                draft.OfferList.Add(new Offer(OfferKind.Relic, relics[pick].Id, relics[pick].Name, "rare", relics[pick].Effect));
                relics.RemoveAt(pick);
            }
            draft.BonusPicksLeft = 1;
        }
        player.RelicChoiceOwed = 0;
        return draft;
    }

    private sealed record Candidate(Offer Offer, int Rarity, bool OnBuild);

    private void FillDraft(PlayerState player, DraftSet draft)
    {
        var bonus = draft.OfferList.Skip(draft.BonusStart).ToList();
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
        draft.BonusStart = draft.OfferList.Count;
        draft.OfferList.AddRange(bonus);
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

        foreach (string id in _unitPool)
        {
            UnitDef unit = _data.Unit(id);
            string rarity = offers.RecruitRarityByRole[unit.Role];
            int faction = Array.IndexOf(GameData.Factions, unit.Faction);
            bool owned = player.RosterList.Any(s => _data.Units[s.Unit].Id == id);
            bool onBuild = owned || (!unit.Common && player.Allegiance[faction] > 0);
            string ability = unit.Ability is null ? "" : $" {unit.Ability.Text}.";
            string text = $"A squad of {unit.SquadSize}: {unit.Health} health, {unit.Damage} damage{(unit.Area ? " (area)" : "")}, "
                + $"{Words(unit.Range)} range, {Words(unit.Speed)}. {SupplyOf(player.Index, _data.UnitIndex(id))} supply.{ability}";
            pool.Add(new Candidate(new Offer(OfferKind.Recruit, id, unit.Name, rarity, text), RarityIndex(rarity), onBuild));
        }

        // No dead cards: an upgrade is only offered for a unit you own, and never twice.
        foreach (UpgradeDef upgrade in offers.Upgrades)
        {
            if (player.UpgradeList.Contains(upgrade.Id)) continue;
            if (!player.RosterList.Any(s => _data.Units[s.Unit].Id == upgrade.Unit)) continue;
            string text = $"{_data.Unit(upgrade.Unit).Name}: {upgrade.Effect}";
            pool.Add(new Candidate(new Offer(OfferKind.Upgrade, upgrade.Id, upgrade.Name, upgrade.Rarity, text), RarityIndex(upgrade.Rarity), true));
        }

        if (player.DoctrineList.Count < offers.Limits.Doctrines)
            foreach (DoctrineDef doctrine in offers.Doctrines)
            {
                if (player.DoctrineList.Contains(doctrine.Id)) continue;
                // A doctrine that only speaks of goblins is a dead card without any.
                if (doctrine.Id == "green_flood" && !player.RosterList.Any(s => _data.Units[s.Unit].Id.StartsWith("goblin_", StringComparison.Ordinal))) continue;
                // The same goes for doctrines that only help a role you do not field.
                string? needs = doctrine.Id switch
                {
                    "siege_train" => "heavy",
                    "horse_lords" or "chivalry" => "shock",
                    "arrow_storm" or "kings_archers" => "ranged",
                    "sergeants" => "line",
                    _ => null,
                };
                if (doctrine.Id is "siege_train" or "horse_lords" or "arrow_storm" or "kings_archers" or "sergeants"
                    && !player.RosterList.Any(s => _data.Units[s.Unit].Role == needs)) continue;
                bool onBuild = doctrine.Faction is not null
                    && player.Allegiance[Array.IndexOf(GameData.Factions, doctrine.Faction)] > 0;
                string text = doctrine.Faction is null ? doctrine.Effect : $"{doctrine.Effect}. Counts toward the {FactionName(doctrine.Faction)}.";
                pool.Add(new Candidate(
                    new Offer(OfferKind.Doctrine, doctrine.Id, doctrine.Name, doctrine.Rarity, text),
                    RarityIndex(doctrine.Rarity), onBuild));
            }

        if (player.RelicList.Count < offers.Limits.Relics)
            foreach (RelicDef relic in offers.Relics)
            {
                if (player.RelicList.Contains(relic.Id)) continue;
                pool.Add(new Candidate(new Offer(OfferKind.Relic, relic.Id, relic.Name, "rare", relic.Effect), 2, false));
            }

        // A hero rides only with a faction you hold allegiance with, and only from round 4.
        if (Round >= offers.HeroFromRound)
            foreach (HeroDef hero in offers.Heroes)
            {
                if (player.Hero == hero.Id || !HasAllegiance(player.Index, Array.IndexOf(GameData.Factions, hero.Faction))) continue;
                string text = $"A hero joins one banner. {hero.Aura}." + (player.Hero is null ? "" : " Takes the place of your present hero.");
                pool.Add(new Candidate(new Offer(OfferKind.Hero, hero.Id, hero.Name, "rare", text), 2, true));
            }

        return pool;
    }

    private static int RarityIndex(string rarity) => Array.IndexOf(GameData.Rarities, rarity);

    public static string FactionName(string faction) => faction switch
    {
        "crown" => "Crown",
        "grave" => "Grave",
        "horde" => "Horde",
        _ => faction,
    };

    private static string Words(UnitRange range) => range switch
    {
        UnitRange.Melee => "melee",
        UnitRange.Short => "short",
        UnitRange.Long => "long",
        _ => "very long",
    };

    private static string Words(UnitSpeed speed) => speed switch
    {
        UnitSpeed.Slow => "slow",
        UnitSpeed.Medium => "medium speed",
        UnitSpeed.Fast => "fast",
        _ => "very fast",
    };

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
        var carried = new List<string>();

        foreach (string owned in player.UpgradeList)
        {
            if (Array.Find(_data.Offers.Upgrades, u => u.Id == owned)?.Unit != unit.Id) continue;
            carried.Add(owned);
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

        UnitRange range = carried.Contains("boulder_thrower") ? UnitRange.Short : unit.Range;
        UnitSpeed speed = unit.Speed;

        // Doctrines and relics that change what a unit is. Those the battle has to know about
        // ride along with the unit's upgrades, so the battle reads them the same way.
        List<string> doctrines = player.DoctrineList, relics = player.RelicList;
        if (speed == UnitSpeed.Slow && doctrines.Contains("death_march")) speed = UnitSpeed.Medium;
        if (unit.Common && doctrines.Contains("levy_en_masse")) size = size * 3 / 2;
        if (unit.Role == "line" && doctrines.Contains("sergeants")) health = (health * 125 + 50) / 100;
        if (unit.Role == "ranged" && doctrines.Contains("arrow_storm")) carried.Add("arrow_storm");
        if (unit.Common && damage > 0 && relics.Contains("ragged_standard")) damage++;
        if (unit.Role == "heavy" && relics.Contains("heart_of_the_mountain")) health = (health * 130 + 50) / 100;
        if (damage > 0 && range == UnitRange.Melee && relics.Contains("whetstone")) carried.Add("whetstone");
        if (damage > 0 && range != UnitRange.Melee && relics.Contains("fletchers_kit")) carried.Add("fletchers_kit");

        return unit with
        {
            Health = health, SquadSize = size, Damage = damage, Range = range, Speed = speed,
            Upgrades = carried.Count == 0 ? unit.Upgrades : carried.ToArray(),
        };
    }
}
