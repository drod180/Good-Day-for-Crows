using System;
using System.Linq;
using Crows.Net;
using Crows.Sim;
using Godot;

namespace Crows.Game;

/// <summary>
/// The battle screen's controls, kept to the edges so the field stays clear: the clock and
/// command beat at the top, the round and missions in the top-left corner, and one card per
/// banner along the bottom with its order, direction and formation. Everyone's standing
/// shows while Tab is held. A choice a mission forbids is greyed out.
/// </summary>
public partial class Hud : CanvasLayer
{
    private static readonly Order[] Orders = { Order.Advance, Order.Hold, Order.FallBack };
    private static readonly Direction[] Directions = { Direction.Left, Direction.Ahead, Direction.Right, Direction.AllAround };
    private static readonly Formation[] Formations = { Formation.Line, Formation.Wedge, Formation.ShieldWall, Formation.Loose };

    public event Action<int, Order, Direction>? OrderChosen;
    public event Action<int, Formation>? FormationChosen;

    private Control _root = null!;
    private Label _status = null!, _clock = null!, _ring = null!, _missions = null!, _flash = null!, _watching = null!;
    private ProgressBar _beat = null!;
    private HBoxContainer _banners = null!;
    private PanelContainer _standingsPanel = null!;
    private VBoxContainer _standings = null!;
    private readonly Label[] _bannerCount = new Label[3];
    private readonly Label[] _bannerNow = new Label[3];
    private readonly OptionButton[] _orderPick = new OptionButton[3];
    private readonly OptionButton[] _directionPick = new OptionButton[3];
    private readonly OptionButton[] _formationPick = new OptionButton[3];
    private Label[] _standingLabels = Array.Empty<Label>();
    private double _flashLeft;
    private Match? _match;
    private int _player;

    public override void _Ready()
    {
        _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        // The round and your missions, top left.
        _status = Ui.Outlined("", 18);
        _status.Position = new Vector2(14, 10);
        _root.AddChild(_status);
        _missions = Ui.Outlined("", 15);
        _missions.Position = new Vector2(14, 40);
        // Kept narrow so a long mission wraps instead of running under the clock.
        _missions.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _missions.CustomMinimumSize = new Vector2(580, 0);
        _root.AddChild(_missions);

        // The clock and the command beat, top centre.
        var clockPanel = new PanelContainer();
        clockPanel.AddThemeStyleboxOverride("panel", Look.Box(new Color(0.07f, 0.075f, 0.09f, 0.88f), Look.GoldDim, 1, 5));
        clockPanel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        clockPanel.GrowHorizontal = Control.GrowDirection.Both;
        clockPanel.Position += new Vector2(0, 10);
        var clockBox = new VBoxContainer { CustomMinimumSize = new Vector2(320, 0) };
        clockBox.AddThemeConstantOverride("separation", 2);
        clockPanel.AddChild(Ui.Margin(clockBox, 14, 6));
        _clock = Ui.Text("", 22);
        _clock.HorizontalAlignment = HorizontalAlignment.Center;
        _beat = new ProgressBar { MinValue = 0, MaxValue = Battle.BeatTicks, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 8) };
        _ring = Ui.Text("", 13);
        _ring.HorizontalAlignment = HorizontalAlignment.Center;
        _ring.AddThemeColorOverride("font_color", Look.Faint);
        clockBox.AddChild(_clock);
        clockBox.AddChild(_beat);
        clockBox.AddChild(_ring);
        _root.AddChild(clockPanel);

        // Everyone's standing, top right, while Tab is held.
        Label hint = Ui.Outlined("Tab: standings", 14);
        hint.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        hint.GrowHorizontal = Control.GrowDirection.Begin;
        hint.Position += new Vector2(-96, 16);
        _root.AddChild(hint);
        _standingsPanel = new PanelContainer { Visible = false };
        _standingsPanel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        _standingsPanel.GrowHorizontal = Control.GrowDirection.Begin;
        _standingsPanel.Position += new Vector2(-10, 52);
        _standings = new VBoxContainer();
        _standingsPanel.AddChild(Ui.Margin(_standings, 12, 8));
        _root.AddChild(_standingsPanel);

        _flash = Ui.Outlined("", 24);
        _flash.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        _flash.Position += new Vector2(0, 110);
        _flash.GrowHorizontal = Control.GrowDirection.Both;
        _flash.HorizontalAlignment = HorizontalAlignment.Center;
        _flash.AddThemeColorOverride("font_color", Look.Gold);
        _root.AddChild(_flash);

        _watching = Ui.Outlined("Your base has fallen. You are watching the rest of the match.", 20);
        _watching.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterBottom);
        _watching.GrowHorizontal = Control.GrowDirection.Both;
        _watching.GrowVertical = Control.GrowDirection.Begin;
        _watching.Position += new Vector2(0, -24);
        _root.AddChild(_watching);

        // One card per banner along the bottom.
        _banners = new HBoxContainer();
        _banners.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterBottom);
        _banners.GrowHorizontal = Control.GrowDirection.Both;
        _banners.GrowVertical = Control.GrowDirection.Begin;
        _banners.Position += new Vector2(0, -12);
        _banners.AddThemeConstantOverride("separation", 10);
        _root.AddChild(_banners);

        for (int b = 0; b < 3; b++)
        {
            int banner = b;
            var panel = new PanelContainer();
            StyleBoxFlat frame = Look.Box(new Color(0.08f, 0.085f, 0.10f, 0.90f), Look.Edge, 1, 5);
            frame.BorderWidthTop = 3;
            frame.BorderColor = Look.GoldDim;
            panel.AddThemeStyleboxOverride("panel", frame);
            var box = new VBoxContainer();
            box.AddThemeConstantOverride("separation", 4);
            panel.AddChild(Ui.Margin(box, 12, 8));
            _banners.AddChild(panel);

            var head = new HBoxContainer();
            Label title = Ui.Text(BattleView.BannerNames[b], 20);
            title.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            _bannerCount[b] = Ui.Text("", 14);
            _bannerCount[b].AddThemeColorOverride("font_color", Look.Faint);
            head.AddChild(title);
            head.AddChild(_bannerCount[b]);
            box.AddChild(head);

            var picks = new HBoxContainer();
            picks.AddThemeConstantOverride("separation", 4);
            _orderPick[b] = Pick(Orders.Select(Words.Of), 112);
            _orderPick[b].ItemSelected += index => OrderChosen?.Invoke(banner, Orders[index], Shown(banner).Direction);
            _directionPick[b] = Pick(Directions.Select(Words.Of), 118);
            _directionPick[b].ItemSelected += index => OrderChosen?.Invoke(banner, Shown(banner).Order, Directions[index]);
            _formationPick[b] = Pick(Formations.Select(Words.Of), 124);
            _formationPick[b].ItemSelected += index => FormationChosen?.Invoke(banner, Formations[index]);
            picks.AddChild(_orderPick[b]);
            picks.AddChild(_directionPick[b]);
            picks.AddChild(_formationPick[b]);
            box.AddChild(picks);

            _bannerNow[b] = Ui.Text("", 13);
            _bannerNow[b].AddThemeColorOverride("font_color", Look.Gold);
            box.AddChild(_bannerNow[b]);
        }

        Visible = false;
    }

    /// <summary>What the banner will be doing after the next beat: the queued order if there is one.</summary>
    private (Order Order, Direction Direction, Formation Formation) Shown(int banner)
    {
        BannerState state = _match!.Battle!.Banner(_match.SeatOf(_player), banner);
        return (state.HasPending ? state.PendingOrder : state.Order,
                state.HasPending ? state.PendingDirection : state.Direction,
                state.HasPendingFormation ? state.PendingFormation : state.Formation);
    }

    /// <summary>Shows a short message, such as an order a mission forbids or a player leaving.</summary>
    public void Flash(string message)
    {
        _flash.Text = message;
        _flashLeft = 4;
    }

    public override void _Process(double delta)
    {
        if (_flashLeft <= 0) return;
        _flashLeft -= delta;
        if (_flashLeft <= 0) _flash.Text = "";
    }

    /// <summary>Brings every label and control up to date with the match. Call once a frame during a battle.</summary>
    public void Refresh(GameLink link)
    {
        Match match = link.Session!.Match;
        _match = match;
        _player = link.LocalPlayer;
        Battle? battle = match.Battle;
        if (battle is null) return;
        int seat = match.SeatOf(_player);
        bool fighting = seat >= 0;

        _status.Text = $"Round {match.Round}  ·  Your base {Math.Max(0, match.Player(_player).BaseHealth)}"
            + (fighting ? $"  ·  {battle.AliveCount(seat)} soldiers" : "");

        int seconds = battle.Tick / Battle.TicksPerSecond;
        string ring = battle.Tick < Battle.RingStartTick ? $"crows close in at 0:{Battle.RingStartTick / Battle.TicksPerSecond:00}"
            : battle.Tick < Battle.RingClosedTick ? "the crows are closing"
            : "the field is closed: everyone bleeds";
        _clock.Text = $"{seconds / 60}:{seconds % 60:00}";
        _ring.Text = $"orders land in {battle.TicksToNextBeat / (float)Battle.TicksPerSecond:0.0} s  ·  {ring}";
        _beat.Value = Battle.BeatTicks - battle.TicksToNextBeat;

        _standingsPanel.Visible = Input.IsKeyPressed(Key.Tab);
        if (_standingsPanel.Visible) Standings(link, match, battle);

        var lines = match.Player(_player).Missions.Select(m =>
            m.Def.Shape == "campaign" ? $"{m.Def.Name} ({m.Progress}/{m.Def.Target}): {m.Def.Objective}"
            : m.Def.Parts is not null ? $"{m.Def.Name}: " + string.Join("; ", m.Def.Parts)
            : $"{m.Def.Name}: {m.Def.Objective}").ToList();
        foreach (var (other, shape) in match.SpiedMissions(_player))
            lines.Add($"Spies: {link.Players[other].Name} took {Words.ShapeName(shape)}");
        _missions.Text = string.Join("\n", lines);

        _banners.Visible = fighting;
        _watching.Visible = !fighting;
        if (!fighting) return;

        var soldiers = new int[3];
        foreach (Unit unit in battle.Units)
            if (unit.Alive && unit.Owner == seat) soldiers[unit.Banner]++;

        bool formationLocked = match.Player(_player).Missions.Any(m => m.Def.Lock == "no_formation_change");
        for (int b = 0; b < 3; b++)
        {
            BannerState state = battle.Banner(seat, b);
            var shown = Shown(b);
            int squads = battle.SquadsAlive(seat, b);
            _bannerCount[b].Text = $"{squads} squad{(squads == 1 ? "" : "s")}  ·  {soldiers[b]} soldiers";
            _bannerNow[b].Text = state.HasPending || state.HasPendingFormation ? "New orders land on the beat" : "";

            Set(_orderPick[b], Array.IndexOf(Orders, shown.Order));
            Set(_directionPick[b], Array.IndexOf(Directions, shown.Direction));
            Set(_formationPick[b], Array.IndexOf(Formations, shown.Formation));
            for (int i = 0; i < Orders.Length; i++)
                _orderPick[b].SetItemDisabled(i, !Directions.Any(d => match.OrderAllowed(_player, Orders[i], d)));
            for (int i = 0; i < Directions.Length; i++)
                _directionPick[b].SetItemDisabled(i, !Orders.Any(o => match.OrderAllowed(_player, o, Directions[i])));
            _formationPick[b].Disabled = formationLocked;
        }
    }

    private void Standings(GameLink link, Match match, Battle battle)
    {
        if (_standingLabels.Length != match.PlayerCount)
        {
            Ui.Clear(_standings);
            _standingLabels = new Label[match.PlayerCount];
            for (int p = 0; p < match.PlayerCount; p++)
            {
                _standingLabels[p] = Ui.Text("", 16);
                _standingLabels[p].AddThemeColorOverride("font_color", BattleView.PlayerColours[p % BattleView.PlayerColours.Length].Lightened(0.35f));
                _standings.AddChild(_standingLabels[p]);
            }
        }
        for (int p = 0; p < match.PlayerCount; p++)
        {
            PlayerState state = match.Player(p);
            int seat = match.SeatOf(p);
            string army = state.IsOut ? "out" : seat < 0 ? "" : battle.EliminatedAtTick(seat) >= 0 ? "army lost" : $"{battle.AliveCount(seat)} soldiers";
            _standingLabels[p].Text = $"{Ui.PlayerName(link, p)}   base {Math.Max(0, state.BaseHealth)}   {army}";
            _standingLabels[p].Modulate = state.IsOut ? new Color(1, 1, 1, 0.45f) : Colors.White;
        }
    }

    /// <summary>Moves a list to the match's value, unless the player has it open.</summary>
    private static void Set(OptionButton pick, int index)
    {
        if (index >= 0 && pick.Selected != index && !pick.GetPopup().Visible) pick.Select(index);
    }

    private static OptionButton Pick(System.Collections.Generic.IEnumerable<string> items, int width)
    {
        var pick = new OptionButton { FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(width, 32) };
        foreach (string item in items) pick.AddItem(item);
        return pick;
    }
}

/// <summary>Small helpers for building screens in code.</summary>
public static class Ui
{
    public static Label Text(string text, int size = 18)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", size);
        if (size >= 20) label.AddThemeFontOverride("font", Look.Heading);
        return label;
    }

    /// <summary>Text meant to be read over the battlefield.</summary>
    public static Label Outlined(string text, int size)
    {
        Label label = Text(text, size);
        label.AddThemeColorOverride("font_outline_color", Colors.Black);
        label.AddThemeConstantOverride("outline_size", 6);
        return label;
    }

    public static Label Wrapped(string text, int size, float width)
    {
        Label label = Text(text, size);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.CustomMinimumSize = new Vector2(width, 0);
        return label;
    }

    public static Label Faint(string text, int size, float width)
    {
        Label label = Wrapped(text, size, width);
        label.AddThemeColorOverride("font_color", Look.Faint);
        return label;
    }

    /// <summary>An icon and a line of text side by side.</summary>
    public static HBoxContainer Row(string icon, int iconSize, Color tint, Control text)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 8);
        row.AddChild(Look.Picture(icon, iconSize, tint));
        row.AddChild(text);
        return row;
    }

    /// <summary>A card with a coloured strip along the top, holding a column of things.</summary>
    public static (PanelContainer Card, VBoxContainer Box) Card(Color accent, int padX = 12, int padY = 8)
    {
        var card = new PanelContainer();
        card.AddThemeStyleboxOverride("panel", Look.Card(accent));
        var box = new VBoxContainer();
        card.AddChild(Margin(box, padX, padY));
        return (card, box);
    }

    public static MarginContainer Margin(Control child, int horizontal, int vertical)
    {
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", horizontal);
        margin.AddThemeConstantOverride("margin_right", horizontal);
        margin.AddThemeConstantOverride("margin_top", vertical);
        margin.AddThemeConstantOverride("margin_bottom", vertical);
        margin.AddChild(child);
        return margin;
    }

    public static Button Button(string text, int size = 18)
    {
        var button = new Button { Text = text };
        button.AddThemeFontSizeOverride("font_size", size);
        if (size >= 20) button.AddThemeFontOverride("font", Look.Heading);
        return button;
    }

    public static OptionButton Options(string[] items, int selected)
    {
        var option = new OptionButton();
        foreach (string item in items) option.AddItem(item);
        option.Selected = selected;
        return option;
    }

    /// <summary>Removes a node's children at once, so new ones can be laid out in the same frame.</summary>
    public static void Clear(Node node)
    {
        foreach (Node child in node.GetChildren())
        {
            node.RemoveChild(child);
            child.QueueFree();
        }
    }

    /// <summary>A panel centred on the screen, for the screens between battles.</summary>
    public static void Centre(Control panel)
    {
        panel.AddThemeStyleboxOverride("panel", Look.Screen());
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.Center);
        panel.GrowHorizontal = Control.GrowDirection.Both;
        panel.GrowVertical = Control.GrowDirection.Both;
    }

    /// <summary>A player's name as shown everywhere: "You" marked, team added in a team match.</summary>
    public static string PlayerName(GameLink link, int player)
    {
        PlayerInfo info = link.Players[player];
        string name = info.Name + (player == link.LocalPlayer ? " (you)" : "");
        return info.Team > 0 ? $"{name} [team {info.Team}]" : name;
    }

    public static Color PlayerColour(int player) => BattleView.PlayerColours[player % BattleView.PlayerColours.Length].Lightened(0.35f);

    public static string Time(double seconds) => $"{(int)seconds / 60}:{(int)seconds % 60:00}";
}
