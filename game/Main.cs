using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Crows.Net;
using Crows.Sim;
using Godot;

namespace Crows.Game;

/// <summary>
/// The game around the simulation: menu, lobby, and a match from first mission to last base,
/// alone against bots or with other people. All the rules live in the simulation library and
/// all the networking in the link; this class only shows the right screen for where the
/// match is and turns what the player does into commands.
/// </summary>
public partial class Main : Node3D
{
    private GameData _data = null!;
    private ulong _dataHash;
    private GameLink? _link;
    private MatchSession? _session;

    private BattleView _view = null!;
    private Hud _hud = null!;
    private MenuScreen _menu = null!;
    private LobbyScreen _lobby = null!;
    private PlanningScreen _planning = null!;
    private AftermathScreen _aftermath = null!;
    private PanelContainer _pauseMenu = null!;
    private Label _toast = null!, _desync = null!;

    private int _shownRound = -1;
    private MatchPhase _shownPhase;
    private bool _battleShown;
    private double _sinceTick, _endPause = -1, _toastLeft;
    private float _speed = 1;

    // Playing by itself, for tests: see the end of the file.
    private string[] _auto = Array.Empty<string>();
    private SimpleBot? _autoBot;
    private int _autoRound = -1;
    private MatchPhase _autoPhase;
    private double _autoDelay;
    private string? _shots;
    private bool _quitting;

    public override void _Ready()
    {
        string dataFolder = FindData();
        _data = GameData.Load(dataFolder);
        _dataHash = GameData.HashFiles(dataFolder);

        _view = new BattleView();
        AddChild(_view);

        _hud = new Hud();
        AddChild(_hud);
        _hud.OrderChosen += OnOrder;
        _hud.FormationChosen += OnFormation;
        _hud.SpeedChosen += SetSpeed;

        var screens = new CanvasLayer { Layer = 2 };
        AddChild(screens);
        _menu = new MenuScreen();
        _lobby = new LobbyScreen { Visible = false };
        _planning = new PlanningScreen { Visible = false };
        _aftermath = new AftermathScreen { Visible = false };
        screens.AddChild(_menu);
        screens.AddChild(_lobby);
        screens.AddChild(_planning);
        screens.AddChild(_aftermath);

        _menu.Solo += StartSolo;
        _menu.Host += StartHost;
        _menu.Join += StartJoin;
        _lobby.Started += StartMatch;
        _lobby.Left += () => Leave("");
        _aftermath.Left += () => Leave("");

        var top = new CanvasLayer { Layer = 3 };
        AddChild(top);
        _toast = Ui.Outlined("", 22);
        _toast.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterTop);
        _toast.GrowHorizontal = Control.GrowDirection.Both;
        _toast.HorizontalAlignment = HorizontalAlignment.Center;
        _toast.Position += new Vector2(0, 150);
        _toast.AddThemeColorOverride("font_color", new Color(1, 0.85f, 0.5f));
        top.AddChild(_toast);

        _desync = Ui.Outlined("This game has fallen out of step with the host. What you see may no longer be what the others see.", 18);
        _desync.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.CenterBottom);
        _desync.GrowHorizontal = Control.GrowDirection.Both;
        _desync.GrowVertical = Control.GrowDirection.Begin;
        _desync.Position += new Vector2(0, -60);
        _desync.AddThemeColorOverride("font_color", new Color(1, 0.4f, 0.35f));
        _desync.Visible = false;
        top.AddChild(_desync);

        _pauseMenu = new PanelContainer { Visible = false };
        var pauseBox = new VBoxContainer();
        pauseBox.AddThemeConstantOverride("separation", 10);
        _pauseMenu.AddChild(Ui.Margin(pauseBox, 30, 22));
        pauseBox.AddChild(Ui.Text("Leave the match?", 26));
        Button resume = Ui.Button("  Keep playing  ", 20);
        resume.Pressed += () => _pauseMenu.Visible = false;
        Button menu = Ui.Button("  Back to the menu  ", 20);
        menu.Pressed += () => Leave("");
        Button quit = Ui.Button("  Quit the game  ", 20);
        quit.Pressed += () => GetTree().Quit();
        pauseBox.AddChild(resume);
        pauseBox.AddChild(menu);
        pauseBox.AddChild(quit);
        top.AddChild(_pauseMenu);
        Ui.Centre(_pauseMenu);

        _shots = System.Environment.GetEnvironmentVariable("CROWS_SHOTS");
        if (string.IsNullOrEmpty(_shots)) _shots = null;
        else Directory.CreateDirectory(_shots);
        string? auto = System.Environment.GetEnvironmentVariable("CROWS_AUTO");
        if (!string.IsNullOrEmpty(auto)) StartAuto(auto.Split(':'));
        else if (_shots is not null) _ = SelfTest(_shots);
    }

    // ---- Getting into a match -------------------------------------------------------------

    private void StartSolo(string name, int players)
    {
        var host = new GameHost(_data, _dataHash, name);
        for (int i = 1; i < players; i++) host.AddSlot(SlotKind.Bot);
        OpenLobby(host);
    }

    private void StartHost(string name, int port)
    {
        var host = new GameHost(_data, _dataHash, name);
        if (!host.Listen(port))
        {
            _menu.Show(host.Error);
            return;
        }
        host.AddSlot(SlotKind.Open);
        OpenLobby(host);
    }

    private void StartJoin(string name, string address, int port)
    {
        if (address.Trim() == "")
        {
            _menu.Show("Type the host's address first.");
            return;
        }
        OpenLobby(new GameClient(_data, _dataHash, name, address, port));
    }

    private void OpenLobby(GameLink link)
    {
        _link = link;
        _session = null;
        _menu.Visible = false;
        _lobby.Open(link);
    }

    private void StartMatch()
    {
        if (_link is not GameHost host) return;
        string? fixedSeed = System.Environment.GetEnvironmentVariable("CROWS_SEED");
        ulong seed = string.IsNullOrEmpty(fixedSeed) ? Time.GetTicksUsec() ^ (ulong)DateTime.UtcNow.Ticks : ulong.Parse(fixedSeed);
        host.Start(seed);
    }

    /// <summary>Drops whatever game is going and returns to the menu.</summary>
    private void Leave(string message)
    {
        _link?.Close();
        _link = null;
        _session = null;
        _battleShown = false;
        _endPause = -1;
        _lobby.Visible = _planning.Visible = _aftermath.Visible = _pauseMenu.Visible = false;
        _hud.Visible = false;
        _desync.Visible = false;
        _view.ShowLabels(false);
        _menu.Show(message);
    }

    // ---- The player's commands ------------------------------------------------------------

    private void OnOrder(int banner, Order order, Direction direction)
    {
        if (_link?.Session is not { } session || session.Match.Phase != MatchPhase.Battle) return;
        if (!session.Match.OrderAllowed(_link.LocalPlayer, order, direction)) _hud.Flash("Your mission forbids that order.");
        else _link.Send(Command.Order(_link.LocalPlayer, banner, order, direction));
    }

    private void OnFormation(int banner, Formation formation)
    {
        if (_link?.Session is not { } session || session.Match.Phase != MatchPhase.Battle) return;
        _link.Send(Command.Formation(_link.LocalPlayer, banner, formation));
    }

    private void SetSpeed(float speed)
    {
        if (_link is not GameHost host || host.HasRemotePlayers) speed = 1;
        else host.Speed = speed;
        _speed = speed;
        _hud.SetSpeed(speed);
    }

    // ---- Every frame ----------------------------------------------------------------------

    public override void _Process(double delta)
    {
        if (_toastLeft > 0 && (_toastLeft -= delta) <= 0) _toast.Text = "";
        if (_link is null) return;

        GameLink link = _link;
        link.Poll(delta);
        while (link.Notices.Count > 0) Toast(link.Notices.Dequeue());
        _desync.Visible = link.Desynced;

        switch (link.State)
        {
            case LinkState.Closed:
                Leave(link.Error == "" ? "" : link.Error);
                return;

            case LinkState.Connecting:
            case LinkState.Lobby:
                _lobby.Tick();
                AutoLobby();
                return;
        }

        Match match = link.Session!.Match;
        if (_session != link.Session)
        {
            _session = link.Session;
            _session.Stepped += OnStepped;
            _shownRound = -1;
            _battleShown = false;
            _planning.Reset();
            _lobby.Visible = false;
        }
        if (match.Round != _shownRound || match.Phase != _shownPhase) OnPhase(match);
        AutoPlay(delta);

        if (_endPause >= 0)
        {
            // Let the last blow be seen before the results cover it.
            _endPause -= delta;
            _view.Draw(1);
            if (_endPause < 0) OpenAftermath();
            return;
        }

        switch (match.Phase)
        {
            case MatchPhase.Planning:
                _planning.Tick();
                break;

            case MatchPhase.Battle:
                _sinceTick += delta;
                _view.Draw(_speed <= 0 ? 1 : (float)Math.Clamp(_sinceTick * _speed * Battle.TicksPerSecond, 0, 1));
                _hud.Refresh(link);
                break;

            default:
                _aftermath.Tick();
                if (_battleShown) _view.Draw(1);
                break;
        }
    }

    private void OnStepped()
    {
        if (!_battleShown) return;
        _sinceTick = 0;
        _view.AfterTick();
    }

    private void OnPhase(Match match)
    {
        MatchPhase before = _shownPhase;
        _shownRound = match.Round;
        _shownPhase = match.Phase;
        _planning.Visible = _aftermath.Visible = false;
        _endPause = -1;

        switch (match.Phase)
        {
            case MatchPhase.Planning:
                _hud.Visible = false;
                _view.ShowLabels(false);
                _planning.Open(_link!);
                break;

            case MatchPhase.Battle:
            {
                Battle battle = match.Battle!;
                int[] seatPlayer = Enumerable.Range(0, battle.PlayerCount).Select(match.PlayerInSeat).ToArray();
                string[] names = seatPlayer.Select(p => _link!.Players[p].Name).ToArray();
                _view.Begin(battle, seatPlayer, names, match.SeatOf(_link!.LocalPlayer));
                for (int seat = 0; seat < seatPlayer.Length; seat++) _view.SetBase(seat, match.Player(seatPlayer[seat]).BaseHealth);
                _battleShown = true;
                _sinceTick = 0;
                SetSpeed(1);
                _view.ShowLabels(true);
                _hud.Visible = true;
                _hud.Refresh(_link);
                break;
            }

            default:
                if (_battleShown && before == MatchPhase.Battle) _endPause = 1.5;
                else OpenAftermath();
                break;
        }
    }

    private void OpenAftermath()
    {
        _hud.Visible = false;
        _view.ShowLabels(false);
        if (_link?.Session is null) return;
        if (_link.Session.Match.Phase is MatchPhase.Draft or MatchPhase.Finished) _aftermath.Open(_link);
    }

    private void Toast(string line)
    {
        _toast.Text = line;
        _toastLeft = 5;
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key) return;
        bool inMatch = _link?.Session is not null;
        if (key.Keycode == Key.Space && inMatch && _link!.Session!.Match.Phase == MatchPhase.Battle) SetSpeed(_speed == 0 ? 1 : 0);
        else if (key.Keycode == Key.Escape)
        {
            if (inMatch) _pauseMenu.Visible = !_pauseMenu.Visible;
            else if (_link is not null) Leave("");
        }
    }

    public override void _Notification(int what)
    {
        if (what == NotificationWMCloseRequest) _link?.Close();
    }

    /// <summary>The data folder sits beside the game folder in the repository.</summary>
    private static string FindData()
    {
        var dir = new DirectoryInfo(ProjectSettings.GlobalizePath("res://"));
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "data", "units.json"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("data folder not found"), "data");
    }

    // ---- Playing by itself ----------------------------------------------------------------
    // CROWS_AUTO makes the game play a whole match with a bot at the controls, for checking
    // multiplayer without hands:
    //   solo:PLAYERS[:teams]     alone against bots, optionally in two teams
    //   host:PORT:GUESTS:BOTS    host, wait for that many guests, add that many bots, start
    //   join:ADDRESS:PORT        join a host
    // It prints the final state hash and quits. With CROWS_SHOTS set to a folder it also saves
    // screenshots along the way. CROWS_ROUNDS stops it after that many rounds.
    //
    // CROWS_SHOTS on its own runs the self-test instead: a short game played through the
    // real buttons, with a screenshot of every screen.

    private void StartAuto(string[] auto)
    {
        _auto = auto;
        _autoBot = new SimpleBot(4711);
        string name = auto[0] == "join" ? "Guest" : "Host";
        if (auto[0] == "solo")
        {
            StartSolo(name, int.Parse(auto[1]));
            // solo:PLAYERS:teams splits the seats into two teams.
            if (auto.Length > 2 && _link is GameHost solo)
                for (int i = 0; i < solo.Slots.Count; i++) solo.SetTeam(i, i < solo.Slots.Count / 2 ? 1 : 2);
        }
        else if (auto[0] == "host")
        {
            StartHost(name, int.Parse(auto[1]));
            if (_link is GameHost host)
            {
                host.RemoveSlot(1);
                for (int i = 0; i < int.Parse(auto[2]); i++) host.AddSlot(SlotKind.Open);
                for (int i = 0; i < int.Parse(auto[3]); i++) host.AddSlot(SlotKind.Bot);
            }
            else Finish("could not host");
        }
        else StartJoin(name, auto[1], int.Parse(auto[2]));
    }

    private void AutoLobby()
    {
        if (_auto.Length == 0 || _link is not GameHost host || host.State != LinkState.Lobby) return;
        if (host.Slots.Any(s => s.Kind == SlotKind.Open)) return;
        if (_shots is not null && _autoRound == -1)
        {
            _autoRound = 0;
            _ = Shot(_shots, "0-lobby");
        }
        StartMatch();
    }

    private void AutoPlay(double delta)
    {
        if (_auto.Length == 0 || _quitting || _link?.Session is null) return;
        GameLink link = _link;
        Match match = link.Session!.Match;
        string? rounds = System.Environment.GetEnvironmentVariable("CROWS_ROUNDS");
        bool enough = !string.IsNullOrEmpty(rounds) && match.Round > int.Parse(rounds);

        if (match.Phase == MatchPhase.Finished || enough)
        {
            _quitting = true;
            _ = FinishSoon(link);
            return;
        }
        if (match.Round == _autoRound && match.Phase == _autoPhase)
        {
            if (_autoDelay <= 0) return;
            _autoDelay -= delta;
            if (_autoDelay > 0) return;
            if (match.Player(link.LocalPlayer).IsOut) return;
            if (match.Phase == MatchPhase.Planning) _autoBot!.Plan(match, link.LocalPlayer, link.Send);
            else if (match.Phase == MatchPhase.Draft) _autoBot!.Draft(match, link.LocalPlayer, link.Send);
            return;
        }

        _autoRound = match.Round;
        _autoPhase = match.Phase;
        _autoDelay = match.Phase == MatchPhase.Draft ? 2.6 : 1.0;
        if (link is GameHost host && !host.HasRemotePlayers) host.Speed = _speed = 4;
        if (_shots is not null && match.Round <= 2)
        {
            string name = $"{match.Round}-{match.Phase.ToString().ToLower()}";
            _ = ShotAfter(_shots, name, match.Phase == MatchPhase.Battle ? 22 : match.Phase == MatchPhase.Draft ? 2.2 : 0.6);
        }
    }

    private async Task FinishSoon(GameLink link)
    {
        // Give the last commands time to reach everyone before comparing.
        await Wait(2.5);
        if (_shots is not null) await Shot(_shots, "9-end");
        Finish($"final hash {link.Session!.StateHash():x16} after {link.Session.Applied} commands, round {link.Session.Match.Round}, desync {link.Desynced}");
    }

    private void Finish(string line)
    {
        GD.Print("auto: " + line);
        _link?.Close();
        GetTree().Quit();
    }

    private async Task ShotAfter(string folder, string name, double seconds)
    {
        await Wait(seconds);
        await Shot(folder, name);
    }

    private async Task SelfTest(string folder)
    {
        try
        {
            await Wait(0.5);
            await Shot(folder, "0a-menu");
            StartSolo("Tester", 4);
            if (_link is GameHost lobbyHost) lobbyHost.SetTeam(0, 0);
            await Wait(0.3);
            await Shot(folder, "0b-lobby");
            StartMatch();

            for (int round = 1; round <= 2; round++)
            {
                await Wait(0.6);
                Match match = _link!.Session!.Match;
                int me = _link.LocalPlayer;
                _planning.SelectFirstMission();
                await Wait(0.3);
                await Shot(folder, $"{round}a-planning");
                _planning.Confirm();

                await Wait(0.5);
                await Shot(folder, $"{round}b-deployed");
                SetSpeed(4);
                while (match.Phase == MatchPhase.Battle && match.Battle!.Tick < 14 * Battle.TicksPerSecond) await Wait(0.1);
                if (round == 1)
                {
                    OnOrder(0, Order.Hold, Direction.Left);
                    OnFormation(2, Formation.ShieldWall);
                }
                while (match.Phase == MatchPhase.Battle && match.Battle!.Tick < 26 * Battle.TicksPerSecond) await Wait(0.1);
                await Shot(folder, $"{round}c-battle");
                while (match.Phase == MatchPhase.Battle || _endPause >= 0) await Wait(0.1);

                await Wait(0.4);
                await Shot(folder, $"{round}d-aftermath");
                if (match.Phase != MatchPhase.Draft) break;
                _link.Send(Command.Pick(me, 0));
                await Wait(0.3);
                await Shot(folder, $"{round}e-drafted");
                _link.Send(Command.Ready(me));
            }
            GD.Print("self-test finished");
        }
        catch (Exception e)
        {
            GD.PrintErr("self-test failed: " + e);
        }
        _link?.Close();
        GetTree().Quit();
    }

    private async Task Wait(double seconds) =>
        await ToSignal(GetTree().CreateTimer(seconds), SceneTreeTimer.SignalName.Timeout);

    private async Task Shot(string folder, string name)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServerInstance.SignalName.FramePostDraw);
        GetViewport().GetTexture().GetImage().SavePng(Path.Combine(folder, name + ".png"));
    }
}
