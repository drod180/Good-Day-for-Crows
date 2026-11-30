using System;
using System.Linq;
using Crows.Sim;
using Godot;

namespace Crows.Game;

/// <summary>
/// The battle screen's controls: the state of the match along the top, and one panel per
/// banner down the left side with its order, direction and formation.
/// A button shows what the banner will do from the next command beat.
/// </summary>
public partial class Hud : CanvasLayer
{
    private static readonly string[] BannerNames = { "Vanguard", "Main body", "Reserve" };
    private static readonly Order[] Orders = { Order.Advance, Order.Hold, Order.FallBack };
    private static readonly Direction[] Directions = { Direction.Left, Direction.Ahead, Direction.Right, Direction.AllAround };
    private static readonly Formation[] Formations = { Formation.Line, Formation.Wedge, Formation.ShieldWall, Formation.Loose };
    private static readonly float[] Speeds = { 0, 1, 2, 4 };
    private static readonly string[] SpeedNames = { "Pause", "1x", "2x", "4x" };

    public event Action<int, Order, Direction>? OrderChosen;
    public event Action<int, Formation>? FormationChosen;
    public event Action<float>? SpeedChosen;

    private Control _root = null!;
    private Label _status = null!, _clock = null!, _missions = null!, _flash = null!;
    private ProgressBar _beat = null!;
    private readonly Label[] _bannerTitle = new Label[3];
    private readonly Label[] _bannerNow = new Label[3];
    private readonly Button[,] _orderButtons = new Button[3, 3];
    private readonly Button[,] _directionButtons = new Button[3, 4];
    private readonly Button[,] _formationButtons = new Button[3, 4];
    private readonly Button[] _speedButtons = new Button[4];
    private double _flashLeft;

    public override void _Ready()
    {
        _root = new Control { MouseFilter = Control.MouseFilterEnum.Ignore };
        _root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        AddChild(_root);

        // Top bar.
        var top = new PanelContainer();
        top.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopWide);
        _root.AddChild(top);
        var topRow = new HBoxContainer();
        topRow.AddThemeConstantOverride("separation", 24);
        top.AddChild(Ui.Margin(topRow, 12, 6));

        _status = Ui.Text("", 20);
        topRow.AddChild(_status);
        topRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        var beatBox = new VBoxContainer { CustomMinimumSize = new Vector2(360, 0) };
        _clock = Ui.Text("", 16);
        _clock.HorizontalAlignment = HorizontalAlignment.Center;
        _beat = new ProgressBar { MinValue = 0, MaxValue = Battle.BeatTicks, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 14) };
        beatBox.AddChild(_clock);
        beatBox.AddChild(_beat);
        topRow.AddChild(beatBox);
        topRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        var speedRow = new HBoxContainer();
        for (int i = 0; i < Speeds.Length; i++)
        {
            float speed = Speeds[i];
            var button = new Button { Text = SpeedNames[i], ToggleMode = true, FocusMode = Control.FocusModeEnum.None };
            button.Pressed += () => SpeedChosen?.Invoke(speed);
            speedRow.AddChild(button);
            _speedButtons[i] = button;
        }
        topRow.AddChild(speedRow);

        // Your missions, under the top bar on the left.
        _missions = Ui.Text("", 16);
        _missions.Position = new Vector2(14, 64);
        _missions.AddThemeColorOverride("font_outline_color", Colors.Black);
        _missions.AddThemeConstantOverride("outline_size", 6);
        _root.AddChild(_missions);

        _flash = Ui.Text("", 24);
        _flash.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        _flash.Position += new Vector2(0, 110);
        _flash.GrowHorizontal = Control.GrowDirection.Both;
        _flash.HorizontalAlignment = HorizontalAlignment.Center;
        _flash.AddThemeColorOverride("font_color", new Color(1, 0.8f, 0.4f));
        _flash.AddThemeColorOverride("font_outline_color", Colors.Black);
        _flash.AddThemeConstantOverride("outline_size", 8);
        _root.AddChild(_flash);

        // One panel per banner, stacked in the bottom-left corner so the field stays clear.
        var bottom = new VBoxContainer();
        bottom.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft);
        bottom.GrowVertical = Control.GrowDirection.Begin;
        bottom.Position += new Vector2(10, -10);
        bottom.AddThemeConstantOverride("separation", 8);
        _root.AddChild(bottom);

        for (int b = 0; b < 3; b++)
        {
            int banner = b;
            var panel = new PanelContainer();
            var box = new VBoxContainer();
            panel.AddChild(Ui.Margin(box, 10, 8));
            bottom.AddChild(panel);

            _bannerTitle[b] = Ui.Text(BannerNames[b], 18);
            _bannerNow[b] = Ui.Text("", 14);
            _bannerNow[b].Modulate = new Color(1, 1, 1, 0.75f);
            box.AddChild(_bannerTitle[b]);
            box.AddChild(_bannerNow[b]);

            var orders = new HBoxContainer();
            for (int i = 0; i < Orders.Length; i++)
            {
                Order order = Orders[i];
                _orderButtons[b, i] = Toggle(Words.Of(order), 104);
                _orderButtons[b, i].Pressed += () => OrderChosen?.Invoke(banner, order, Shown(banner).Direction);
                orders.AddChild(_orderButtons[b, i]);
            }
            box.AddChild(orders);

            var directions = new HBoxContainer();
            for (int i = 0; i < Directions.Length; i++)
            {
                Direction direction = Directions[i];
                _directionButtons[b, i] = Toggle(Words.Of(direction), 76);
                _directionButtons[b, i].Pressed += () => OrderChosen?.Invoke(banner, Shown(banner).Order, direction);
                directions.AddChild(_directionButtons[b, i]);
            }
            box.AddChild(directions);

            var formations = new HBoxContainer();
            for (int i = 0; i < Formations.Length; i++)
            {
                Formation formation = Formations[i];
                _formationButtons[b, i] = Toggle(Words.Of(formation), 76);
                _formationButtons[b, i].Pressed += () => FormationChosen?.Invoke(banner, formation);
                formations.AddChild(_formationButtons[b, i]);
            }
            box.AddChild(formations);
        }

        Visible = false;
    }

    private Match? _match;

    /// <summary>What the banner will be doing after the next beat: the queued order if there is one.</summary>
    private (Order Order, Direction Direction, Formation Formation) Shown(int banner)
    {
        BannerState state = _match!.Battle!.Banner(_match.SeatOf(0), banner);
        return (state.HasPending ? state.PendingOrder : state.Order,
                state.HasPending ? state.PendingDirection : state.Direction,
                state.HasPendingFormation ? state.PendingFormation : state.Formation);
    }

    public void SetSpeed(float speed)
    {
        for (int i = 0; i < Speeds.Length; i++) _speedButtons[i].SetPressedNoSignal(Speeds[i] == speed);
    }

    /// <summary>Shows a short message, such as an order a mission forbids.</summary>
    public void Flash(string message)
    {
        _flash.Text = message;
        _flashLeft = 2.5;
    }

    public override void _Process(double delta)
    {
        if (_flashLeft <= 0) return;
        _flashLeft -= delta;
        if (_flashLeft <= 0) _flash.Text = "";
    }

    /// <summary>Brings every label and button up to date with the match. Call once a frame during a battle.</summary>
    public void Refresh(Match match)
    {
        _match = match;
        Battle? battle = match.Battle;
        int seat = match.SeatOf(0);
        if (battle is null || seat < 0) return;

        string sides = string.Join("     ", Enumerable.Range(0, match.PlayerCount).Select(p =>
            (p == 0 ? "You: base " : "Enemy: base ") + Math.Max(0, match.Player(p).BaseHealth)
            + (match.SeatOf(p) >= 0 ? $", {battle.AliveCount(match.SeatOf(p))} soldiers" : "")));
        _status.Text = $"Round {match.Round}     {sides}";

        int seconds = battle.Tick / Battle.TicksPerSecond;
        string ring = battle.Tick < Battle.RingStartTick ? $"crows close in at 0:{Battle.RingStartTick / Battle.TicksPerSecond:00}"
            : battle.Tick < Battle.RingClosedTick ? "the crows are closing"
            : "the field is closed: everyone bleeds";
        _clock.Text = $"{seconds / 60}:{seconds % 60:00}   {ring}   |   orders land in {battle.TicksToNextBeat / (float)Battle.TicksPerSecond:0.0} s";
        _beat.Value = Battle.BeatTicks - battle.TicksToNextBeat;

        var lines = match.Player(0).Missions.Select(m =>
            m.Def.Shape == "campaign" ? $"{m.Def.Name} ({m.Progress}/{m.Def.Target}): {m.Def.Objective}" : $"{m.Def.Name}: {m.Def.Objective}");
        _missions.Text = string.Join("\n", lines);

        var soldiers = new int[3];
        foreach (Unit unit in battle.Units)
            if (unit.Alive && unit.Owner == seat) soldiers[unit.Banner]++;

        for (int b = 0; b < 3; b++)
        {
            BannerState state = battle.Banner(seat, b);
            var shown = Shown(b);
            int squads = battle.SquadsAlive(seat, b);
            _bannerTitle[b].Text = $"{BannerNames[b]}   {squads} squad{(squads == 1 ? "" : "s")}, {soldiers[b]} soldiers";
            bool waiting = state.HasPending || state.HasPendingFormation;
            _bannerNow[b].Text = $"Now: {Words.Of(state.Order)} {Words.Of(state.Direction).ToLower()}, {Words.Of(state.Formation).ToLower()}"
                + (waiting ? "   (new orders on the beat)" : "");

            for (int i = 0; i < Orders.Length; i++) _orderButtons[b, i].SetPressedNoSignal(Orders[i] == shown.Order);
            for (int i = 0; i < Directions.Length; i++) _directionButtons[b, i].SetPressedNoSignal(Directions[i] == shown.Direction);
            for (int i = 0; i < Formations.Length; i++) _formationButtons[b, i].SetPressedNoSignal(Formations[i] == shown.Formation);
        }
    }

    private static Button Toggle(string text, int width) => new()
    {
        Text = text,
        ToggleMode = true,
        FocusMode = Control.FocusModeEnum.None,
        CustomMinimumSize = new Vector2(width, 34),
    };
}

/// <summary>Small helpers for building screens in code.</summary>
public static class Ui
{
    public static Label Text(string text, int size = 18)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", size);
        return label;
    }

    public static Label Wrapped(string text, int size, float width)
    {
        Label label = Text(text, size);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        label.CustomMinimumSize = new Vector2(width, 0);
        return label;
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
        return button;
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
        panel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            BgColor = new Color(0.11f, 0.12f, 0.13f, 0.97f),
            BorderColor = new Color(0.35f, 0.37f, 0.40f),
            BorderWidthLeft = 1, BorderWidthRight = 1, BorderWidthTop = 1, BorderWidthBottom = 1,
            CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6, CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6,
        });
        panel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.Center);
        panel.GrowHorizontal = Control.GrowDirection.Both;
        panel.GrowVertical = Control.GrowDirection.Both;
    }
}
