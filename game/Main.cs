using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Crows.Sim;
using Godot;

namespace Crows.Game;

/// <summary>
/// The demo: one player against the bot, a whole match from first mission to last base.
/// All the rules live in the simulation library. This class only moves the match from
/// phase to phase, feeds it the player's choices, and tells the screens what to show.
/// </summary>
public partial class Main : Node3D
{
    private const double TickSeconds = 1.0 / Battle.TicksPerSecond;
    private const int MaxTicksPerFrame = 12;

    private GameData _data = null!;
    private Match _match = null!;
    private SimpleBot _bot = null!;
    private BattleView _view = null!;
    private Hud _hud = null!;
    private PlanningScreen _planning = null!;
    private AftermathScreen _aftermath = null!;

    private double _accumulator;
    private float _speed = 1;
    private double _endPause = -1;

    public override void _Ready()
    {
        _data = GameData.Load(FindData());

        _view = new BattleView();
        AddChild(_view);

        _hud = new Hud();
        AddChild(_hud);
        _hud.OrderChosen += OnOrder;
        _hud.FormationChosen += OnFormation;
        _hud.SpeedChosen += SetSpeed;

        var screens = new CanvasLayer { Layer = 2 };
        AddChild(screens);
        _planning = new PlanningScreen { Visible = false };
        _aftermath = new AftermathScreen { Visible = false };
        screens.AddChild(_planning);
        screens.AddChild(_aftermath);

        _planning.Confirmed += OnPlanned;
        _aftermath.Picked += index => { _match.Pick(0, index); _aftermath.Open(_match); };
        _aftermath.Rerolled += () => { _match.Reroll(0); _aftermath.Open(_match); };
        _aftermath.Continued += NextRound;
        _aftermath.NewMatch += StartMatch;

        StartMatch();

        string? shots = System.Environment.GetEnvironmentVariable("CROWS_SHOTS");
        if (!string.IsNullOrEmpty(shots)) _ = SelfTest(shots);
    }

    private void StartMatch()
    {
        string? fixedSeed = System.Environment.GetEnvironmentVariable("CROWS_SEED");
        ulong seed = string.IsNullOrEmpty(fixedSeed) ? Time.GetTicksUsec() ^ (ulong)DateTime.UtcNow.Ticks : ulong.Parse(fixedSeed);
        _match = new Match(_data, 2, seed);
        _bot = new SimpleBot(seed + 1);
        _aftermath.Visible = false;
        _hud.Visible = false;
        _planning.Reset();
        _planning.Open(_match);
    }

    private void OnPlanned(List<MissionChoice> missions, DeployPlan plan)
    {
        _match.ChooseMissions(0, missions);
        _match.SetDeployment(0, plan);
        for (int p = 1; p < _match.PlayerCount; p++)
            if (!_match.Player(p).IsOut) _bot.Plan(_match, p);

        _match.StartBattle();
        _view.Begin(_match.Battle!);
        _accumulator = 0;
        _endPause = -1;
        SetSpeed(1);
        _view.ShowLabels(true);
        _hud.Visible = true;
        _hud.Refresh(_match);
    }

    private void NextRound()
    {
        _match.EndRound();
        _aftermath.Visible = false;
        _hud.Visible = false;
        _planning.Open(_match);
    }

    private void OnOrder(int banner, Order order, Direction direction)
    {
        if (_match.Phase != MatchPhase.Battle) return;
        if (!_match.QueueOrder(0, banner, order, direction)) _hud.Flash("Your mission forbids that order.");
    }

    private void OnFormation(int banner, Formation formation)
    {
        if (_match.Phase != MatchPhase.Battle) return;
        if (!_match.QueueFormation(0, banner, formation)) _hud.Flash("Your mission forbids changing formation.");
    }

    private void SetSpeed(float speed)
    {
        _speed = speed;
        _hud.SetSpeed(speed);
    }

    public override void _Process(double delta)
    {
        if (_endPause >= 0)
        {
            // Let the last blow be seen before the results cover it.
            _endPause -= delta;
            if (_endPause < 0)
            {
                for (int p = 1; p < _match.PlayerCount; p++)
                    if (_match.Phase == MatchPhase.Draft && !_match.Player(p).IsOut) _bot.Draft(_match, p);
                _hud.Visible = false;
                _view.ShowLabels(false);
                _aftermath.Open(_match);
            }
            return;
        }

        if (_match.Phase != MatchPhase.Battle) return;

        _accumulator += delta * _speed;
        int ticks = 0;
        while (_accumulator >= TickSeconds && ticks < MaxTicksPerFrame)
        {
            for (int p = 1; p < _match.PlayerCount; p++) _bot.OnTick(_match, p);
            _match.Step();
            _view.AfterTick();
            _accumulator -= TickSeconds;
            ticks++;

            if (_match.Phase == MatchPhase.Battle) continue;
            _accumulator = TickSeconds;
            _endPause = 1.2;
            break;
        }
        if (ticks == MaxTicksPerFrame) _accumulator = 0; // too slow to keep up: drop the backlog

        _view.Draw((float)Math.Clamp(_accumulator / TickSeconds, 0, 1));
        if (_match.Phase == MatchPhase.Battle) _hud.Refresh(_match);
    }

    public override void _UnhandledKeyInput(InputEvent @event)
    {
        if (@event is not InputEventKey { Pressed: true, Echo: false } key) return;
        if (key.Keycode == Key.Space && _match.Phase == MatchPhase.Battle) SetSpeed(_speed == 0 ? 1 : 0);
        else if (key.Keycode == Key.Escape) GetTree().Quit();
    }

    /// <summary>The data folder sits beside the game folder in the repository.</summary>
    private static string FindData()
    {
        var dir = new DirectoryInfo(ProjectSettings.GlobalizePath("res://"));
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "data", "units.json"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? throw new DirectoryNotFoundException("data folder not found"), "data");
    }

    // ---- Self-test ------------------------------------------------------------------------
    // With CROWS_SHOTS set to a folder, the game plays two rounds on its own, saves a
    // screenshot of each screen there, and quits. It is how the demo is checked without hands.

    private async Task SelfTest(string folder)
    {
        Directory.CreateDirectory(folder);
        try
        {
            for (int round = 1; round <= 2; round++)
            {
                await Wait(0.6);
                _planning.SelectFirstMission();
                await Wait(0.3);
                await Shot(folder, $"{round}a-planning");
                _planning.Confirm();

                await Wait(0.5);
                await Shot(folder, $"{round}b-deployed");
                SetSpeed(4);
                while (_match.Phase == MatchPhase.Battle && _match.Battle!.Tick < 14 * Battle.TicksPerSecond) await Wait(0.1);
                if (round == 1)
                {
                    OnOrder(0, Order.Hold, Direction.Left);
                    OnFormation(2, Formation.ShieldWall);
                }
                while (_match.Phase == MatchPhase.Battle && _match.Battle!.Tick < 26 * Battle.TicksPerSecond) await Wait(0.1);
                await Shot(folder, $"{round}c-battle");
                while (_match.Phase == MatchPhase.Battle || _endPause >= 0) await Wait(0.1);

                await Wait(0.4);
                await Shot(folder, $"{round}d-aftermath");
                if (_match.Phase != MatchPhase.Draft) break;
                _match.Pick(0, 0);
                _aftermath.Open(_match);
                await Wait(0.3);
                await Shot(folder, $"{round}e-drafted");
                NextRound();
            }
            GD.Print("self-test finished");
        }
        catch (Exception e)
        {
            GD.PrintErr("self-test failed: " + e);
        }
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
