using Crows.Sim;
using Godot;

namespace Crows.Game;

/// <summary>
/// Draws a battle. It only reads the simulation: every soldier is one instance in a single
/// MultiMesh, moved between its last two simulated positions so motion is smooth at any
/// frame rate.
///
/// The field is drawn from player 0's side: their base is at the bottom of the screen, and
/// the simulation's "left" is the screen's left.
/// </summary>
public partial class BattleView : Node3D
{
    public static readonly Color[] PlayerColours =
    {
        new(0.25f, 0.50f, 0.95f), new(0.90f, 0.25f, 0.20f), new(0.95f, 0.80f, 0.20f), new(0.35f, 0.80f, 0.35f),
        new(0.75f, 0.40f, 0.90f), new(0.95f, 0.55f, 0.15f), new(0.30f, 0.85f, 0.85f), new(0.90f, 0.50f, 0.70f),
    };

    private static readonly string[] BannerNames = { "Vanguard", "Main body", "Reserve" };
    private const int CrowCount = 96;

    private Camera3D _camera = null!;
    private MultiMesh _soldiers = null!;
    private MultiMesh _crows = null!;
    private Node3D _bases = null!;
    private Label3D[] _bannerLabels = System.Array.Empty<Label3D>();

    private Battle? _battle;
    private Vector3[] _previous = System.Array.Empty<Vector3>();
    private Vector3[] _current = System.Array.Empty<Vector3>();
    private Vector3[] _scales = System.Array.Empty<Vector3>();
    private float _previousRing, _currentRing;

    private bool[] _fallen = System.Array.Empty<bool>();
    private Color[] _colours = System.Array.Empty<Color>();
    private bool _labelsShown = true;

    private Vector3 _focus = new(9, 0, 0);
    private float _distance = 108;

    public override void _Ready()
    {
        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = new Color(0.07f, 0.08f, 0.09f),
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.75f, 0.78f, 0.85f),
            AmbientLightEnergy = 0.7f,
        };
        AddChild(new WorldEnvironment { Environment = environment });

        var sun = new DirectionalLight3D { LightEnergy = 1.1f, ShadowEnabled = false };
        AddChild(sun);
        sun.RotationDegrees = new Vector3(-55, -35, 0);

        _camera = new Camera3D { Fov = 42, Far = 600 };
        AddChild(_camera);
        PlaceCamera();

        // The field: muddy ground, a little larger than the ring's starting size.
        var ground = new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 66, BottomRadius = 66, Height = 0.2f, RadialSegments = 96 },
            MaterialOverride = Flat(new Color(0.23f, 0.27f, 0.19f)),
            Position = new Vector3(0, -0.1f, 0),
        };
        AddChild(ground);
        AddChild(Ring(Battle.CentreRadius, new Color(0.36f, 0.40f, 0.30f), 0.12f));

        _bases = new Node3D();
        AddChild(_bases);

        var body = new CapsuleMesh { Radius = 0.4f, Height = 1.5f, RadialSegments = 8, Rings = 2 };
        _soldiers = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            UseColors = true,
            Mesh = body,
        };
        AddChild(new MultiMeshInstance3D
        {
            Multimesh = _soldiers,
            MaterialOverride = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.9f },
        });

        // The ring of crows: a circle of dark birds that closes on the centre.
        _crows = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = new SphereMesh { Radius = 0.55f, Height = 0.7f, RadialSegments = 6, Rings = 3 },
        };
        _crows.InstanceCount = CrowCount;
        AddChild(new MultiMeshInstance3D { Multimesh = _crows, MaterialOverride = Flat(new Color(0.03f, 0.03f, 0.04f)) });
        DrawCrows(Battle.RingStartRadius, 0);
    }

    /// <summary>Where the simulation's (x, y) is in the 3D scene.</summary>
    public static Vector3 ToWorld(FixVec2 position, float height = 0) =>
        new((float)position.X.ToDouble(), height, -(float)position.Y.ToDouble());

    /// <summary>Starts drawing a new battle.</summary>
    public void Begin(Battle battle)
    {
        _battle = battle;
        int count = battle.UnitCount;
        _soldiers.InstanceCount = 0;
        _soldiers.InstanceCount = count;
        _previous = new Vector3[count];
        _current = new Vector3[count];
        _scales = new Vector3[count];
        _fallen = new bool[count];
        _colours = new Color[count];
        _focus = new Vector3(9, 0, 0);
        _distance = 108;
        PlaceCamera();

        var units = battle.Units;
        for (int i = 0; i < count; i++)
        {
            UnitDef def = battle.Defs[units[i].TypeIndex];
            _scales[i] = ScaleOf(def);
            _current[i] = _previous[i] = ToWorld(units[i].Position);
            _colours[i] = ColourOf(units[i].Owner, def);
            _soldiers.SetInstanceColor(i, _colours[i]);
        }
        _currentRing = _previousRing = (float)Battle.RingRadiusAt(battle.Tick).ToDouble();

        foreach (Node child in _bases.GetChildren()) child.QueueFree();
        foreach (Label3D label in _bannerLabels) label.QueueFree();

        for (int p = 0; p < battle.PlayerCount; p++)
        {
            Color colour = PlayerColours[p % PlayerColours.Length];
            Vector3 home = ToWorld(battle.Home(p));
            _bases.AddChild(new MeshInstance3D
            {
                Mesh = new CylinderMesh { TopRadius = 1.6f, BottomRadius = 2.2f, Height = 3.2f, RadialSegments = 12 },
                MaterialOverride = Flat(colour.Darkened(0.35f)),
                Position = home + new Vector3(0, 1.6f, 0),
            });
            Node3D zone = Ring(Battle.ZoneRadius, colour.Darkened(0.2f), 0.14f);
            zone.Position = home;
            _bases.AddChild(zone);
        }

        _bannerLabels = new Label3D[battle.PlayerCount * Battle.BannersPerPlayer];
        for (int b = 0; b < _bannerLabels.Length; b++)
        {
            var label = new Label3D
            {
                Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
                NoDepthTest = true,
                FixedSize = true,
                PixelSize = 0.0006f,
                FontSize = 28,
                OutlineSize = 8,
                                Offset = Vector2.Zero,
                Modulate = PlayerColours[b / Battle.BannersPerPlayer % PlayerColours.Length].Lightened(0.45f),
                OutlineModulate = new Color(0, 0, 0, 0.85f),
            };
            AddChild(label);
            _bannerLabels[b] = label;
        }
        Draw(1);
    }

    /// <summary>Call after every simulation tick so the view knows where things were and are.</summary>
    public void AfterTick()
    {
        if (_battle is null) return;
        var units = _battle.Units;
        for (int i = 0; i < _current.Length; i++)
        {
            _previous[i] = _current[i];
            if (units[i].Alive) _current[i] = ToWorld(units[i].Position);
        }
        _previousRing = _currentRing;
        _currentRing = (float)Battle.RingRadiusAt(_battle.Tick).ToDouble();
    }

    /// <summary>Draws the battle <paramref name="alpha"/> of the way from the last tick to this one.</summary>
    public void Draw(float alpha)
    {
        if (_battle is null) return;
        var units = _battle.Units;
        int banners = _battle.PlayerCount * Battle.BannersPerPlayer;
        var sums = new Vector3[banners];
        var counts = new int[banners];

        for (int i = 0; i < _current.Length; i++)
        {
            if (!units[i].Alive)
            {
                // The dead stay where they fell, flat and dark: a record of where the fight went.
                if (_fallen[i]) continue;
                _fallen[i] = true;
                Vector3 size = _scales[i];
                var lying = new Vector3(size.X * 1.2f, 0.16f, size.Z * 1.2f);
                _soldiers.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(lying), new Vector3(_current[i].X, 0.08f, _current[i].Z)));
                _soldiers.SetInstanceColor(i, _colours[i].Darkened(0.72f));
                continue;
            }
            Vector3 scale = _scales[i];
            Vector3 position = _previous[i].Lerp(_current[i], alpha);
            position.Y = 0.65f * scale.Y;
            _soldiers.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(scale), position));

            int banner = units[i].Owner * Battle.BannersPerPlayer + units[i].Banner;
            sums[banner] += position;
            counts[banner]++;
        }

        for (int b = 0; b < banners; b++)
        {
            Label3D label = _bannerLabels[b];
            // Only the player's own banners are named; the enemy is told apart by colour.
            label.Visible = _labelsShown && counts[b] > 0 && b < Battle.BannersPerPlayer;
            if (!label.Visible) continue;
            Vector3 centre = sums[b] / counts[b];
            // Stacked up the screen so that banners fighting in one place can still be told apart.
            label.Position = new Vector3(centre.X, 4.5f, centre.Z - 3.2f * (b % Battle.BannersPerPlayer));
            label.Text = BannerText(b / Battle.BannersPerPlayer, b % Battle.BannersPerPlayer);
        }

        DrawCrows(Mathf.Lerp(_previousRing, _currentRing, alpha), (float)Time.GetTicksMsec() / 1000f);
    }

    public override void _Process(double delta)
    {
        // Pan with WASD or the arrow keys; zoom with the mouse wheel (see _UnhandledInput).
        var move = Vector3.Zero;
        if (Input.IsKeyPressed(Key.W) || Input.IsKeyPressed(Key.Up)) move.X -= 1;
        if (Input.IsKeyPressed(Key.S) || Input.IsKeyPressed(Key.Down)) move.X += 1;
        if (Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left)) move.Z += 1;
        if (Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right)) move.Z -= 1;
        if (move == Vector3.Zero) return;

        _focus += move * (float)delta * _distance * 0.6f;
        _focus.X = Mathf.Clamp(_focus.X, -60, 60);
        _focus.Z = Mathf.Clamp(_focus.Z, -60, 60);
        PlaceCamera();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } button) return;
        if (button.ButtonIndex == MouseButton.WheelUp) _distance = Mathf.Max(35, _distance * 0.9f);
        else if (button.ButtonIndex == MouseButton.WheelDown) _distance = Mathf.Min(170, _distance * 1.1f);
        else return;
        PlaceCamera();
    }

    private void PlaceCamera()
    {
        // High and behind player 0's base, looking across the field.
        Vector3 offset = new Vector3(0.52f, 0.86f, 0).Normalized() * _distance;
        _camera.LookAtFromPosition(_focus + offset, _focus, Vector3.Up);
    }

    private string BannerText(int owner, int banner)
    {
        BannerState state = _battle!.Banner(owner, banner);
        return $"{BannerNames[banner]}: {Words.Of(state.Order).ToLower()} {Words.Of(state.Direction).ToLower()}";
    }

    /// <summary>Banner names are hidden while a screen covers the field.</summary>
    public void ShowLabels(bool shown)
    {
        _labelsShown = shown;
        foreach (Label3D label in _bannerLabels)
            if (!shown) label.Visible = false;
    }

    private void DrawCrows(float radius, float time)
    {
        for (int i = 0; i < CrowCount; i++)
        {
            float angle = Mathf.Tau * i / CrowCount + time * 0.12f;
            float bob = 2.2f + 0.8f * Mathf.Sin(time * 2.3f + i * 1.7f);
            var position = new Vector3(Mathf.Cos(angle) * radius, bob, Mathf.Sin(angle) * radius);
            _crows.SetInstanceTransform(i, new Transform3D(Basis.Identity.Scaled(new Vector3(1.5f, 0.6f, 0.9f)), position));
        }
    }

    private static Vector3 ScaleOf(UnitDef def) => def.Role switch
    {
        "heavy" => new Vector3(3.2f, 2.6f, 3.2f),
        "shock" => new Vector3(1.4f, 1.3f, 1.4f),
        "line" => new Vector3(1.15f, 1.1f, 1.15f),
        "ranged" => new Vector3(0.8f, 1.05f, 0.8f),
        "caster" => new Vector3(1.0f, 1.5f, 1.0f),
        _ => new Vector3(0.85f, 0.8f, 0.85f),
    };

    /// <summary>The player's colour, shaded by role so a glance tells chaff from line from archers.</summary>
    private static Color ColourOf(int owner, UnitDef def)
    {
        Color colour = PlayerColours[owner % PlayerColours.Length];
        return def.Role switch
        {
            "chaff" => colour.Darkened(0.30f),
            "ranged" => colour.Lightened(0.45f),
            "heavy" => colour.Darkened(0.10f),
            _ => colour,
        };
    }

    private static StandardMaterial3D Flat(Color colour) => new() { AlbedoColor = colour, Roughness = 1 };

    private static MeshInstance3D Ring(float radius, Color colour, float width) => new()
    {
        Mesh = new TorusMesh { InnerRadius = radius - width, OuterRadius = radius + width, Rings = 64, RingSegments = 4 },
        MaterialOverride = Flat(colour),
        Scale = new Vector3(1, 0.15f, 1),
    };
}

/// <summary>The words the game shows for orders, directions and formations.</summary>
public static class Words
{
    public static string Of(Order order) => order switch
    {
        Order.Advance => "Advance",
        Order.Hold => "Hold",
        _ => "Fall back",
    };

    public static string Of(Direction direction) => direction switch
    {
        Direction.Left => "Left",
        Direction.Right => "Right",
        Direction.Ahead => "Ahead",
        _ => "All around",
    };

    public static string Arrow(Direction direction) => direction switch
    {
        Direction.Left => "<",
        Direction.Right => ">",
        Direction.Ahead => "^",
        _ => "o",
    };

    public static string Of(Formation formation) => formation switch
    {
        Formation.Line => "Line",
        Formation.Wedge => "Wedge",
        Formation.ShieldWall => "Shield wall",
        _ => "Loose",
    };

    public static string Shape(string shape) => shape switch
    {
        "graded" => "Graded: 1 to 3 seals",
        "all_or_nothing" => "All or nothing: 4 seals",
        "multi_part" => "Multi-part: 1 seal a part, +1 for all",
        _ => "Campaign: 1 seal each round it advances",
    };

    public static string Lock(string? code) => code switch
    {
        "no_fall_back" => "Locks: you cannot fall back",
        "all_advance_one_direction" => "Locks: every banner must advance in the chosen direction",
        "all_hold_all_around" => "Locks: every banner must hold, facing all around",
        "no_formation_change" => "Locks: formations cannot change during the battle",
        _ => "",
    };
}
