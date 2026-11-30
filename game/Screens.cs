using System;
using System.Collections.Generic;
using System.Linq;
using Crows.Sim;
using Godot;

namespace Crows.Game;

/// <summary>
/// Before a battle: take missions, decide which squads march under which banner, and set
/// how each banner opens.
/// </summary>
public partial class PlanningScreen : PanelContainer
{
    private static readonly string[] BannerNames = { "Vanguard", "Main body", "Reserve" };
    private static readonly Direction[] AllInDirections = { Direction.Left, Direction.Ahead, Direction.Right };

    public event Action<List<MissionChoice>, DeployPlan>? Confirmed;

    private Match _match = null!;
    private readonly List<(MissionDef Def, CheckBox Box, OptionButton? Direction)> _missionRows = new();
    private readonly List<OptionButton> _squadBanner = new();
    private readonly OptionButton[] _order = new OptionButton[3], _direction = new OptionButton[3], _formation = new OptionButton[3];
    private Label _status = null!;
    private Button _go = null!;

    // Remembered from round to round.
    private readonly HashSet<int> _leftOut = new();
    private readonly int[] _savedOrder = { 0, 0, 0 }, _savedDirection = { 1, 1, 1 }, _savedFormation = { 0, 0, 0 };

    public void Reset()
    {
        _leftOut.Clear();
        Array.Fill(_savedOrder, 0);
        Array.Fill(_savedDirection, 1);
        Array.Fill(_savedFormation, 0);
    }

    public void Open(Match match)
    {
        _match = match;
        Ui.Clear(this);
        _missionRows.Clear();
        _squadBanner.Clear();

        PlayerState player = match.Player(0);
        var page = new VBoxContainer();
        page.AddThemeConstantOverride("separation", 10);
        AddChild(Ui.Margin(page, 22, 16));

        string enemy = string.Join(", ", Enumerable.Range(1, match.PlayerCount - 1).Select(p => $"enemy base {Math.Max(0, match.Player(p).BaseHealth)}"));
        page.AddChild(Ui.Text($"Round {match.Round}", 30));
        page.AddChild(Ui.Text($"Your base {player.BaseHealth}, {enemy}. First to lose their base loses the match.", 16));
        page.AddChild(new HSeparator());

        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 28);
        page.AddChild(columns);

        // ---- Missions ----
        var missions = new VBoxContainer { CustomMinimumSize = new Vector2(520, 0) };
        missions.AddThemeConstantOverride("separation", 6);
        columns.AddChild(missions);
        int free = match.FreeMissionSlots(0);
        missions.AddChild(Ui.Text(free == 1 ? "Take a mission" : $"Take up to {free} missions", 22));
        missions.AddChild(Ui.Wrapped("Missions pay seals, and seals decide how good your next draft is. Winning the battle pays nothing; it only spares your base. Your opponent cannot see what you took.", 14, 500));

        foreach (ActiveMission campaign in player.Missions.Where(m => m.Def.Shape == "campaign"))
            missions.AddChild(Ui.Wrapped($"In progress: {campaign.Def.Name} ({campaign.Progress}/{campaign.Def.Target}). {campaign.Def.Objective}", 15, 500));

        foreach (MissionDef def in match.MissionOffers(0))
        {
            var card = new PanelContainer();
            var box = new VBoxContainer();
            card.AddChild(Ui.Margin(box, 10, 6));
            missions.AddChild(card);

            var check = new CheckBox { Text = def.Name };
            check.AddThemeFontSizeOverride("font_size", 19);
            check.Toggled += _ => Validate();
            box.AddChild(check);
            box.AddChild(Ui.Wrapped(def.Parts is null ? def.Objective : def.Objective + ": " + string.Join("; ", def.Parts), 15, 480));

            string small = Words.Shape(def.Shape);
            if (def.Lock is not null) small += ".  " + Words.Lock(def.Lock);
            Label note = Ui.Wrapped(small, 13, 480);
            note.Modulate = new Color(1, 1, 1, 0.65f);
            box.AddChild(note);

            OptionButton? direction = null;
            if (def.Lock == "all_advance_one_direction")
            {
                direction = new OptionButton();
                foreach (Direction d in AllInDirections) direction.AddItem("Direction: " + Words.Of(d));
                direction.Selected = 1;
                box.AddChild(direction);
            }
            _missionRows.Add((def, check, direction));
        }

        // ---- Army ----
        var army = new VBoxContainer { CustomMinimumSize = new Vector2(520, 0) };
        army.AddThemeConstantOverride("separation", 6);
        columns.AddChild(army);
        army.AddChild(Ui.Text("Your army", 22));
        army.AddChild(Ui.Wrapped("Every squad returns at full strength each round. You command banners, not soldiers: give each squad a banner, then give each banner its opening orders.", 14, 500));

        var squads = new GridContainer { Columns = 2 };
        squads.AddThemeConstantOverride("h_separation", 14);
        army.AddChild(squads);
        for (int i = 0; i < player.Roster.Count; i++)
        {
            RosterSquad squad = player.Roster[i];
            UnitDef unit = match.EffectiveUnit(player, match.Data.Units[squad.Unit]);
            squads.AddChild(Ui.Text($"{unit.Name}   {unit.SquadSize} x {unit.Health} health, {unit.Damage} damage, {unit.Role}   ({unit.Supply} supply)", 15));

            var pick = new OptionButton();
            foreach (string name in BannerNames) pick.AddItem(name);
            pick.AddItem("Left behind");
            pick.Selected = _leftOut.Contains(i) ? 3 : squad.Banner;
            pick.ItemSelected += _ => Validate();
            squads.AddChild(pick);
            _squadBanner.Add(pick);
        }

        army.AddChild(new HSeparator());
        army.AddChild(Ui.Text("Opening orders", 18));
        var openings = new GridContainer { Columns = 4 };
        openings.AddThemeConstantOverride("h_separation", 10);
        army.AddChild(openings);
        for (int b = 0; b < 3; b++)
        {
            openings.AddChild(Ui.Text(BannerNames[b], 15));
            _order[b] = Options(new[] { "Advance", "Hold", "Fall back" }, _savedOrder[b]);
            _direction[b] = Options(new[] { "Left", "Ahead", "Right", "All around" }, _savedDirection[b]);
            _formation[b] = Options(new[] { "Line", "Wedge", "Shield wall", "Loose" }, _savedFormation[b]);
            openings.AddChild(_order[b]);
            openings.AddChild(_direction[b]);
            openings.AddChild(_formation[b]);
        }
        army.AddChild(Ui.Wrapped("Line: wide, the baseline. Wedge: hits and is hit 25% harder in melee. Shield wall: slow and soft-hitting, but takes half damage from missiles. Loose: spread out, weaker in melee.", 13, 500));

        page.AddChild(new HSeparator());
        var foot = new HBoxContainer();
        _status = Ui.Text("", 16);
        _status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _go = Ui.Button("  To battle  ", 22);
        _go.Pressed += Confirm;
        foot.AddChild(_status);
        foot.AddChild(_go);
        page.AddChild(foot);

        Ui.Centre(this);
        Visible = true;
        Validate();
    }

    /// <summary>Starts the battle with whatever is selected. Used by the button and by the self-test.</summary>
    public void Confirm()
    {
        if (!Validate()) return;
        PlayerState player = _match.Player(0);

        var choices = new List<MissionChoice>();
        foreach (var (def, box, direction) in _missionRows)
            if (box.ButtonPressed)
                choices.Add(new MissionChoice(def.Id, direction is null ? Direction.Ahead : AllInDirections[direction.Selected]));

        var banners = new int[player.Roster.Count];
        _leftOut.Clear();
        for (int i = 0; i < banners.Length; i++)
        {
            int selected = _squadBanner[i].Selected;
            banners[i] = selected == 3 ? -1 : selected;
            if (selected == 3) _leftOut.Add(i);
            else player.Roster[i].Banner = selected;
        }

        var plan = new DeployPlan { Banners = banners };
        for (int b = 0; b < 3; b++)
        {
            plan.Orders[b] = (Order)(_savedOrder[b] = _order[b].Selected);
            plan.Directions[b] = OptionDirections[_savedDirection[b] = _direction[b].Selected];
            plan.Formations[b] = (Formation)(_savedFormation[b] = _formation[b].Selected);
        }

        Visible = false;
        Confirmed?.Invoke(choices, plan);
    }

    /// <summary>Ticks the first mission on offer, for the self-test.</summary>
    public void SelectFirstMission()
    {
        if (_missionRows.Count > 0) _missionRows[0].Box.ButtonPressed = true;
    }

    private static readonly Direction[] OptionDirections = { Direction.Left, Direction.Ahead, Direction.Right, Direction.AllAround };

    private bool Validate()
    {
        PlayerState player = _match.Player(0);
        int cap = _match.SupplyCap(0);
        int supply = 0;
        for (int i = 0; i < _squadBanner.Count; i++)
            if (_squadBanner[i].Selected != 3) supply += _match.Data.Units[player.Roster[i].Unit].Supply;

        var taken = _missionRows.Where(r => r.Box.ButtonPressed).Select(r => r.Def).ToList();
        int free = _match.FreeMissionSlots(0);
        int dictating = taken.Count(Match.DictatesOrders) + player.Missions.Count(m => m.Def.Shape == "campaign" && Match.DictatesOrders(m.Def));

        string? problem =
            supply > cap ? $"Too much supply: leave a squad behind." :
            supply == 0 ? "Field at least one squad." :
            taken.Count > free ? $"Too many missions: you have {free} slot{(free == 1 ? "" : "s")}." :
            dictating > 1 ? "Two of those missions each dictate every order. Take one." :
            null;

        _status.Text = $"Supply {supply} of {cap}.   " + (problem ?? (taken.Count == 0 && free > 0 ? "No mission taken: you will draft from two common cards." : ""));
        _status.Modulate = problem is null ? Colors.White : new Color(1, 0.55f, 0.45f);
        _go.Disabled = problem is not null;
        return problem is null;
    }

    private static OptionButton Options(string[] items, int selected)
    {
        var option = new OptionButton();
        foreach (string item in items) option.AddItem(item);
        option.Selected = selected;
        return option;
    }
}

/// <summary>
/// After a battle: what it cost, what the missions paid, and the draft those seals bought.
/// Also the end of the match.
/// </summary>
public partial class AftermathScreen : PanelContainer
{
    public event Action<int>? Picked;
    public event Action? Rerolled;
    public event Action? Continued;
    public event Action? NewMatch;

    public void Open(Match match)
    {
        Ui.Clear(this);
        var page = new VBoxContainer();
        page.AddThemeConstantOverride("separation", 10);
        AddChild(Ui.Margin(page, 22, 16));

        PlayerState player = match.Player(0);
        RoundResult result = match.LastResult(0)!;
        bool finished = match.Phase == MatchPhase.Finished;

        if (finished)
        {
            Label verdict = Ui.Text(match.Winner == 0 ? "Victory" : match.Winner < 0 ? "Nobody is left standing" : "Defeat", 40);
            verdict.AddThemeColorOverride("font_color", match.Winner == 0 ? new Color(0.6f, 0.9f, 0.6f) : new Color(1, 0.55f, 0.45f));
            page.AddChild(verdict);
            page.AddChild(Ui.Text($"The match ended in round {result.Round}.", 18));
        }

        page.AddChild(Ui.Text(result.WonBattle ? $"Round {result.Round}: you won the battle" : $"Round {result.Round}: you lost the battle", finished ? 22 : 30));
        string bases = result.WonBattle
            ? $"Your base is untouched at {player.BaseHealth}."
            : $"Your base took {result.BaseDamage} damage and stands at {Math.Max(0, player.BaseHealth)}.";
        for (int p = 1; p < match.PlayerCount; p++)
        {
            RoundResult? theirs = match.LastResult(p);
            if (theirs is null || theirs.Round != result.Round) continue;
            bases += theirs.BaseDamage > 0
                ? $"  The enemy base took {theirs.BaseDamage} and stands at {Math.Max(0, match.Player(p).BaseHealth)}."
                : $"  The enemy base is untouched at {match.Player(p).BaseHealth}.";
        }
        page.AddChild(Ui.Wrapped(bases, 16, 1000));
        page.AddChild(new HSeparator());

        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 28);
        page.AddChild(columns);
        columns.AddChild(MissionColumn("Your missions", match, result));
        for (int p = 1; p < match.PlayerCount; p++)
        {
            RoundResult? theirs = match.LastResult(p);
            if (theirs is not null && theirs.Round == result.Round)
                columns.AddChild(MissionColumn(match.PlayerCount == 2 ? "Enemy missions, now revealed" : $"Player {p + 1}'s missions", match, theirs));
        }

        DraftSet? draft = match.Draft(0);
        if (!finished && draft is not null)
        {
            page.AddChild(new HSeparator());
            string picks = draft.Picks == 1 ? "pick 1" : $"pick {draft.Picks}";
            page.AddChild(Ui.Text($"Draft: {result.Seals} seal{(result.Seals == 1 ? "" : "s")} buys {picks} of {draft.Offers.Count}", 22));

            var cards = new HBoxContainer();
            cards.AddThemeConstantOverride("separation", 12);
            page.AddChild(cards);
            for (int i = 0; i < draft.Offers.Count; i++)
            {
                int index = i;
                Offer offer = draft.Offers[i];
                bool taken = draft.Taken.Contains(i);

                var card = new PanelContainer { CustomMinimumSize = new Vector2(240, 0) };
                var box = new VBoxContainer();
                card.AddChild(Ui.Margin(box, 10, 8));
                Label kind = Ui.Text($"{offer.Kind}  -  {offer.Rarity}", 13);
                kind.Modulate = offer.Rarity switch
                {
                    "rare" => new Color(1, 0.8f, 0.3f),
                    "uncommon" => new Color(0.6f, 0.8f, 1),
                    _ => new Color(1, 1, 1, 0.65f),
                };
                box.AddChild(kind);
                box.AddChild(Ui.Text(offer.Name, 20));
                box.AddChild(Ui.Wrapped(Describe(match, offer), 14, 220));
                box.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill });
                Button pick = Ui.Button(taken ? "Taken" : "Take");
                pick.Disabled = taken || draft.PicksLeft <= 0;
                pick.Pressed += () => Picked?.Invoke(index);
                box.AddChild(pick);
                cards.AddChild(card);
            }
        }

        page.AddChild(new HSeparator());
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 12);
        page.AddChild(foot);

        if (finished)
        {
            foot.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            Button again = Ui.Button("  New match  ", 22);
            again.Pressed += () => NewMatch?.Invoke();
            foot.AddChild(again);
        }
        else if (draft is not null)
        {
            int rerolls = draft.Rerolls + player.FreeRerolls;
            Button reroll = Ui.Button($"Reroll ({rerolls} left)");
            reroll.Disabled = rerolls == 0 || draft.Taken.Count > 0;
            reroll.Pressed += () => Rerolled?.Invoke();
            foot.AddChild(reroll);

            Label hint = Ui.Text(draft.PicksLeft > 0 ? $"{draft.PicksLeft} pick{(draft.PicksLeft == 1 ? "" : "s")} left." : "", 16);
            hint.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            foot.AddChild(hint);

            Button next = Ui.Button(draft.PicksLeft > 0 ? "  Skip the draft  " : "  Next round  ", 22);
            next.Pressed += () => Continued?.Invoke();
            foot.AddChild(next);
        }

        Ui.Centre(this);
        Visible = true;
    }

    private static Control MissionColumn(string title, Match match, RoundResult result)
    {
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(480, 0) };
        column.AddChild(Ui.Text(title, 20));
        if (result.Missions.Count == 0) column.AddChild(Ui.Text("None taken.", 15));

        foreach (MissionResult mission in result.Missions)
        {
            MissionDef def = Array.Find(match.Data.Missions, m => m.Id == mission.MissionId)!;
            string outcome = mission.Shape switch
            {
                "graded" => mission.Level switch { 3 => "gold", 2 => "silver", 1 => "bronze", _ => "nothing" },
                "all_or_nothing" => mission.Complete ? "done" : "failed",
                "multi_part" => $"{mission.Level} of {def.Parts!.Length} parts",
                _ => mission.Complete ? "complete" : $"{mission.Progress} of {def.Target}",
            };
            column.AddChild(Ui.Wrapped($"{def.Name}: {outcome}, {mission.Seals} seal{(mission.Seals == 1 ? "" : "s")}", 16, 460));
            Label objective = Ui.Wrapped(def.Objective, 13, 460);
            objective.Modulate = new Color(1, 1, 1, 0.6f);
            column.AddChild(objective);
        }
        column.AddChild(Ui.Text($"Seals this round: {result.Seals}", 16));
        return column;
    }

    private static string Describe(Match match, Offer offer)
    {
        if (offer.Kind != OfferKind.Recruit) return offer.Text;
        UnitDef unit = match.EffectiveUnit(match.Player(0), match.Data.Unit(offer.Id));
        int owned = match.Player(0).Roster.Count(s => match.Data.Units[s.Unit].Id == offer.Id);
        return $"A squad of {unit.SquadSize}: {unit.Health} health, {unit.Damage} damage, {unit.Role}, {unit.Range.ToString().ToLower()} range. "
            + $"{unit.Supply} supply. You own {owned}.";
    }
}
