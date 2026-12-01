using System;
using System.Collections.Generic;
using System.Linq;
using Crows.Net;
using Crows.Sim;
using Godot;

namespace Crows.Game;

/// <summary>Pieces shared by the screens between battles.</summary>
public static class Panels
{
    /// <summary>Every player's base, allegiance and hero, one line each.</summary>
    public static Control Standings(GameLink link, float width)
    {
        Match match = link.Session!.Match;
        var box = new VBoxContainer();
        box.AddChild(Ui.Text(match.IsTeamMatch ? "Standings (team match)" : "Standings", 20));
        for (int p = 0; p < match.PlayerCount; p++)
        {
            PlayerState state = match.Player(p);
            string line = $"{Ui.PlayerName(link, p)}: " + (state.IsOut ? $"out in round {state.OutInRound}" : $"base {state.BaseHealth}");
            var held = match.Allegiances(p).Select(f => Words.Faction(GameData.Factions[f])).ToList();
            if (held.Count > 0) line += ", " + string.Join(" and ", held);
            if (state.Hero is not null) line += ", " + HeroOf(match, state.Hero).Name;
            Label label = Ui.Wrapped(line, 15, width);
            label.AddThemeColorOverride("font_color", Ui.PlayerColour(p));
            if (state.IsOut) label.Modulate = new Color(1, 1, 1, 0.5f);
            box.AddChild(label);
        }
        return box;
    }

    /// <summary>What the local player has built so far: allegiances, hero, doctrines, relics, upgrades.</summary>
    public static Control Warband(GameLink link, float width)
    {
        Match match = link.Session!.Match;
        PlayerState state = match.Player(link.LocalPlayer);
        var offers = match.Data.Offers;
        var box = new VBoxContainer();
        box.AddChild(Ui.Text("Your warband", 20));

        var held = match.Allegiances(link.LocalPlayer);
        if (held.Count == 0)
        {
            string points = string.Join(", ", GameData.Factions.Select((f, i) => $"{Words.Faction(f)} {state.AllegiancePoints(i)}"));
            box.AddChild(Ui.Faint($"No allegiance yet. Recruits and doctrines of one faction earn it at {offers.Allegiance.PointsNeeded} points ({points}).", 14, width));
        }
        foreach (int faction in held)
        {
            string name = GameData.Factions[faction];
            Label oath = Ui.Text($"{(held.Count == 1 ? "Sworn to" : "Split with")} the {Words.Faction(name)}", 17);
            oath.AddThemeColorOverride("font_color", Look.Faction(name));
            box.AddChild(Ui.Row(name, 26, Look.Faction(name), oath));
            box.AddChild(Ui.Faint(Words.FactionRule(name) + (held.Count > 1 ? " At half strength while split." : ""), 13, width));
        }

        if (state.Hero is not null)
        {
            HeroDef hero = HeroOf(match, state.Hero);
            box.AddChild(Ui.Row("hero", 22, Look.Gold, Ui.Text(hero.Name, 16)));
            box.AddChild(Ui.Faint(hero.Aura, 13, width));
        }
        foreach (string id in state.Doctrines)
        {
            DoctrineDef doctrine = Array.Find(offers.Doctrines, d => d.Id == id)!;
            box.AddChild(Ui.Row("doctrine", 20, Look.Faction(doctrine.Faction), Ui.Text(doctrine.Name, 15)));
            box.AddChild(Ui.Faint(doctrine.Effect, 13, width));
        }
        foreach (string id in state.Relics)
        {
            RelicDef relic = Array.Find(offers.Relics, r => r.Id == id)!;
            box.AddChild(Ui.Row("relic", 20, Look.Rarity("rare"), Ui.Text(relic.Name, 15)));
            box.AddChild(Ui.Faint(relic.Effect, 13, width));
        }
        if (state.Upgrades.Count > 0)
        {
            var names = state.Upgrades.Select(id => Array.Find(offers.Upgrades, u => u.Id == id)!.Name);
            box.AddChild(Ui.Row("upgrade", 20, Look.Parchment, Ui.Wrapped(string.Join(", ", names), 14, width - 30)));
        }
        return box;
    }

    public static HeroDef HeroOf(Match match, string id) => Array.Find(match.Data.Offers.Heroes, h => h.Id == id)!;

    /// <summary>Who everyone is still waiting for.</summary>
    public static string Waiting(GameLink link)
    {
        MatchSession session = link.Session!;
        var names = Enumerable.Range(0, session.Match.PlayerCount)
            .Where(p => !session.Match.Player(p).IsOut && !session.IsReady(p))
            .Select(p => link.Players[p].Name).ToList();
        return names.Count == 0 ? "" : "Waiting for " + string.Join(", ", names);
    }

    public static string UnitLine(UnitDef unit, int supply) =>
        $"{unit.SquadSize} x {unit.Health} health, {unit.Damage} damage{(unit.Area ? " (area)" : "")}, {unit.Role}, "
        + $"{unit.Range.ToString().ToLower()} range, {unit.Speed.ToString().ToLower()}. {supply} supply.";
}

/// <summary>
/// Before a battle: take missions, decide which squads march under which banner, where each
/// banner forms up, and how it opens. Nothing is sent until the player says they are ready.
/// </summary>
public partial class PlanningScreen : PanelContainer
{
    private static readonly Direction[] AllInDirections = { Direction.Left, Direction.Ahead, Direction.Right };
    private static readonly Direction[] OptionDirections = { Direction.Left, Direction.Ahead, Direction.Right, Direction.AllAround };
    private static readonly string[] SlotNames =
    {
        "Front left", "Front centre", "Front right", "Middle left", "Middle centre", "Middle right", "Rear left", "Rear centre", "Rear right",
    };

    private GameLink _link = null!;
    private Match _match = null!;
    private int _player;
    private readonly List<(MissionDef Def, CheckBox Box, OptionButton? Direction)> _missionRows = new();
    private readonly List<OptionButton> _squadBanner = new();
    private readonly OptionButton[] _order = new OptionButton[3], _direction = new OptionButton[3], _formation = new OptionButton[3], _slot = new OptionButton[3];
    private OptionButton? _heroBanner, _exchangeFrom, _exchangeTo;
    private Label _status = null!, _waiting = null!;
    private Button _go = null!;
    private Control _cover = null!;
    private bool _turncoatShown;
    private int _openedRound = -1;

    // Remembered from round to round.
    private readonly int[] _savedOrder = { 0, 0, 0 }, _savedDirection = { 1, 1, 1 }, _savedFormation = { 0, 0, 0 }, _savedSlot = { 1, 4, 7 };
    private int _savedHero = 1;

    public void Reset()
    {
        Array.Fill(_savedOrder, 0);
        Array.Fill(_savedDirection, 1);
        Array.Fill(_savedFormation, 0);
        _savedSlot[0] = 1; _savedSlot[1] = 4; _savedSlot[2] = 7;
        _savedHero = 1;
        _openedRound = -1;
    }

    // The plan is made one decision at a time: mission, banners, orders. A fourth page shows the warband.
    private static readonly string[] StepNames = { "1  Mission", "2  Banners", "3  Orders", "Warband" };
    private readonly Control[] _pages = new Control[4];
    private readonly Button[] _tabs = new Button[4];
    private readonly Label[] _bannerSquads = new Label[3];
    private Button _back = null!;
    private int _step, _planStep;
    private bool _problem;

    public void Open(GameLink link)
    {
        _link = link;
        _match = link.Session!.Match;
        _player = link.LocalPlayer;
        Match match = _match;
        Ui.Clear(this);
        _missionRows.Clear();
        _squadBanner.Clear();
        _heroBanner = _exchangeFrom = _exchangeTo = null;
        bool again = _openedRound == match.Round;
        _openedRound = match.Round;

        PlayerState player = match.Player(_player);
        _turncoatShown = player.TurncoatUsed;
        var page = new VBoxContainer();
        page.AddThemeConstantOverride("separation", 12);
        AddChild(Ui.Margin(page, 26, 18));

        if (player.IsOut)
        {
            page.AddChild(Ui.Text($"Round {match.Round}", 28));
            page.AddChild(Ui.Text("Your base has fallen. The others are planning their next battle; you will watch it.", 16));
            page.AddChild(Panels.Standings(link, 700));
            _waiting = Ui.Text("", 16);
            _status = Ui.Text("", 16);
            page.AddChild(_waiting);
            _go = Ui.Button("");
            _back = Ui.Button("");
            _cover = new Control();
            Ui.Centre(this);
            Visible = true;
            return;
        }

        // ---- The steps along the top ----
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 26);
        page.AddChild(head);
        Label round = Ui.Text($"Round {match.Round}", 24);
        round.CustomMinimumSize = new Vector2(300, 0);
        head.AddChild(round);
        head.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        for (int i = 0; i < 4; i++)
        {
            int step = i;
            if (i == 3) head.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            Button tab = Look.Link(Ui.Button(StepNames[i], i < 3 ? 22 : 16));
            tab.ToggleMode = true;
            tab.Pressed += () => ShowStep(step);
            head.AddChild(tab);
            _tabs[i] = tab;
        }
        _waiting = Ui.Text("", 16);
        _waiting.CustomMinimumSize = new Vector2(180, 0);
        _waiting.HorizontalAlignment = HorizontalAlignment.Right;
        head.AddChild(_waiting);
        page.AddChild(new HSeparator());

        // Everything that can be changed sits under a cover that goes up once the player is ready.
        var stack = new MarginContainer { CustomMinimumSize = new Vector2(1190, 500) };
        page.AddChild(stack);
        for (int i = 0; i < 4; i++)
        {
            var box = new VBoxContainer { Visible = false };
            box.AddThemeConstantOverride("separation", 8);
            stack.AddChild(box);
            _pages[i] = box;
        }
        _cover = new ColorRect { Color = new Color(0.11f, 0.12f, 0.13f, 0.55f), Visible = false };
        stack.AddChild(_cover);

        // ---- Step 1: missions ----
        Control missions = _pages[0];
        int free = match.FreeMissionSlots(_player);
        missions.AddChild(Ui.Text(free == 0 ? "Your missions" : free == 1 ? "Choose your mission" : $"Choose up to {free} missions", 28));
        missions.AddChild(Ui.Faint("Missions pay seals, and seals buy your next draft. Winning the battle only spares your base. Nobody else sees what you took.", 14, 1150));

        var offers = match.MissionOffers(_player);
        foreach (ActiveMission campaign in player.Missions.Where(m => offers.All(o => o.Id != m.Def.Id)))
            missions.AddChild(Ui.Wrapped($"In progress: {campaign.Def.Name} ({campaign.Progress}/{campaign.Def.Target}). {campaign.Def.Objective}", 15, 1150));

        var cards = new HFlowContainer();
        cards.AddThemeConstantOverride("h_separation", 14);
        cards.AddThemeConstantOverride("v_separation", 14);
        missions.AddChild(cards);
        foreach (MissionDef def in offers)
        {
            var (card, box) = Ui.Card(def.Shape switch
            {
                "all_or_nothing" => Look.Blood,
                "campaign" => Look.Rarity("uncommon"),
                "multi_part" => Look.Good,
                _ => Look.GoldDim,
            }, 14, 12);
            card.CustomMinimumSize = new Vector2(386, 150);
            box.AddThemeConstantOverride("separation", 4);
            cards.AddChild(card);

            var check = new CheckBox { Text = def.Name, Disabled = free == 0 };
            check.AddThemeFontSizeOverride("font_size", 20);
            check.AddThemeFontOverride("font", Look.Heading);
            check.Toggled += _ => Validate();
            box.AddChild(check);
            box.AddChild(Ui.Wrapped(def.Parts is null ? def.Objective : def.Objective + ": " + string.Join("; ", def.Parts), 15, 356));

            string small = Words.Shape(def.Shape);
            if (def.Lock is not null) small += ".  " + Words.Lock(def.Lock);
            box.AddChild(Ui.Faint(small, 13, 356));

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

        // ---- Step 2: which squad marches under which banner ----
        Control army = _pages[1];
        army.AddChild(Ui.Text("Give each squad a banner", 28));
        army.AddChild(Ui.Faint("You command banners, not soldiers. Every squad returns at full strength each round; one left behind costs no supply.", 14, 1150));

        var squads = new GridContainer { Columns = 2 };
        squads.AddThemeConstantOverride("h_separation", 20);
        squads.AddThemeConstantOverride("v_separation", 4);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, Math.Min(player.Roster.Count, 10) * 38 + 4),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        scroll.AddChild(squads);
        army.AddChild(scroll);

        int[] fielded = match.DefaultDeployment(_player).Banners;
        for (int i = 0; i < player.Roster.Count; i++)
        {
            UnitDef unit = match.EffectiveUnit(player, match.Data.Units[player.Roster[i].Unit]);
            Label line = Ui.Text($"{unit.Name}   {unit.SquadSize} x {unit.Health} hp, {unit.Damage} dmg   ({match.SupplyOf(_player, player.Roster[i].Unit)} supply)", 16);
            line.CustomMinimumSize = new Vector2(520, 0);
            HBoxContainer row = Ui.Row(unit.Role, 24, Look.Faction(unit.Faction), line);
            row.TooltipText = $"{Words.Faction(unit.Faction)} {unit.Role}. " + (unit.Ability?.Text ?? "No special ability") + ".";
            row.MouseFilter = MouseFilterEnum.Stop;
            squads.AddChild(row);

            var pick = new OptionButton { CustomMinimumSize = new Vector2(170, 0) };
            foreach (string name in BattleView.BannerNames) pick.AddItem(name);
            pick.AddItem("Left behind");
            pick.Selected = fielded[i] < 0 ? 3 : fielded[i];
            pick.ItemSelected += _ => Validate();
            squads.AddChild(pick);
            _squadBanner.Add(pick);
        }

        // ---- Step 3: where each banner forms up and how it opens ----
        Control orders = _pages[2];
        orders.AddChild(Ui.Text("Place each banner and give it opening orders", 28));
        var bannerRow = new HBoxContainer();
        bannerRow.AddThemeConstantOverride("separation", 14);
        orders.AddChild(bannerRow);
        for (int b = 0; b < 3; b++)
        {
            var (card, box) = Ui.Card(Look.GoldDim, 16, 12);
            card.CustomMinimumSize = new Vector2(386, 0);
            box.AddThemeConstantOverride("separation", 8);
            bannerRow.AddChild(card);
            box.AddChild(Ui.Text(BattleView.BannerNames[b], 22));
            _bannerSquads[b] = Ui.Faint("", 14, 350);
            _bannerSquads[b].CustomMinimumSize = new Vector2(350, 62);
            box.AddChild(_bannerSquads[b]);

            _slot[b] = Ui.Options(SlotNames, _savedSlot[b]);
            _order[b] = Ui.Options(new[] { "Advance", "Hold", "Fall back" }, _savedOrder[b]);
            _direction[b] = Ui.Options(new[] { "Left", "Ahead", "Right", "All around" }, _savedDirection[b]);
            _formation[b] = Ui.Options(new[] { "Line", "Wedge", "Shield wall", "Loose" }, _savedFormation[b]);
            var grid = new GridContainer { Columns = 2 };
            grid.AddThemeConstantOverride("h_separation", 14);
            grid.AddThemeConstantOverride("v_separation", 6);
            box.AddChild(grid);
            foreach (var (label, pick) in new[] { ("Place", _slot[b]), ("Order", _order[b]), ("Direction", _direction[b]), ("Formation", _formation[b]) })
            {
                Label name = Ui.Text(label, 15);
                name.AddThemeColorOverride("font_color", Look.Faint);
                name.CustomMinimumSize = new Vector2(90, 0);
                pick.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                grid.AddChild(name);
                grid.AddChild(pick);
            }
        }
        if (player.Hero is not null)
        {
            var heroRow = new HBoxContainer();
            heroRow.AddThemeConstantOverride("separation", 10);
            heroRow.AddChild(Ui.Text(Panels.HeroOf(match, player.Hero).Name + " rides with", 16));
            _heroBanner = Ui.Options(BattleView.BannerNames, _savedHero);
            heroRow.AddChild(_heroBanner);
            orders.AddChild(heroRow);
        }
        orders.AddChild(Ui.Faint("Line: wide, the baseline. Wedge: hits and is hit 25% harder in melee. Shield wall: slow and soft-hitting, but takes half damage from missiles. Loose: spread out, weaker in melee, safer from blasts.", 13, 1180));

        // ---- Warband and standings, off to the side ----
        var both = new HBoxContainer();
        both.AddThemeConstantOverride("separation", 50);
        _pages[3].AddChild(both);
        var mine = new VBoxContainer { CustomMinimumSize = new Vector2(560, 0) };
        mine.AddThemeConstantOverride("separation", 10);
        both.AddChild(mine);
        mine.AddChild(Panels.Warband(link, 550));

        var held = match.Allegiances(_player);
        if (player.Relics.Contains("turncoats_purse") && !player.TurncoatUsed && held.Count > 0)
        {
            var others = Enumerable.Range(0, GameData.Factions.Length).Where(f => !held.Contains(f)).ToArray();
            var row = new HBoxContainer();
            _exchangeFrom = Ui.Options(held.Select(f => Words.Faction(GameData.Factions[f])).ToArray(), 0);
            _exchangeTo = Ui.Options(others.Select(f => Words.Faction(GameData.Factions[f])).ToArray(), 0);
            Button exchange = Ui.Button("Exchange", 15);
            exchange.Pressed += () => link.Send(Command.Exchange(_player, held[_exchangeFrom.Selected], others[_exchangeTo.Selected]));
            row.AddChild(Ui.Text("Purse:", 15));
            row.AddChild(_exchangeFrom);
            row.AddChild(Ui.Text("for", 15));
            row.AddChild(_exchangeTo);
            row.AddChild(exchange);
            mine.AddChild(row);
        }
        both.AddChild(Panels.Standings(link, 550));

        // ---- Along the bottom: what is wrong, and the one button that moves on ----
        page.AddChild(new HSeparator());
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 12);
        _status = Ui.Text("", 16);
        _status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _back = Ui.Button("Back", 18);
        _back.Pressed += () => ShowStep(_step - 1);
        _go = Look.Primary(Ui.Button("Next", 20));
        _go.CustomMinimumSize = new Vector2(200, 0);
        _go.Pressed += Toggle;
        foot.AddChild(_status);
        foot.AddChild(_back);
        foot.AddChild(_go);
        page.AddChild(foot);

        Ui.Centre(this);
        Visible = true;
        ShowStep(again ? _step : 0);
    }

    /// <summary>Turns to one step of the plan: 0 mission, 1 banners, 2 orders, 3 the warband.</summary>
    public void ShowStep(int step)
    {
        if (_match.Player(_player).IsOut) return;
        _step = Math.Clamp(step, 0, 3);
        if (_step < 3) _planStep = _step;
        for (int i = 0; i < 4; i++)
        {
            _pages[i].Visible = i == _step;
            _tabs[i].SetPressedNoSignal(i == _step);
        }
        Validate();
    }

    /// <summary>Call every frame while planning: keeps the clock and the ready state current.</summary>
    public void Tick()
    {
        if (!Visible) return;
        MatchSession session = _link.Session!;
        if (session.Match.Round != _openedRound) return;
        PlayerState player = _match.Player(_player);
        string waiting = Panels.Waiting(_link);
        _waiting.Text = _link.TimeLeft > 0 ? Ui.Time(_link.TimeLeft) : "";
        _waiting.TooltipText = waiting;
        if (player.IsOut)
        {
            _waiting.Text = (_link.TimeLeft > 0 ? Ui.Time(_link.TimeLeft) + "   " : "") + waiting;
            return;
        }

        // The purse was spent: the warband changed, so lay the screen out again.
        if (player.TurncoatUsed != _turncoatShown)
        {
            Open(_link);
            return;
        }

        bool ready = session.IsReady(_player);
        _cover.Visible = ready;
        Foot(ready);
        if (ready && waiting != "") _status.Text = waiting;

        // Nearly out of time: send the plan as it stands rather than lose it.
        if (!ready && _link.TimeLeft > 0 && _link.TimeLeft < 2.5 && Validate()) Submit(true);
    }

    /// <summary>The bottom row's two buttons follow the step and whether the plan is sent.</summary>
    private void Foot(bool ready)
    {
        _go.Text = ready ? "Change plan" : _step == 3 ? "Back to the plan" : _step < 2 ? "Next" : "Ready";
        _go.Disabled = !ready && _step == 2 && _problem;
        _back.Visible = !ready && _step is 1 or 2;
    }

    private void Toggle()
    {
        if (_link.Session!.IsReady(_player))
        {
            _link.Send(Command.Ready(_player, false));
            Validate();
        }
        else if (_step == 3) ShowStep(_planStep);
        else if (_step < 2) ShowStep(_step + 1);
        else Confirm();
    }

    /// <summary>Sends the plan and declares ready. Used by the button and by the self-test.</summary>
    public void Confirm()
    {
        if (_match.Player(_player).IsOut || !Validate()) return;
        Submit(true);
    }

    private void Submit(bool ready)
    {
        PlayerState player = _match.Player(_player);
        var choices = new List<MissionChoice>();
        foreach (var (def, box, direction) in _missionRows)
            if (box.ButtonPressed)
                choices.Add(new MissionChoice(def.Id, direction is null ? Direction.Ahead : AllInDirections[direction.Selected]));

        var banners = new int[player.Roster.Count];
        for (int i = 0; i < banners.Length; i++) banners[i] = _squadBanner[i].Selected == 3 ? -1 : _squadBanner[i].Selected;

        var plan = new DeployPlan { Banners = banners, HeroBanner = _heroBanner is null ? 1 : (_savedHero = _heroBanner.Selected) };
        for (int b = 0; b < 3; b++)
        {
            plan.Orders[b] = (Order)(_savedOrder[b] = _order[b].Selected);
            plan.Directions[b] = OptionDirections[_savedDirection[b] = _direction[b].Selected];
            plan.Formations[b] = (Formation)(_savedFormation[b] = _formation[b].Selected);
            plan.Slots[b] = _savedSlot[b] = _slot[b].Selected;
        }

        _link.Send(Command.Missions(_player, choices));
        _link.Send(Command.Deploy(_player, plan));
        if (ready) _link.Send(Command.Ready(_player));
    }

    /// <summary>Ticks the first mission on offer, for the self-test.</summary>
    public void SelectFirstMission()
    {
        if (_missionRows.Count > 0 && !_missionRows[0].Box.Disabled) _missionRows[0].Box.ButtonPressed = true;
    }

    private bool Validate()
    {
        PlayerState player = _match.Player(_player);
        int cap = _match.SupplyCap(_player);
        int supply = 0;
        var under = new List<string>[] { new(), new(), new() };
        for (int i = 0; i < _squadBanner.Count; i++)
        {
            if (_squadBanner[i].Selected == 3) continue;
            supply += _match.SupplyOf(_player, player.Roster[i].Unit);
            under[_squadBanner[i].Selected].Add(_match.Data.Units[player.Roster[i].Unit].Name);
        }
        for (int b = 0; b < 3; b++)
            _bannerSquads[b].Text = under[b].Count == 0 ? "No squads: this banner stays home."
                : string.Join(", ", under[b].GroupBy(n => n).Select(g => g.Count() > 1 ? $"{g.Count()} x {g.Key}" : g.Key));

        var taken = _missionRows.Where(r => r.Box.ButtonPressed).Select(r => r.Def).ToList();
        int free = _match.FreeMissionSlots(_player);
        var offers = _match.MissionOffers(_player);
        int dictating = taken.Count(Match.DictatesOrders)
            + player.Missions.Count(m => offers.All(o => o.Id != m.Def.Id) && Match.DictatesOrders(m.Def));

        string? problem =
            supply > cap ? "Too much supply: leave a squad behind." :
            supply == 0 ? "Field at least one squad." :
            taken.Count > free ? $"Too many missions: you have {free} slot{(free == 1 ? "" : "s")}." :
            dictating > 1 ? "Two of those missions each dictate every order. Take one." :
            null;

        int rallied = _match.RallySupply(_player);
        _status.Text = $"Supply {supply} of {cap}{(rallied > 0 ? $" ({rallied} rallied to your battered base)" : "")}.   " + (problem ?? (taken.Count == 0 && free > 0 ? "No mission taken: you will draft from the bottom of the ladder." : ""));
        _status.Modulate = problem is null ? Colors.White : Look.Blood;
        _problem = problem is not null;
        Foot(_link.Session!.IsReady(_player));
        return problem is null;
    }
}

/// <summary>
/// After a battle: what it cost everyone, what the missions paid, and the draft those seals
/// bought. Also the end of the match.
/// </summary>
public partial class AftermathScreen : PanelContainer
{
    public event Action? Left;
    public event Action? Again;

    private GameLink _link = null!;
    private string _signature = "";
    private Label _waiting = null!;
    private int _replace, _step;
    private bool _everyone;

    public void Open(GameLink link)
    {
        _link = link;
        _replace = 0;
        _step = 0;
        _everyone = false;
        Build();
    }

    /// <summary>Turns from the reckoning to the draft, as its button does.</summary>
    public void ShowDraft()
    {
        _step = 1;
        Build();
    }

    /// <summary>Call every frame while the screen is up: lays it out again when anything on it changes.</summary>
    public void Tick()
    {
        if (!Visible) return;
        if (Signature() != _signature) Build();
        Match match = _link.Session!.Match;
        if (match.Phase == MatchPhase.Draft)
            _waiting.Text = (_link.TimeLeft > 0 ? Ui.Time(_link.TimeLeft) + "   " : "") + (_step == 1 ? Panels.Waiting(_link) : "");
    }

    private string Signature()
    {
        MatchSession session = _link.Session!;
        Match match = session.Match;
        int me = _link.LocalPlayer;
        DraftSet? draft = match.Draft(me);
        string offers = draft is null ? "" : string.Join(",", draft.Offers.Select(o => o.Id)) + "|" + string.Join(",", draft.Taken) + "|" + draft.Rerolls;
        return $"{match.Round}|{match.Phase}|{session.IsReady(me)}|{offers}|{match.Player(me).Roster.Count}|{match.Player(me).FreeRerolls}|{_step}|{_everyone}";
    }

    private void Build()
    {
        _signature = Signature();
        Ui.Clear(this);
        var page = new VBoxContainer();
        page.AddThemeConstantOverride("separation", 10);
        AddChild(Ui.Margin(page, 30, 20));

        Match match = _link.Session!.Match;
        PlayerState player = match.Player(_link.LocalPlayer);
        _waiting = Ui.Text("", 16);
        bool drafting = match.Phase != MatchPhase.Finished && !player.IsOut && match.Draft(_link.LocalPlayer) is not null;

        if (match.Phase == MatchPhase.Finished) End(page, match);
        else if (_step == 1 && drafting) DraftStep(page, match);
        else Reckoning(page, match, drafting);

        Ui.Centre(this);
        Visible = true;
    }

    // ---- Step 1: what the battle cost you and what your missions paid ----
    private void Reckoning(VBoxContainer page, Match match, bool drafting)
    {
        GameLink link = _link;
        int me = link.LocalPlayer;
        PlayerState player = match.Player(me);
        RoundResult? result = match.LastResult(me);
        bool fought = result is not null && result.Round == match.Round;
        page.CustomMinimumSize = new Vector2(640, 0);

        Label round = Ui.Text($"Round {match.Round}", 16);
        round.AddThemeColorOverride("font_color", Look.Faint);
        page.AddChild(round);
        Label headline = Ui.Text(!fought ? "You watched this one"
            : result!.WonBattle ? (match.IsTeamMatch ? "Your side won the battle" : "You won the battle")
            : "You lost the battle", 40);
        if (fought) headline.AddThemeColorOverride("font_color", result!.WonBattle ? Look.Good : Look.Blood);
        page.AddChild(headline);
        if (fought)
        {
            page.AddChild(Ui.Text(result!.BaseDamage > 0
                ? $"Your base took {result.BaseDamage} and stands at {Math.Max(0, player.BaseHealth)}."
                : $"Your base is untouched at {player.BaseHealth}.", 18));
            page.AddChild(new HSeparator());
            page.AddChild(MissionColumn("Your missions", match, result));
        }

        Button more = Look.Link(Ui.Button(_everyone ? "Hide everyone's results" : "Everyone's results", 16));
        more.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        more.Pressed += () => _everyone = !_everyone;
        page.AddChild(more);
        if (_everyone)
        {
            page.AddChild(Table(match));
            if (match.PlayerCount == 2 && match.LastResult(1 - me) is { } enemy && enemy.Round == match.Round)
                page.AddChild(MissionColumn("Enemy missions, now revealed", match, enemy));
        }

        page.AddChild(new HSeparator());
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 12);
        page.AddChild(foot);
        _waiting.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        foot.AddChild(_waiting);
        if (drafting)
        {
            Button next = Look.Primary(Ui.Button("To the draft", 20));
            next.CustomMinimumSize = new Vector2(200, 0);
            next.Pressed += () => _step = 1;
            foot.AddChild(next);
        }
        else foot.AddChild(Ui.Text("You are watching.", 16));
    }

    /// <summary>How the battle went for everyone, one line each.</summary>
    private Control Table(Match match)
    {
        var table = new VBoxContainer();
        for (int p = 0; p < match.PlayerCount; p++)
        {
            RoundResult? theirs = match.LastResult(p);
            PlayerState state = match.Player(p);
            string line;
            if (theirs is null || theirs.Round != match.Round) line = state.IsOut ? "out" : "did not fight";
            else
            {
                line = theirs.WonBattle ? "won" : "lost";
                line += theirs.BaseDamage > 0 ? $", base took {theirs.BaseDamage} and stands at {Math.Max(0, state.BaseHealth)}" : $", base untouched at {state.BaseHealth}";
                line += $", {theirs.Seals} seal{(theirs.Seals == 1 ? "" : "s")}";
                if (state.IsOut) line += ". Out of the match";
            }
            Label label = Ui.Wrapped($"{Ui.PlayerName(_link, p)}: {line}", 15, 620);
            label.AddThemeColorOverride("font_color", Ui.PlayerColour(p));
            table.AddChild(label);
        }
        return table;
    }

    // ---- Step 2: the draft those seals bought ----
    private void DraftStep(VBoxContainer page, Match match)
    {
        GameLink link = _link;
        MatchSession session = link.Session!;
        int me = link.LocalPlayer;
        PlayerState player = match.Player(me);
        DraftSet draft = match.Draft(me)!;
        bool ready = session.IsReady(me);

        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 20);
        page.AddChild(head);
        string picks = draft.Picks == 1 ? "pick 1" : $"pick {draft.Picks}";
        head.AddChild(Ui.Text($"Draft: {draft.Seals} seal{(draft.Seals == 1 ? "" : "s")} buys {picks} of {draft.BonusStart}", 26));

        int supply = player.Roster.Sum(s => match.SupplyOf(me, s.Unit));
        int nextCap = match.SupplyCap(me) + match.Rules.SupplyCapPerRound;
        Label room = Ui.Text($"Your squads total {supply} supply; next round you may field {nextCap}.", 15);
        room.AddThemeColorOverride("font_color", Look.Faint);
        room.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        head.AddChild(room);

        // A recruit may take the place of a common squad instead of adding to the army.
        var commons = Enumerable.Range(0, player.Roster.Count).Where(i => match.Data.Units[player.Roster[i].Unit].Common).ToList();
        if (commons.Count > 0)
        {
            var items = new List<string> { "Recruits join the army" };
            items.AddRange(commons.Select(i => "Recruits replace: " + match.Data.Units[player.Roster[i].Unit].Name));
            OptionButton replace = Ui.Options(items.ToArray(), Math.Min(_replace, commons.Count));
            replace.ItemSelected += index => _replace = (int)index;
            replace.Disabled = ready;
            head.AddChild(replace);
        }

        page.AddChild(Cards(match, draft, 0, draft.BonusStart, draft.PicksLeft, ready, commons));
        if (draft.Offers.Count > draft.BonusStart)
        {
            page.AddChild(Ui.Text($"The Kingmaker's reward: choose {Math.Max(1, draft.BonusPicksLeft)}", 20));
            page.AddChild(Cards(match, draft, draft.BonusStart, draft.Offers.Count, draft.BonusPicksLeft, ready, commons));
        }

        page.AddChild(new HSeparator());
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 12);
        page.AddChild(foot);

        Button back = Look.Link(Ui.Button("Results", 16));
        back.Pressed += () => _step = 0;
        foot.AddChild(back);

        int rerolls = draft.Rerolls + player.FreeRerolls;
        Button reroll = Ui.Button($"Reroll ({rerolls} left)");
        reroll.Disabled = rerolls == 0 || draft.Taken.Count > 0 || ready;
        reroll.Pressed += () => link.Send(Command.Reroll(me));
        foot.AddChild(reroll);

        int left = draft.PicksLeft + draft.BonusPicksLeft;
        foot.AddChild(Ui.Text(ready ? "Done." : left > 0 ? $"{left} pick{(left == 1 ? "" : "s")} left." : "", 16));
        _waiting.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _waiting.HorizontalAlignment = HorizontalAlignment.Right;
        foot.AddChild(_waiting);

        Button next = Ui.Button(ready ? "Not done yet" : left > 0 ? "Skip the rest" : "Done", 20);
        if (!ready && left == 0) Look.Primary(next);
        next.CustomMinimumSize = new Vector2(180, 0);
        next.Pressed += () => link.Send(Command.Ready(me, !ready));
        foot.AddChild(next);
    }

    // ---- The end of the match: the verdict and the final table ----
    private void End(VBoxContainer page, Match match)
    {
        GameLink link = _link;
        int me = link.LocalPlayer;
        PlayerState player = match.Player(me);
        page.CustomMinimumSize = new Vector2(620, 0);

        int winner = match.Winner ?? -1;
        bool won = winner >= 0 && (winner == me || (match.IsTeamMatch && match.Player(winner).Team == player.Team));
        Label verdict = Ui.Text(winner < 0 ? "Nobody is left standing" : won ? "Victory" : "Defeat", 48);
        verdict.HorizontalAlignment = HorizontalAlignment.Center;
        verdict.AddThemeColorOverride("font_color", won ? Look.Good : Look.Blood);
        page.AddChild(verdict);
        string who = winner < 0 ? "" : match.IsTeamMatch && link.Players[winner].Team > 0 ? $"Team {link.Players[winner].Team} wins. " : won ? "" : $"{link.Players[winner].Name} wins. ";
        Label ended = Ui.Text($"{who}The match ended in round {match.Round}.", 16);
        ended.HorizontalAlignment = HorizontalAlignment.Center;
        ended.AddThemeColorOverride("font_color", Look.Faint);
        page.AddChild(ended);
        page.AddChild(new HSeparator());

        var order = Enumerable.Range(0, match.PlayerCount)
            .OrderBy(p => match.Player(p).IsOut ? 1 : 0)
            .ThenByDescending(p => match.Player(p).IsOut ? match.Player(p).OutInRound : match.Player(p).BaseHealth)
            .ToList();
        for (int rank = 0; rank < order.Count; rank++)
        {
            int p = order[rank];
            PlayerState state = match.Player(p);
            var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, 34) };
            row.AddThemeConstantOverride("separation", 14);
            Label place = Ui.Text((rank + 1).ToString(), 18);
            place.CustomMinimumSize = new Vector2(26, 0);
            place.AddThemeColorOverride("font_color", Look.Faint);
            Label name = Ui.Text(Ui.PlayerName(link, p), 18);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            name.AddThemeColorOverride("font_color", Ui.PlayerColour(p));
            Label fate = Ui.Text(state.IsOut ? $"fell in round {state.OutInRound}" : $"base {Math.Max(0, state.BaseHealth)}", 16);
            if (state.IsOut) fate.AddThemeColorOverride("font_color", Look.Faint);
            row.AddChild(place);
            row.AddChild(name);
            row.AddChild(fate);
            page.AddChild(row);
        }

        page.AddChild(new HSeparator());
        var foot = new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center };
        foot.AddThemeConstantOverride("separation", 12);
        page.AddChild(foot);
        Button leave = Ui.Button("Back to the menu", 20);
        leave.Pressed += () => Left?.Invoke();
        foot.AddChild(leave);
        if (link is GameHost { Port: 0 })
        {
            Button again = Look.Primary(Ui.Button("Play again", 20));
            again.Pressed += () => Again?.Invoke();
            foot.AddChild(again);
        }
        else Look.Primary(leave);
    }

    private Control Cards(Match match, DraftSet draft, int from, int to, int picksLeft, bool ready, List<int> commons)
    {
        int me = _link.LocalPlayer;
        PlayerState player = match.Player(me);
        OfferLimits limits = match.Data.Offers.Limits;
        var cards = new HBoxContainer();
        cards.AddThemeConstantOverride("separation", 10);
        int width = Math.Clamp(1480 / Math.Max(1, to - from) - 10, 170, 250);

        for (int i = from; i < to; i++)
        {
            int index = i;
            Offer offer = draft.Offers[i];
            bool taken = draft.Taken.Contains(i);

            var (card, box) = Ui.Card(Look.Rarity(offer.Rarity), 12, 10);
            card.CustomMinimumSize = new Vector2(width, 190);
            if (taken) card.Modulate = new Color(1, 1, 1, 0.5f);
            string? faction = FactionOf(match, offer);
            string icon = offer.Kind == OfferKind.Recruit ? match.Data.Unit(offer.Id).Role : Look.OfferIcon(offer.Kind);
            Label kind = Ui.Text($"{offer.Kind}, {offer.Rarity}".ToUpper(), 11);
            kind.AddThemeColorOverride("font_color", Look.Rarity(offer.Rarity));
            kind.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            var head = new HBoxContainer();
            head.AddChild(kind);
            if (faction is not null) head.AddChild(Look.Picture(faction, 20, Look.Faction(faction)));
            box.AddChild(head);
            Label name = Ui.Wrapped(offer.Name, 20, width - 70);
            box.AddChild(Ui.Row(icon, 34, Look.Faction(faction), name));
            box.AddChild(Ui.Wrapped(Describe(match, offer), 13, width - 20));
            box.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill });

            string? blocked =
                offer.Kind == OfferKind.Doctrine && player.Doctrines.Count >= limits.Doctrines ? $"You hold {limits.Doctrines} doctrines" :
                offer.Kind == OfferKind.Relic && player.Relics.Count >= limits.Relics ? $"You hold {limits.Relics} relics" :
                null;
            bool swap = offer.Kind == OfferKind.Recruit && _replace > 0 && _replace <= commons.Count;
            Button pick = Ui.Button(taken ? "Taken" : blocked ?? (swap ? "Take, replacing" : offer.Kind == OfferKind.Hero && player.Hero is not null ? "Take, replacing your hero" : "Take"), 15);
            pick.Disabled = taken || picksLeft <= 0 || ready || blocked is not null;
            pick.Pressed += () => _link.Send(Command.Pick(me, index, swap ? commons[_replace - 1] : -1));
            box.AddChild(pick);
            cards.AddChild(card);
        }
        return cards;
    }

    private static string? FactionOf(Match match, Offer offer) => offer.Kind switch
    {
        OfferKind.Recruit => match.Data.Unit(offer.Id).Faction,
        OfferKind.Doctrine => Array.Find(match.Data.Offers.Doctrines, d => d.Id == offer.Id)?.Faction,
        OfferKind.Hero => Array.Find(match.Data.Offers.Heroes, h => h.Id == offer.Id)?.Faction,
        OfferKind.Upgrade => match.Data.Unit(Array.Find(match.Data.Offers.Upgrades, u => u.Id == offer.Id)!.Unit).Faction,
        _ => null,
    };

    private static Control MissionColumn(string title, Match match, RoundResult result)
    {
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(420, 0) };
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
            column.AddChild(Ui.Wrapped($"{def.Name}: {outcome}, {mission.Seals} seal{(mission.Seals == 1 ? "" : "s")}", 16, 410));
            column.AddChild(Ui.Faint(def.Objective, 13, 410));
        }
        Label seals = Ui.Text($"{result.Seals} seal{(result.Seals == 1 ? "" : "s")} this round", 17);
        seals.AddThemeColorOverride("font_color", Look.Gold);
        column.AddChild(Ui.Row("seal", 26, Look.Gold, seals));
        return column;
    }

    private string Describe(Match match, Offer offer)
    {
        if (offer.Kind != OfferKind.Recruit) return offer.Text;
        int me = _link.LocalPlayer;
        int index = match.Data.UnitIndex(offer.Id);
        UnitDef unit = match.EffectiveUnit(match.Player(me), match.Data.Units[index]);
        int owned = match.Player(me).Roster.Count(s => s.Unit == index);
        string text = $"{Words.Faction(unit.Faction)}. " + Panels.UnitLine(unit, match.SupplyOf(me, index));
        if (unit.Ability is not null) text += " " + unit.Ability.Text + ".";
        return text + $" You own {owned}.";
    }
}
