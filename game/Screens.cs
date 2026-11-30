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
            box.AddChild(Ui.Wrapped($"{(held.Count == 1 ? "Sworn to" : "Split with")} the {Words.Faction(name)}", 16, width));
            box.AddChild(Ui.Faint(Words.FactionRule(name) + (held.Count > 1 ? " At half strength while split." : ""), 13, width));
        }

        if (state.Hero is not null)
        {
            HeroDef hero = HeroOf(match, state.Hero);
            box.AddChild(Ui.Wrapped("Hero: " + hero.Name, 16, width));
            box.AddChild(Ui.Faint(hero.Aura, 13, width));
        }
        foreach (string id in state.Doctrines)
        {
            DoctrineDef doctrine = Array.Find(offers.Doctrines, d => d.Id == id)!;
            box.AddChild(Ui.Wrapped("Doctrine: " + doctrine.Name, 15, width));
            box.AddChild(Ui.Faint(doctrine.Effect, 13, width));
        }
        foreach (string id in state.Relics)
        {
            RelicDef relic = Array.Find(offers.Relics, r => r.Id == id)!;
            box.AddChild(Ui.Wrapped("Relic: " + relic.Name, 15, width));
            box.AddChild(Ui.Faint(relic.Effect, 13, width));
        }
        if (state.Upgrades.Count > 0)
        {
            var names = state.Upgrades.Select(id => Array.Find(offers.Upgrades, u => u.Id == id)!.Name);
            box.AddChild(Ui.Wrapped("Upgrades: " + string.Join(", ", names), 14, width));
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
        _openedRound = match.Round;

        PlayerState player = match.Player(_player);
        _turncoatShown = player.TurncoatUsed;
        var page = new VBoxContainer();
        page.AddThemeConstantOverride("separation", 10);
        AddChild(Ui.Margin(page, 22, 16));
        page.AddChild(Ui.Text($"Round {match.Round}", 30));

        if (player.IsOut)
        {
            page.AddChild(Ui.Text("Your base has fallen. The others are planning their next battle; you will watch it.", 16));
            page.AddChild(Panels.Standings(link, 700));
            _waiting = Ui.Text("", 16);
            _status = Ui.Text("", 16);
            page.AddChild(_waiting);
            _go = Ui.Button("");
            _cover = new Control();
            Ui.Centre(this);
            Visible = true;
            return;
        }

        page.AddChild(Ui.Text(match.IsTeamMatch
            ? "The last team with a base standing wins the match."
            : match.PlayerCount == 2 ? "The first to lose their base loses the match." : "The last base standing wins the match.", 16));
        page.AddChild(new HSeparator());

        // Everything that can be changed sits under a cover that goes up once the player is ready.
        var stack = new MarginContainer();
        page.AddChild(stack);
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 26);
        stack.AddChild(columns);
        _cover = new ColorRect { Color = new Color(0.11f, 0.12f, 0.13f, 0.55f), Visible = false };
        stack.AddChild(_cover);

        // ---- Missions ----
        var missions = new VBoxContainer { CustomMinimumSize = new Vector2(450, 0) };
        missions.AddThemeConstantOverride("separation", 6);
        columns.AddChild(missions);
        int free = match.FreeMissionSlots(_player);
        missions.AddChild(Ui.Text(free == 0 ? "Missions" : free == 1 ? "Take a mission" : $"Take up to {free} missions", 22));
        missions.AddChild(Ui.Faint("Missions pay seals, and seals decide how good your next draft is. Winning the battle pays nothing; it only spares your base. Nobody else sees what you took.", 14, 440));

        var offers = match.MissionOffers(_player);
        foreach (ActiveMission campaign in player.Missions.Where(m => offers.All(o => o.Id != m.Def.Id)))
            missions.AddChild(Ui.Wrapped($"In progress: {campaign.Def.Name} ({campaign.Progress}/{campaign.Def.Target}). {campaign.Def.Objective}", 15, 440));

        foreach (MissionDef def in offers)
        {
            var card = new PanelContainer();
            var box = new VBoxContainer();
            card.AddChild(Ui.Margin(box, 10, 6));
            missions.AddChild(card);

            var check = new CheckBox { Text = def.Name, Disabled = free == 0 };
            check.AddThemeFontSizeOverride("font_size", 19);
            check.Toggled += _ => Validate();
            box.AddChild(check);
            box.AddChild(Ui.Wrapped(def.Parts is null ? def.Objective : def.Objective + ": " + string.Join("; ", def.Parts), 15, 420));

            string small = Words.Shape(def.Shape);
            if (def.Lock is not null) small += ".  " + Words.Lock(def.Lock);
            box.AddChild(Ui.Faint(small, 13, 420));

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
        var army = new VBoxContainer { CustomMinimumSize = new Vector2(600, 0) };
        army.AddThemeConstantOverride("separation", 6);
        columns.AddChild(army);
        army.AddChild(Ui.Text("Your army", 22));
        army.AddChild(Ui.Faint("Every squad returns at full strength each round. You command banners, not soldiers: give each squad a banner, then give each banner its place and its opening orders.", 14, 590));

        var squads = new GridContainer { Columns = 2 };
        squads.AddThemeConstantOverride("h_separation", 14);
        var scroll = new ScrollContainer
        {
            CustomMinimumSize = new Vector2(0, Math.Min(player.Roster.Count, 8) * 36 + 4),
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
        };
        scroll.AddChild(squads);
        army.AddChild(scroll);

        int[] fielded = match.DefaultDeployment(_player).Banners;
        for (int i = 0; i < player.Roster.Count; i++)
        {
            UnitDef unit = match.EffectiveUnit(player, match.Data.Units[player.Roster[i].Unit]);
            Label line = Ui.Text($"{unit.Name}   {unit.SquadSize} x {unit.Health} hp, {unit.Damage} dmg, {unit.Role}   ({match.SupplyOf(_player, player.Roster[i].Unit)} supply)", 15);
            line.CustomMinimumSize = new Vector2(430, 0);
            line.TooltipText = unit.Ability?.Text ?? "";
            line.MouseFilter = MouseFilterEnum.Stop;
            squads.AddChild(line);

            var pick = new OptionButton();
            foreach (string name in BattleView.BannerNames) pick.AddItem(name);
            pick.AddItem("Left behind");
            pick.Selected = fielded[i] < 0 ? 3 : fielded[i];
            pick.ItemSelected += _ => Validate();
            squads.AddChild(pick);
            _squadBanner.Add(pick);
        }

        army.AddChild(new HSeparator());
        army.AddChild(Ui.Text("Places and opening orders", 18));
        var openings = new GridContainer { Columns = 5 };
        openings.AddThemeConstantOverride("h_separation", 8);
        army.AddChild(openings);
        for (int b = 0; b < 3; b++)
        {
            openings.AddChild(Ui.Text(BattleView.BannerNames[b], 15));
            _slot[b] = Ui.Options(SlotNames, _savedSlot[b]);
            _order[b] = Ui.Options(new[] { "Advance", "Hold", "Fall back" }, _savedOrder[b]);
            _direction[b] = Ui.Options(new[] { "Left", "Ahead", "Right", "All around" }, _savedDirection[b]);
            _formation[b] = Ui.Options(new[] { "Line", "Wedge", "Shield wall", "Loose" }, _savedFormation[b]);
            openings.AddChild(_slot[b]);
            openings.AddChild(_order[b]);
            openings.AddChild(_direction[b]);
            openings.AddChild(_formation[b]);
        }
        if (player.Hero is not null)
        {
            var heroRow = new HBoxContainer();
            heroRow.AddChild(Ui.Text(Panels.HeroOf(match, player.Hero).Name + " rides with", 15));
            _heroBanner = Ui.Options(BattleView.BannerNames, _savedHero);
            heroRow.AddChild(_heroBanner);
            army.AddChild(heroRow);
        }
        army.AddChild(Ui.Faint("Line: wide, the baseline. Wedge: hits and is hit 25% harder in melee. Shield wall: slow and soft-hitting, but takes half damage from missiles. Loose: spread out, weaker in melee, safer from blasts.", 13, 590));

        // ---- Warband and standings ----
        var side = new VBoxContainer { CustomMinimumSize = new Vector2(330, 0) };
        side.AddThemeConstantOverride("separation", 10);
        columns.AddChild(side);
        side.AddChild(Panels.Warband(link, 320));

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
            side.AddChild(row);
        }
        side.AddChild(new HSeparator());
        side.AddChild(Panels.Standings(link, 320));

        page.AddChild(new HSeparator());
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 16);
        _status = Ui.Text("", 16);
        _status.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _waiting = Ui.Text("", 16);
        _go = Ui.Button("  Ready  ", 22);
        _go.Pressed += Toggle;
        foot.AddChild(_status);
        foot.AddChild(_waiting);
        foot.AddChild(_go);
        page.AddChild(foot);

        Ui.Centre(this);
        Visible = true;
        Validate();
    }

    /// <summary>Call every frame while planning: keeps the clock and the ready state current.</summary>
    public void Tick()
    {
        if (!Visible) return;
        MatchSession session = _link.Session!;
        if (session.Match.Round != _openedRound) return;
        PlayerState player = _match.Player(_player);
        string clock = _link.TimeLeft > 0 ? Ui.Time(_link.TimeLeft) + "   " : "";
        _waiting.Text = clock + Panels.Waiting(_link);
        if (player.IsOut) return;

        // The purse was spent: the warband changed, so lay the screen out again.
        if (player.TurncoatUsed != _turncoatShown)
        {
            Open(_link);
            return;
        }

        bool ready = session.IsReady(_player);
        _cover.Visible = ready;
        _go.Text = ready ? "  Change plan  " : "  Ready  ";
        if (ready) _go.Disabled = false;

        // Nearly out of time: send the plan as it stands rather than lose it.
        if (!ready && _link.TimeLeft > 0 && _link.TimeLeft < 2.5 && Validate()) Submit(true);
    }

    private void Toggle()
    {
        if (_link.Session!.IsReady(_player)) _link.Send(Command.Ready(_player, false));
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
        for (int i = 0; i < _squadBanner.Count; i++)
            if (_squadBanner[i].Selected != 3) supply += _match.SupplyOf(_player, player.Roster[i].Unit);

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

        _status.Text = $"Supply {supply} of {cap}.   " + (problem ?? (taken.Count == 0 && free > 0 ? "No mission taken: you will draft from the bottom of the ladder." : ""));
        _status.Modulate = problem is null ? Colors.White : new Color(1, 0.55f, 0.45f);
        _go.Disabled = problem is not null;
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

    private GameLink _link = null!;
    private string _signature = "";
    private Label _waiting = null!;
    private int _replace;

    public void Open(GameLink link)
    {
        _link = link;
        _replace = 0;
        Build();
    }

    /// <summary>Call every frame while the screen is up: lays it out again when the draft changes.</summary>
    public void Tick()
    {
        if (!Visible) return;
        if (Signature() != _signature) Build();
        Match match = _link.Session!.Match;
        if (match.Phase == MatchPhase.Draft)
            _waiting.Text = (_link.TimeLeft > 0 ? Ui.Time(_link.TimeLeft) + "   " : "") + Panels.Waiting(_link);
    }

    private string Signature()
    {
        MatchSession session = _link.Session!;
        Match match = session.Match;
        int me = _link.LocalPlayer;
        DraftSet? draft = match.Draft(me);
        string offers = draft is null ? "" : string.Join(",", draft.Offers.Select(o => o.Id)) + "|" + string.Join(",", draft.Taken) + "|" + draft.Rerolls;
        return $"{match.Round}|{match.Phase}|{session.IsReady(me)}|{offers}|{match.Player(me).Roster.Count}|{match.Player(me).FreeRerolls}";
    }

    private void Build()
    {
        _signature = Signature();
        Ui.Clear(this);
        var page = new VBoxContainer();
        page.AddThemeConstantOverride("separation", 8);
        AddChild(Ui.Margin(page, 22, 14));

        GameLink link = _link;
        MatchSession session = link.Session!;
        Match match = session.Match;
        int me = link.LocalPlayer;
        PlayerState player = match.Player(me);
        RoundResult? result = match.LastResult(me);
        bool finished = match.Phase == MatchPhase.Finished;
        bool fought = result is not null && result.Round == match.Round;
        _waiting = Ui.Text("", 16);

        if (finished)
        {
            int winner = match.Winner ?? -1;
            bool won = winner >= 0 && (winner == me || (match.IsTeamMatch && match.Player(winner).Team == player.Team));
            string text = winner < 0 ? "Nobody is left standing"
                : won ? "Victory"
                : $"Defeat: {(match.IsTeamMatch && link.Players[winner].Team > 0 ? "team " + link.Players[winner].Team : link.Players[winner].Name)} wins";
            Label verdict = Ui.Text(text, 40);
            verdict.AddThemeColorOverride("font_color", won ? new Color(0.6f, 0.9f, 0.6f) : new Color(1, 0.55f, 0.45f));
            page.AddChild(verdict);
            page.AddChild(Ui.Text($"The match ended in round {match.Round}.", 18));
        }

        string headline = !fought ? $"Round {match.Round}: you watched"
            : result!.WonBattle ? $"Round {match.Round}: {(match.IsTeamMatch ? "your side" : "you")} won the battle"
            : $"Round {match.Round}: you lost the battle";
        page.AddChild(Ui.Text(headline, finished ? 22 : 28));

        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 28);
        page.AddChild(columns);

        // ---- How the battle went for everyone ----
        var table = new VBoxContainer { CustomMinimumSize = new Vector2(520, 0) };
        table.AddChild(Ui.Text("The battle", 20));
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
            Label label = Ui.Wrapped($"{Ui.PlayerName(link, p)}: {line}", 15, 510);
            label.AddThemeColorOverride("font_color", Ui.PlayerColour(p));
            table.AddChild(label);
        }
        columns.AddChild(table);

        if (fought) columns.AddChild(MissionColumn("Your missions", match, result!));
        if (match.PlayerCount == 2 && match.LastResult(1 - me) is { } enemy && enemy.Round == match.Round)
            columns.AddChild(MissionColumn("Enemy missions, now revealed", match, enemy));

        // ---- The draft ----
        DraftSet? draft = match.Draft(me);
        bool ready = session.IsReady(me);
        bool drafting = !finished && !player.IsOut && draft is not null;
        if (drafting)
        {
            page.AddChild(new HSeparator());
            var head = new HBoxContainer();
            head.AddThemeConstantOverride("separation", 20);
            page.AddChild(head);
            string picks = draft!.Picks == 1 ? "pick 1" : $"pick {draft.Picks}";
            head.AddChild(Ui.Text($"Draft: {draft.Seals} seal{(draft.Seals == 1 ? "" : "s")} buys {picks} of {draft.BonusStart}", 22));

            int supply = player.Roster.Sum(s => match.SupplyOf(me, s.Unit));
            int nextCap = match.SupplyCap(me) + match.Rules.SupplyCapPerRound;
            Label room = Ui.Text($"Your squads total {supply} supply; next round you may field {nextCap}.", 15);
            room.Modulate = new Color(1, 1, 1, 0.7f);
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
        }

        page.AddChild(new HSeparator());
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 12);
        page.AddChild(foot);

        if (finished)
        {
            foot.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            Button leave = Ui.Button("  Back to the menu  ", 22);
            leave.Pressed += () => Left?.Invoke();
            foot.AddChild(leave);
        }
        else if (drafting)
        {
            int rerolls = draft!.Rerolls + player.FreeRerolls;
            Button reroll = Ui.Button($"Reroll ({rerolls} left)");
            reroll.Disabled = rerolls == 0 || draft.Taken.Count > 0 || ready;
            reroll.Pressed += () => link.Send(Command.Reroll(me));
            foot.AddChild(reroll);

            int left = draft.PicksLeft + draft.BonusPicksLeft;
            Label hint = Ui.Text(ready ? "Done." : left > 0 ? $"{left} pick{(left == 1 ? "" : "s")} left." : "", 16);
            foot.AddChild(hint);
            _waiting.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            _waiting.HorizontalAlignment = HorizontalAlignment.Right;
            foot.AddChild(_waiting);

            Button next = Ui.Button(ready ? "  Not done yet  " : left > 0 ? "  Skip the rest  " : "  Done  ", 22);
            next.Pressed += () => link.Send(Command.Ready(me, !ready));
            foot.AddChild(next);
        }
        else
        {
            _waiting.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            foot.AddChild(_waiting);
            foot.AddChild(Ui.Text("You are watching.", 16));
        }

        Ui.Centre(this);
        Visible = true;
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

            var card = new PanelContainer { CustomMinimumSize = new Vector2(width, 0) };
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
            box.AddChild(Ui.Wrapped(offer.Name, 19, width - 20));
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
        column.AddChild(Ui.Text($"Seals this round: {result.Seals}", 16));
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
