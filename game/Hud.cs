using System;
using System.Linq;
using Crows.Net;
using Crows.Sim;
using Godot;

namespace Crows.Game;

/// <summary>
/// The battle screen's controls: the state of the match along the top, every player's
/// standing down the right, and one panel per banner in the bottom-left corner with its
/// order, direction and formation. A button shows what the banner will do from the next
/// command beat; a button a mission forbids is greyed out.
/// </summary>
public partial class Hud : CanvasLayer
{
    private static readonly Order[] Orders = { Order.Advance, Order.Hold, Order.FallBack };
    private static readonly Direction[] Directions = { Direction.Left, Direction.Ahead, Direction.Right, Direction.AllAround };
    private static readonly Formation[] Formations = { Formation.Line, Formation.Wedge, Formation.ShieldWall, Formation.Loose };
    private static readonly float[] Speeds = { 0, 1, 2, 4 };
    private static readonly string[] SpeedNames = { "Pause", "1x", "2x", "4x" };

    public event Action<int, Order, Direction>? OrderChosen;
    public event Action<int, Formation>? FormationChosen;
    public event Action<float>? SpeedChosen;

    private Control _root = null!;
    private Label _status = null!, _clock = null!, _missions = null!, _flash = null!, _watching = null!;
    private ProgressBar _beat = null!;
    private VBoxContainer _banners = null!, _standings = null!;
    private HBoxContainer _speedRow = null!;
    private readonly Label[] _bannerTitle = new Label[3];
    private readonly Label[] _bannerNow = new Label[3];
    private readonly Button[,] _orderButtons = new Button[3, 3];
    private readonly Button[,] _directionButtons = new Button[3, 4];
    private readonly Button[,] _formationButtons = new Button[3, 4];
    private readonly Button[] _speedButtons = new Button[4];
    private Label[] _standingLabels = Array.Empty<Label>();
    private double _flashLeft;
    private Match? _match;
    private int _player;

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
        _status.CustomMinimumSize = new Vector2(420, 0);
        topRow.AddChild(_status);
        topRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        var beatBox = new VBoxContainer { CustomMinimumSize = new Vector2(420, 0) };
        _clock = Ui.Text("", 16);
        _clock.HorizontalAlignment = HorizontalAlignment.Center;
        _beat = new ProgressBar { MinValue = 0, MaxValue = Battle.BeatTicks, ShowPercentage = false, CustomMinimumSize = new Vector2(0, 14) };
        beatBox.AddChild(_clock);
        beatBox.AddChild(_beat);
        topRow.AddChild(beatBox);
        topRow.AddChild(new Control { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });

        _speedRow = new HBoxContainer { CustomMinimumSize = new Vector2(420, 0), Alignment = BoxContainer.AlignmentMode.End };
        for (int i = 0; i < Speeds.Length; i++)
        {
            float speed = Speeds[i];
            var button = new Button { Text = SpeedNames[i], ToggleMode = true, FocusMode = Control.FocusModeEnum.None };
            button.Pressed += () => SpeedChosen?.Invoke(speed);
            _speedRow.AddChild(button);
            _speedButtons[i] = button;
        }
        topRow.AddChild(_speedRow);

        // Your missions, under the top bar on the left.
        _missions = Ui.Outlined("", 16);
        _missions.Position = new Vector2(14, 64);
        _root.AddChild(_missions);

        // Everyone's standing, under the top bar on the right.
        var standingsPanel = new PanelContainer();
        standingsPanel.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.TopRight);
        standingsPanel.GrowHorizontal = Control.GrowDirection.Begin;
        standingsPanel.Position += new Vector2(-10, 64);
        standingsPanel.SelfModulate = new Color(1, 1, 1, 0.8f);
        _standings = new VBoxContainer();
        standingsPanel.AddChild(Ui.Margin(_standings, 10, 6));
        _root.AddChild(standingsPanel);

        _flash = Ui.Outlined("", 24);
        _flash.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        _flash.Position += new Vector2(0, 110);
        _flash.GrowHorizontal = Control.GrowDirection.Both;
        _flash.HorizontalAlignment = HorizontalAlignment.Center;
        _flash.AddThemeColorOverride("font_color", new Color(1, 0.8f, 0.4f));
        _root.AddChild(_flash);

        _watching = Ui.Outlined("Your base has fallen. You are watching the rest of the match.", 20);
        _watching.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterBottom);
        _watching.GrowHorizontal = Control.GrowDirection.Both;
        _watching.GrowVertical = Control.GrowDirection.Begin;
        _watching.Position += new Vector2(0, -24);
        _root.AddChild(_watching);

        // One panel per banner, stacked in the bottom-left corner so the field stays clear.
        _banners = new VBoxContainer();
        _banners.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.BottomLeft);
        _banners.GrowVertical = Control.GrowDirection.Begin;
        _banners.Position += new Vector2(10, -10);
        _banners.AddThemeConstantOverride("separation", 8);
        _root.AddChild(_banners);

        for (int b = 0; b < 3; b++)
        {
            int banner = b;
            var panel = new PanelContainer();
            var box = new VBoxContainer();
            panel.AddChild(Ui.Margin(box, 10, 8));
            _banners.AddChild(panel);

            _bannerTitle[b] = Ui.Text(BattleView.BannerNames[b], 18);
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

    /// <summary>What the banner will be doing after the next beat: the queued order if there is one.</summary>
    private (Order Order, Direction Direction, Formation Formation) Shown(int banner)
    {
        BannerState state = _match!.Battle!.Banner(_match.SeatOf(_player), banner);
        return (state.HasPending ? state.PendingOrder : state.Order,
                state.HasPending ? state.PendingDirection : state.Direction,
                state.HasPendingFormation ? state.PendingFormation : state.Formation);
    }

    public void SetSpeed(float speed)
    {
        for (int i = 0; i < Speeds.Length; i++) _speedButtons[i].SetPressedNoSignal(Speeds[i] == speed);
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

    /// <summary>Brings every label and button up to date with the match. Call once a frame during a battle.</summary>
    public void Refresh(GameLink link)
    {
        Match match = link.Session!.Match;
        _match = match;
        _player = link.LocalPlayer;
        Battle? battle = match.Battle;
        if (battle is null) return;
        int seat = match.SeatOf(_player);
        bool fighting = seat >= 0;

        _speedRow.Modulate = link.IsHost && !link.HasRemotePlayers ? Colors.White : Colors.Transparent;
        _status.Text = $"Round {match.Round}     Your base {Math.Max(0, match.Player(_player).BaseHealth)}"
            + (fighting ? $"     {battle.AliveCount(seat)} soldiers" : "");

        int seconds = battle.Tick / Battle.TicksPerSecond;
        string ring = battle.Tick < Battle.RingStartTick ? $"crows close in at 0:{Battle.RingStartTick / Battle.TicksPerSecond:00}"
            : battle.Tick < Battle.RingClosedTick ? "the crows are closing"
            : "the field is closed: everyone bleeds";
        _clock.Text = $"{seconds / 60}:{seconds % 60:00}   {ring}   |   orders land in {battle.TicksToNextBeat / (float)Battle.TicksPerSecond:0.0} s";
        _beat.Value = Battle.BeatTicks - battle.TicksToNextBeat;

        Standings(link, match, battle);

        var lines = match.Player(_player).Missions.Select(m =>
            m.Def.Shape == "campaign" ? $"{m.Def.Name} ({m.Progress}/{m.Def.Target}): {m.Def.Objective}" : $"{m.Def.Name}: {m.Def.Objective}").ToList();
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
            _bannerTitle[b].Text = $"{BattleView.BannerNames[b]}   {squads} squad{(squads == 1 ? "" : "s")}, {soldiers[b]} soldiers";
            bool waiting = state.HasPending || state.HasPendingFormation;
            _bannerNow[b].Text = $"Now: {Words.Of(state.Order)} {Words.Of(state.Direction).ToLower()}, {Words.Of(state.Formation).ToLower()}"
                + (waiting ? "   (new orders on the beat)" : "");

            for (int i = 0; i < Orders.Length; i++)
            {
                _orderButtons[b, i].SetPressedNoSignal(Orders[i] == shown.Order);
                _orderButtons[b, i].Disabled = !Directions.Any(d => match.OrderAllowed(_player, Orders[i], d));
            }
            for (int i = 0; i < Directions.Length; i++)
            {
                _directionButtons[b, i].SetPressedNoSignal(Directions[i] == shown.Direction);
                _directionButtons[b, i].Disabled = !Orders.Any(o => match.OrderAllowed(_player, o, Directions[i]));
            }
            for (int i = 0; i < Formations.Length; i++)
            {
                _formationButtons[b, i].SetPressedNoSignal(Formations[i] == shown.Formation);
                _formationButtons[b, i].Disabled = formationLocked;
            }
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
        label.Modulate = new Color(1, 1, 1, 0.65f);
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
