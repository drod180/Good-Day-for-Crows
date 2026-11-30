using System;
using System.Linq;
using Crows.Net;
using Godot;

namespace Crows.Game;

/// <summary>The first screen: play alone, host a game for others, or join one.</summary>
public partial class MenuScreen : PanelContainer
{
    public event Action<string, int>? Solo;
    public event Action<string, int>? Host;
    public event Action<string, string, int>? Join;

    private LineEdit _name = null!, _address = null!, _port = null!;
    private OptionButton _players = null!;
    private Label _message = null!;

    public override void _Ready()
    {
        var page = new VBoxContainer { CustomMinimumSize = new Vector2(560, 0) };
        page.AddThemeConstantOverride("separation", 12);
        AddChild(Ui.Margin(page, 30, 24));

        page.AddChild(Ui.Text("A Good Day for Crows", 44));
        page.AddChild(Ui.Faint("You command banners, not soldiers. Take missions for seals, win battles to spare your base, and draft an army between them. The last base standing wins.", 15, 540));
        page.AddChild(new HSeparator());

        var nameRow = new HBoxContainer();
        nameRow.AddChild(Ui.Text("Your name", 18));
        _name = new LineEdit { Text = "Player", MaxLength = 20, CustomMinimumSize = new Vector2(260, 0) };
        nameRow.AddChild(_name);
        page.AddChild(nameRow);
        page.AddChild(new HSeparator());

        var soloRow = new HBoxContainer();
        soloRow.AddThemeConstantOverride("separation", 10);
        Button solo = Ui.Button("  Play against bots  ", 22);
        _players = Ui.Options(Enumerable.Range(2, 7).Select(n => n + " players").ToArray(), 0);
        solo.Pressed += () => Solo?.Invoke(PlayerName, _players.Selected + 2);
        soloRow.AddChild(solo);
        soloRow.AddChild(_players);
        page.AddChild(soloRow);

        var hostRow = new HBoxContainer();
        hostRow.AddThemeConstantOverride("separation", 10);
        Button host = Ui.Button("  Host a game  ", 22);
        host.Pressed += () => Host?.Invoke(PlayerName, Port);
        hostRow.AddChild(host);
        hostRow.AddChild(Ui.Text("port", 16));
        _port = new LineEdit { Text = Protocol.DefaultPort.ToString(), MaxLength = 5, CustomMinimumSize = new Vector2(90, 0) };
        hostRow.AddChild(_port);
        page.AddChild(hostRow);

        var joinRow = new HBoxContainer();
        joinRow.AddThemeConstantOverride("separation", 10);
        Button join = Ui.Button("  Join a game  ", 22);
        join.Pressed += () => Join?.Invoke(PlayerName, _address.Text, Port);
        joinRow.AddChild(join);
        joinRow.AddChild(Ui.Text("at", 16));
        _address = new LineEdit { Text = "127.0.0.1", CustomMinimumSize = new Vector2(240, 0), PlaceholderText = "the host's address" };
        joinRow.AddChild(_address);
        page.AddChild(joinRow);
        page.AddChild(Ui.Faint("To play over the internet the host must forward the port (TCP) to their machine, or everyone can join one virtual LAN.", 13, 540));

        _message = Ui.Wrapped("", 16, 540);
        _message.AddThemeColorOverride("font_color", new Color(1, 0.6f, 0.5f));
        page.AddChild(_message);

        page.AddChild(new HSeparator());
        Button quit = Ui.Button("Quit");
        quit.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        quit.Pressed += () => GetTree().Quit();
        page.AddChild(quit);

        Ui.Centre(this);
    }

    private string PlayerName => _name.Text.Trim() == "" ? "Player" : _name.Text.Trim();
    private int Port => int.TryParse(_port.Text, out int port) && port is > 0 and < 65536 ? port : Protocol.DefaultPort;

    public void Show(string message)
    {
        _message.Text = message;
        Visible = true;
    }
}

/// <summary>The seats of a game before it starts. The host arranges them; guests watch.</summary>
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
        var page = new VBoxContainer { CustomMinimumSize = new Vector2(640, 0) };
        page.AddThemeConstantOverride("separation", 10);
        AddChild(Ui.Margin(page, 26, 20));

        var host = _link as GameHost;
        if (_link.State == LinkState.Connecting)
        {
            page.AddChild(Ui.Text("Reaching the host...", 26));
        }
        else
        {
            page.AddChild(Ui.Text(host is null ? "Waiting for the host to start" : host.Port > 0 ? "Hosting a game" : "A game against bots", 28));
            if (host is not null && host.Port > 0)
            {
                var addresses = IP.GetLocalAddresses().Where(a => a.Contains('.') && !a.StartsWith("127.") && !a.StartsWith("169.254."));
                page.AddChild(Ui.Faint($"Others on your network join at {string.Join(" or ", addresses.DefaultIfEmpty("this machine's address"))}, port {host.Port}. A place must be open for them.", 14, 620));
            }
            page.AddChild(new HSeparator());

            var grid = new GridContainer { Columns = host is null ? 2 : 4 };
            grid.AddThemeConstantOverride("h_separation", 14);
            grid.AddThemeConstantOverride("v_separation", 6);
            page.AddChild(grid);
            for (int i = 0; i < _link.Slots.Count; i++)
            {
                int index = i;
                LobbySlot slot = _link.Slots[i];
                string name = slot.Kind == SlotKind.Open ? "(open: waiting for a player)" : slot.Name + (i == _link.LocalSlot ? " (you)" : "");
                Label label = Ui.Text($"{i + 1}.  {name}", 18);
                label.CustomMinimumSize = new Vector2(330, 0);
                label.AddThemeColorOverride("font_color", slot.Kind == SlotKind.Open ? new Color(1, 1, 1, 0.5f) : Ui.PlayerColour(i));
                grid.AddChild(label);

                if (host is null)
                {
                    grid.AddChild(Ui.Text(Teams[Math.Clamp(slot.Team, 0, 4)], 16));
                    continue;
                }
                OptionButton team = Ui.Options(Teams, slot.Team);
                team.ItemSelected += chosen => host.SetTeam(index, (int)chosen);
                grid.AddChild(team);

                if (i == 0 || slot.Kind == SlotKind.Human || host.Port == 0)
                {
                    grid.AddChild(new Control());
                }
                else
                {
                    Button toggle = Ui.Button(slot.Kind == SlotKind.Bot ? "Open to a player" : "Fill with a bot", 15);
                    toggle.Pressed += () => host.ToggleSlot(index);
                    grid.AddChild(toggle);
                }
                if (i == 0) grid.AddChild(new Control());
                else
                {
                    Button remove = Ui.Button(slot.Kind == SlotKind.Human ? "Remove player" : "Remove", 15);
                    remove.Pressed += () => host.RemoveSlot(index);
                    grid.AddChild(remove);
                }
            }

            if (host is not null)
            {
                var add = new HBoxContainer();
                add.AddThemeConstantOverride("separation", 10);
                Button bot = Ui.Button("Add a bot", 16);
                bot.Disabled = host.Slots.Count >= GameLink.MaxPlayers;
                bot.Pressed += () => host.AddSlot(SlotKind.Bot);
                add.AddChild(bot);
                if (host.Port > 0)
                {
                    Button open = Ui.Button("Add an open place", 16);
                    open.Disabled = host.Slots.Count >= GameLink.MaxPlayers;
                    open.Pressed += () => host.AddSlot(SlotKind.Open);
                    add.AddChild(open);
                }
                page.AddChild(add);
                page.AddChild(Ui.Faint("Two to eight players. Put players on the same team to fight side by side; open places left empty are dropped when the match starts.", 13, 620));
            }
        }

        page.AddChild(new HSeparator());
        var foot = new HBoxContainer();
        foot.AddThemeConstantOverride("separation", 12);
        Button leave = Ui.Button("  Back  ", 20);
        leave.Pressed += () => Left?.Invoke();
        foot.AddChild(leave);
        foot.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        if (host is not null)
        {
            Button start = Ui.Button("  Start the match  ", 22);
            start.Disabled = !host.CanStart;
            start.Pressed += () => Started?.Invoke();
            foot.AddChild(start);
        }
        page.AddChild(foot);

        Ui.Centre(this);
    }
}
