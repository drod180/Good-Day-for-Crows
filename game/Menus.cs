using System;
using System.Linq;
using Crows.Net;
using Godot;

namespace Crows.Game;

/// <summary>
/// The first screen: a rail down the left with three ways into a game, and a battle playing
/// itself on the rest of the screen. Only the chosen way shows its options.
/// </summary>
public partial class MenuScreen : PanelContainer
{
    public event Action<string, int>? Solo;
    public event Action<string, int>? Host;
    public event Action<string, string, int>? Join;

    private LineEdit _name = null!, _address = null!, _hostPort = null!, _joinPort = null!;
    private OptionButton _players = null!;
    private Label _message = null!;
    private readonly Control[] _rows = new Control[3];
    private readonly Button[] _links = new Button[3];

    public override void _Ready()
    {
        StyleBoxFlat rail = Look.Box(Look.Panel, Look.GoldDim, 0, 0);
        rail.BorderWidthRight = 2;
        AddThemeStyleboxOverride("panel", rail);
        SetAnchorsAndOffsetsPreset(LayoutPreset.LeftWide);
        CustomMinimumSize = new Vector2(440, 0);

        var page = new VBoxContainer();
        page.AddThemeConstantOverride("separation", 6);
        AddChild(Ui.Margin(page, 44, 40));

        TextureRect crow = Look.Picture("crow", 72, Look.Gold);
        crow.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        page.AddChild(crow);
        Label title = Ui.Text("A Good Day\nfor Crows", 44);
        title.AddThemeColorOverride("font_color", new Color(0.97f, 0.93f, 0.82f));
        title.AddThemeConstantOverride("line_spacing", -6);
        page.AddChild(title);
        page.AddChild(new Control { CustomMinimumSize = new Vector2(0, 30) });

        var bots = new HBoxContainer();
        _players = Ui.Options(Enumerable.Range(2, 7).Select(n => n + " players").ToArray(), 2);
        Button start = Look.Primary(Ui.Button("Start", 18));
        start.Pressed += () => Solo?.Invoke(PlayerName, _players.Selected + 2);
        bots.AddChild(_players);
        bots.AddChild(start);
        Choice(page, 0, "Play against bots", bots);

        var host = new HBoxContainer();
        _hostPort = PortBox();
        Button open = Look.Primary(Ui.Button("Open the lobby", 18));
        open.Pressed += () => Host?.Invoke(PlayerName, PortOf(_hostPort));
        host.AddChild(Ui.Text("Port", 15));
        host.AddChild(_hostPort);
        host.AddChild(open);
        Choice(page, 1, "Host a game", host);

        var join = new HBoxContainer();
        _address = new LineEdit { Text = "127.0.0.1", CustomMinimumSize = new Vector2(170, 0), PlaceholderText = "192.168.1.20" };
        _joinPort = PortBox();
        Button go = Look.Primary(Ui.Button("Join", 18));
        go.Pressed += () => Join?.Invoke(PlayerName, _address.Text, PortOf(_joinPort));
        join.AddChild(_address);
        join.AddChild(_joinPort);
        join.AddChild(go);
        Choice(page, 2, "Join a game", join);

        _message = Ui.Wrapped("", 15, 340);
        _message.AddThemeColorOverride("font_color", Look.Blood);
        page.AddChild(_message);
        page.AddChild(new Control { SizeFlagsVertical = SizeFlags.ExpandFill });

        var nameRow = new HBoxContainer();
        nameRow.AddThemeConstantOverride("separation", 10);
        Label playing = Ui.Text("Playing as", 15);
        playing.AddThemeColorOverride("font_color", Look.Faint);
        _name = new LineEdit { Text = "Player", MaxLength = 20, CustomMinimumSize = new Vector2(200, 0) };
        nameRow.AddChild(playing);
        nameRow.AddChild(_name);
        page.AddChild(nameRow);
        Button quit = Look.Link(Ui.Button("Quit", 15));
        quit.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        quit.Pressed += () => GetTree().Quit();
        page.AddChild(quit);

        Choose(0);
    }

    private void Choice(VBoxContainer page, int index, string text, HBoxContainer row)
    {
        Button link = Look.Link(Ui.Button(text, 26));
        link.ToggleMode = true;
        link.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        link.Pressed += () => Choose(index);
        page.AddChild(link);
        row.AddThemeConstantOverride("separation", 8);
        MarginContainer wrap = Ui.Margin(row, 0, 4);
        page.AddChild(wrap);
        _links[index] = link;
        _rows[index] = wrap;
    }

    private void Choose(int index)
    {
        for (int i = 0; i < 3; i++)
        {
            _rows[i].Visible = i == index;
            _links[i].SetPressedNoSignal(i == index);
        }
        _message.Text = "";
    }

    private static LineEdit PortBox() => new() { Text = Protocol.DefaultPort.ToString(), MaxLength = 5, CustomMinimumSize = new Vector2(76, 0) };

    private static int PortOf(LineEdit box) => int.TryParse(box.Text, out int port) && port is > 0 and < 65536 ? port : Protocol.DefaultPort;

    private string PlayerName => _name.Text.Trim() == "" ? "Player" : _name.Text.Trim();

    public void Show(string message)
    {
        _message.Text = message;
        Visible = true;
    }
}

/// <summary>The seats of a game before it starts, as one list. The host arranges them; guests watch.</summary>
public partial class LobbyScreen : PanelContainer
{
    private static readonly string[] Teams = { "No team", "Team 1", "Team 2", "Team 3", "Team 4" };

    public event Action? Started;
    public event Action? Left;

    private GameLink _link = null!;
    private string _signature = "";

    public void Open(GameLink link)
    {
        _link = link;
        Build();
        Visible = true;
    }

    public void Tick()
    {
        if (Visible && Signature() != _signature) Build();
    }

    private string Signature() =>
        _link.State + "|" + _link.LocalSlot + "|" + string.Join(";", _link.Slots.Select(s => $"{s.Kind},{s.Name},{s.Team}"));

    private void Build()
    {
        _signature = Signature();
        Ui.Clear(this);
        var page = new VBoxContainer { CustomMinimumSize = new Vector2(560, 0) };
        page.AddThemeConstantOverride("separation", 8);
        AddChild(Ui.Margin(page, 28, 22));

        var host = _link as GameHost;
        if (_link.State == LinkState.Connecting)
        {
            page.AddChild(Ui.Text("Reaching the host...", 26));
        }
        else
        {
            var head = new HBoxContainer();
            Label title = Ui.Text(host is null ? "Waiting for the host" : "Lobby", 28);
            title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            head.AddChild(title);
            if (host is not null && host.Port > 0)
            {
                var addresses = IP.GetLocalAddresses().Where(a => a.Contains('.') && !a.StartsWith("127.") && !a.StartsWith("169.254."));
                Label where = Ui.Text($"{addresses.FirstOrDefault() ?? "this machine"} : {host.Port}", 15);
                where.AddThemeColorOverride("font_color", Look.Faint);
                where.TooltipText = "Others join at this address and port. A seat must be open for them.";
                where.MouseFilter = MouseFilterEnum.Stop;
                head.AddChild(where);
            }
            page.AddChild(head);
            page.AddChild(new HSeparator());

            for (int i = 0; i < _link.Slots.Count; i++)
            {
                int index = i;
                LobbySlot slot = _link.Slots[i];
                bool open = slot.Kind == SlotKind.Open;
                var row = new HBoxContainer { CustomMinimumSize = new Vector2(0, 40) };
                row.AddThemeConstantOverride("separation", 12);

                Color colour = Ui.PlayerColour(i);
                var dot = new Panel { CustomMinimumSize = new Vector2(14, 14), SizeFlagsVertical = SizeFlags.ShrinkCenter };
                dot.AddThemeStyleboxOverride("panel", open ? Look.Box(Colors.Transparent, Look.Faint, 1, 7) : Look.Box(colour, colour, 0, 7));
                row.AddChild(dot);

                Label name = Ui.Text(open ? "Open, waiting for a player" : slot.Name + (i == _link.LocalSlot ? " (you)" : ""), 18);
                name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                if (open) name.AddThemeColorOverride("font_color", Look.Faint);
                row.AddChild(name);

                if (host is null)
                {
                    Label team = Ui.Text(slot.Team > 0 ? Teams[Math.Clamp(slot.Team, 0, 4)] : "", 15);
                    team.AddThemeColorOverride("font_color", Look.Faint);
                    row.AddChild(team);
                }
                else
                {
                    if (i > 0 && slot.Kind != SlotKind.Human && host.Port > 0)
                    {
                        Button toggle = Ui.Button(slot.Kind == SlotKind.Bot ? "Open it" : "Use a bot", 14);
                        toggle.Pressed += () => host.ToggleSlot(index);
                        row.AddChild(toggle);
                    }
                    OptionButton team = Ui.Options(Teams, slot.Team);
                    team.AddThemeFontSizeOverride("font_size", 14);
                    team.ItemSelected += chosen => host.SetTeam(index, (int)chosen);
                    row.AddChild(team);
                    Button remove = Ui.Button("x", 14);
                    remove.TooltipText = "Remove this seat";
                    remove.Disabled = i == 0;
                    remove.Modulate = i == 0 ? Colors.Transparent : Colors.White;
                    remove.Pressed += () => host.RemoveSlot(index);
                    row.AddChild(remove);
                }
                page.AddChild(row);
            }

            if (host is not null && host.Slots.Count < GameLink.MaxPlayers)
            {
                Button add = Look.Link(Ui.Button("+ Add a seat", 16));
                add.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
                add.Pressed += () => host.AddSlot(host.Port > 0 ? SlotKind.Open : SlotKind.Bot);
                page.AddChild(add);
            }
        }

        page.AddChild(new HSeparator());
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 12);
        Button leave = Look.Link(Ui.Button("Back", 18));
        leave.Pressed += () => Left?.Invoke();
        foot.AddChild(leave);
        foot.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        if (host is not null)
        {
            Button start = Look.Primary(Ui.Button("Start", 20));
            start.CustomMinimumSize = new Vector2(220, 0);
            start.Disabled = !host.CanStart;
            start.Pressed += () => Started?.Invoke();
            foot.AddChild(start);
        }
        page.AddChild(foot);

        Ui.Centre(this);
    }
}
