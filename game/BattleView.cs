using System;
using System.Collections.Generic;
using Crows.Sim;
using Godot;

namespace Crows.Game;

/// <summary>
/// Draws a battle. It only reads the simulation. Every soldier is one instance in a MultiMesh
/// (one mesh per kind of soldier, so foot, horse, archers, monsters and casters can be told
/// apart by shape), moved between its last two simulated positions so motion is smooth at any
/// frame rate.
///
/// The field is drawn from the local player's side: their base is at the bottom of the
/// screen, and the simulation's "left" is the screen's left.
/// </summary>
public partial class BattleView : Node3D
{
    public static readonly Color[] PlayerColours =
    {
        new(0.25f, 0.50f, 0.95f), new(0.90f, 0.25f, 0.20f), new(0.95f, 0.80f, 0.20f), new(0.35f, 0.80f, 0.35f),
        new(0.75f, 0.40f, 0.90f), new(0.95f, 0.55f, 0.15f), new(0.30f, 0.85f, 0.85f), new(0.90f, 0.50f, 0.70f),
    };

    public static readonly string[] BannerNames = { "Vanguard", "Main body", "Reserve" };
    private const int CrowCount = 96;
    private const int Kinds = 7;
    private const int Foot = 0, Mounted = 1, Large = 2, Archer = 3, Caster = 4, Hero = 5, Siege = 6;

    private struct Effect
    {
        public BattleEventKind Kind;
        public Vector3 From, To;
        public Color Colour;
        public float Age;
    }

    private Camera3D _camera = null!;
    private readonly MultiMesh[] _meshes = new MultiMesh[Kinds];
    private MultiMesh _crows = null!;
    private ImmediateMesh _lines = null!;
    private StandardMaterial3D _lineMaterial = null!;
    private Node3D _bases = null!;
    private Label3D[] _bannerLabels = Array.Empty<Label3D>();
    private Label3D[] _baseLabels = Array.Empty<Label3D>();
    private string[] _baseNames = Array.Empty<string>();

    private Battle? _battle;
    private int[] _seatPlayer = Array.Empty<int>();
    private int _localSeat;
    private int _capacity, _known;
    private Vector3[] _previous = Array.Empty<Vector3>();
    private Vector3[] _current = Array.Empty<Vector3>();
    private Vector3[] _scales = Array.Empty<Vector3>();
    private Color[] _colours = Array.Empty<Color>();
    private float[] _yaw = Array.Empty<float>();
    private int[] _kind = Array.Empty<int>();
    private int[] _health = Array.Empty<int>();
    private int[] _fullHealth = Array.Empty<int>();
    private bool[] _fallen = Array.Empty<bool>();
    private bool[] _hidden = Array.Empty<bool>();
    private int _corpsesSeen;
    private readonly List<bool> _corpseGone = new();
    private readonly Dictionary<(long, long), int> _fallenAt = new();
    private readonly List<Effect> _effects = new();
    private float _previousRing, _currentRing;
    private bool _labelsShown = true;
    private double _frame;

    private Vector3 _toHome = new(1, 0, 0);
    private Vector3 _focus = new(9, 0, 0);
    private float _distance = 108;

    public override void _Ready()
    {
        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = Mist,
            AmbientLightSource = Godot.Environment.AmbientSource.Color,
            AmbientLightColor = new Color(0.72f, 0.76f, 0.86f),
            AmbientLightEnergy = 0.62f,
            // The moor fades into mist well before the edge of the ground can be seen.
            FogEnabled = true,
            FogLightColor = Mist,
            FogDensity = 0.0013f,
            FogSkyAffect = 1,
        };
        AddChild(new WorldEnvironment { Environment = environment });

        var sun = new DirectionalLight3D
        {
            LightEnergy = 1.15f,
            LightColor = new Color(1.0f, 0.95f, 0.86f),
            ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel2Splits,
            DirectionalShadowMaxDistance = 320,
            ShadowOpacity = 0.6f,
        };
        AddChild(sun);
        sun.RotationDegrees = new Vector3(-48, -35, 0);

        _camera = new Camera3D { Fov = 42, Far = 600 };
        AddChild(_camera);
        PlaceCamera();

        // The field: muddy ground, a little larger than the ring's starting size.
        // The moor: rough grass as far as the mist, and a paler, trampled field inside it.
        AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = new Vector2(900, 900) },
            MaterialOverride = Ground(new Color(0.13f, 0.17f, 0.11f), new Color(0.22f, 0.25f, 0.15f), 60, 3),
            Position = new Vector3(0, -0.12f, 0),
        });
        AddChild(new MeshInstance3D
        {
            Mesh = new CylinderMesh { TopRadius = 66, BottomRadius = 66, Height = 0.1f, RadialSegments = 96 },
            MaterialOverride = Ground(new Color(0.20f, 0.24f, 0.15f), new Color(0.33f, 0.33f, 0.21f), 9, 11),
            Position = new Vector3(0, -0.05f, 0),
        });
        AddChild(Ring(66, new Color(0.11f, 0.12f, 0.09f), 0.35f));
        AddChild(Ring(Battle.CentreRadius, new Color(0.40f, 0.40f, 0.28f), 0.14f));
        Scatter(Models.Tree(), new Color(0.10f, 0.09f, 0.08f), 150, 72, 190, 1.0f, 2.4f, 1);
        Scatter(Models.Stone(), new Color(0.33f, 0.34f, 0.33f), 60, 69, 150, 0.6f, 1.6f, 2);

        _bases = new Node3D();
        AddChild(_bases);

        Mesh[] shapes =
        {
            Models.Foot(), Models.Mounted(), Models.Monster(), Models.Archer(), Models.Caster(), Models.Hero(), Models.Siege(),
        };
        for (int k = 0; k < Kinds; k++)
        {
            _meshes[k] = new MultiMesh
            {
                TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
                UseColors = true,
                Mesh = shapes[k],
            };
            AddChild(new MultiMeshInstance3D
            {
                Multimesh = _meshes[k],
                MaterialOverride = new StandardMaterial3D { VertexColorUseAsAlbedo = true, Roughness = 0.9f },
            });
        }

        // Arrows, blasts and the like: plain coloured lines, redrawn every frame.
        _lines = new ImmediateMesh();
        _lineMaterial = new StandardMaterial3D
        {
            ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded,
            VertexColorUseAsAlbedo = true,
            Transparency = BaseMaterial3D.TransparencyEnum.Alpha,
        };
        AddChild(new MeshInstance3D { Mesh = _lines, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off });

        // The ring of crows: a circle of dark birds that closes on the centre.
        _crows = new MultiMesh
        {
            TransformFormat = MultiMesh.TransformFormatEnum.Transform3D,
            Mesh = Models.Crow(),
        };
        _crows.InstanceCount = CrowCount;
        AddChild(new MultiMeshInstance3D
        {
            Multimesh = _crows,
            MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color(0.03f, 0.03f, 0.04f), Roughness = 1, CullMode = BaseMaterial3D.CullModeEnum.Disabled },
        });
        DrawCrows(Battle.RingStartRadius, 0);
    }

    /// <summary>Where the simulation's (x, y) is in the 3D scene.</summary>
    public static Vector3 ToWorld(FixVec2 position, float height = 0) =>
        new((float)position.X.ToDouble(), height, -(float)position.Y.ToDouble());

    /// <summary>
    /// Starts drawing a new battle. <paramref name="seatPlayer"/> says which player sits in each
    /// seat, so a player keeps one colour all match. The camera stands behind
    /// <paramref name="localSeat"/>, or behind the first seat when the viewer is not fighting.
    /// </summary>
    public void Begin(Battle battle, int[] seatPlayer, string[] seatNames, int localSeat)
    {
        _battle = battle;
        _seatPlayer = seatPlayer;
        _localSeat = localSeat;
        _baseNames = seatNames;
        _known = 0;
        _capacity = 0;
        _effects.Clear();
        _fallenAt.Clear();
        _corpseGone.Clear();
        _corpsesSeen = 0;
        Grow(battle.UnitCount);
        Learn();

        _toHome = ToWorld(battle.Home(Math.Max(localSeat, 0))).Normalized();
        ResetCamera();
        _currentRing = _previousRing = (float)Battle.RingRadiusAt(battle.Tick).ToDouble();

        foreach (Node child in _bases.GetChildren()) child.QueueFree();
        foreach (Label3D label in _bannerLabels) label.QueueFree();

        _baseLabels = new Label3D[battle.PlayerCount];
        for (int seat = 0; seat < battle.PlayerCount; seat++)
        {
            Color colour = ColourOfSeat(seat);
            Vector3 home = ToWorld(battle.Home(seat));
            Node3D keep = Models.Keep(colour);
            keep.Position = home;
            // The gate looks out over the field.
            keep.Rotation = new Vector3(0, Mathf.Atan2(-home.X, -home.Z), 0);
            _bases.AddChild(keep);
            Node3D zone = Ring(Battle.ZoneRadius, colour.Darkened(0.1f), 0.16f);
            zone.Position = home;
            _bases.AddChild(zone);

            Label3D name = FieldLabel(colour.Lightened(0.5f), 26);
            name.Position = home + new Vector3(0, 9.5f, 0);
            name.Text = seatNames[seat];
            // The viewer knows which keep is theirs: the camera stands behind it.
            name.Visible = seat != localSeat;
            _bases.AddChild(name);
            _baseLabels[seat] = name;
        }

        _bannerLabels = new Label3D[Battle.BannersPerPlayer];
        for (int b = 0; b < _bannerLabels.Length; b++)
        {
            _bannerLabels[b] = FieldLabel(ColourOfSeat(Math.Max(localSeat, 0)).Lightened(0.45f), 28);
            AddChild(_bannerLabels[b]);
        }
        Draw(1);
    }

    /// <summary>Writes a base's health under its owner's name.</summary>
    public void SetBase(int seat, int health)
    {
        if (seat >= 0 && seat < _baseLabels.Length) _baseLabels[seat].Text = $"{_baseNames[seat]}\nbase {Math.Max(0, health)}";
    }

    private Color ColourOfSeat(int seat) => PlayerColours[_seatPlayer[seat] % PlayerColours.Length];

    private static Label3D FieldLabel(Color colour, int size) => new()
    {
        Billboard = BaseMaterial3D.BillboardModeEnum.Enabled,
        NoDepthTest = true,
        FixedSize = true,
        PixelSize = 0.0006f,
        FontSize = size,
        OutlineSize = 8,
        Modulate = colour,
        OutlineModulate = new Color(0, 0, 0, 0.85f),
    };

    /// <summary>Makes room for more soldiers: the dead can rise and new ones can be raised mid-battle.</summary>
    private void Grow(int needed)
    {
        if (needed <= _capacity) return;
        _capacity = needed + 256;
        Array.Resize(ref _previous, _capacity);
        Array.Resize(ref _current, _capacity);
        Array.Resize(ref _scales, _capacity);
        Array.Resize(ref _colours, _capacity);
        Array.Resize(ref _yaw, _capacity);
        Array.Resize(ref _kind, _capacity);
        Array.Resize(ref _health, _capacity);
        Array.Resize(ref _fullHealth, _capacity);
        Array.Resize(ref _fallen, _capacity);
        Array.Resize(ref _hidden, _capacity);

        var nowhere = new Transform3D(Basis.Identity.Scaled(Vector3.One * 0.001f), new Vector3(0, -50, 0));
        foreach (MultiMesh mesh in _meshes)
        {
            mesh.InstanceCount = 0;
            mesh.InstanceCount = _capacity;
            for (int i = 0; i < _capacity; i++) mesh.SetInstanceTransform(i, nowhere);
        }
        // Everything already known has to be put back.
        for (int i = 0; i < _known; i++)
        {
            _meshes[_kind[i]].SetInstanceColor(i, _colours[i]);
            _fallen[i] = false;
        }
    }

    /// <summary>Takes note of soldiers that have appeared since the last look.</summary>
    private void Learn()
    {
        Battle battle = _battle!;
        Grow(battle.UnitCount);
        var units = battle.Units;
        for (int i = _known; i < battle.UnitCount; i++)
        {
            Unit unit = units[i];
            UnitDef def = battle.Defs[unit.TypeIndex];
            bool hero = battle.HeroUnit(unit.Owner) == i;
            _kind[i] = hero ? Hero : KindOf(def);
            _scales[i] = hero ? new Vector3(1.8f, 1.8f, 1.8f) : ScaleOf(def);
            _colours[i] = hero ? ColourOfSeat(unit.Owner).Lightened(0.65f) : ColourOf(ColourOfSeat(unit.Owner), def);
            _current[i] = _previous[i] = ToWorld(unit.Position);
            Vector3 toCentre = -_current[i];
            _yaw[i] = Mathf.Atan2(toCentre.X, toCentre.Z);
            _health[i] = unit.Health;
            _fullHealth[i] = Math.Max(1, unit.Health);
            _fallen[i] = false;
            _hidden[i] = false;
            _meshes[_kind[i]].SetInstanceColor(i, _colours[i]);
        }
        _known = battle.UnitCount;
    }

    /// <summary>Call after every simulation tick so the view knows where things were and are.</summary>
    public void AfterTick()
    {
        if (_battle is null) return;
        Learn();
        var units = _battle.Units;
        for (int i = 0; i < _known; i++)
        {
            _previous[i] = _current[i];
            if (!units[i].Alive) continue;
            _current[i] = ToWorld(units[i].Position);

            Vector3 step = _current[i] - _previous[i];
            if (step.LengthSquared() > 0.0004f) _yaw[i] = Mathf.Atan2(step.X, step.Z);

            if (_fallen[i])
            {
                // Back on its feet: the dead do not always stay down.
                _fallen[i] = false;
                _hidden[i] = false;
                _previous[i] = _current[i];
                _health[i] = -1;
            }
            if (units[i].Health != _health[i])
            {
                // The badly hurt darken, which matters most for the big single creatures.
                _health[i] = units[i].Health;
                _fullHealth[i] = Math.Max(_fullHealth[i], _health[i]);
                float hurt = 1 - _health[i] / (float)_fullHealth[i];
                _meshes[_kind[i]].SetInstanceColor(i, _colours[i].Lerp(new Color(0.25f, 0.02f, 0.02f), hurt * 0.65f));
            }
        }

        // Corpses that were raised or eaten leave the field.
        var corpses = _battle.Corpses;
        for (int c = 0; c < corpses.Length; c++)
        {
            if (c >= _corpseGone.Count) _corpseGone.Add(false);
            if (!corpses[c].Gone || _corpseGone[c]) continue;
            _corpseGone[c] = true;
            var key = (corpses[c].Position.X.Raw, corpses[c].Position.Y.Raw);
            if (_fallenAt.Remove(key, out int unit) && !units[unit].Alive) Hide(unit);
        }

        Listen();
        foreach (BattleEvent e in _battle.Events)
        {
            if (_effects.Count >= 900) break;
            Color colour = e.Kind switch
            {
                BattleEventKind.Shot => ColourOfSeat(e.Owner).Lightened(0.6f),
                BattleEventKind.Blast => new Color(1.0f, 0.6f, 0.2f),
                BattleEventKind.Raise => new Color(0.7f, 0.5f, 1.0f),
                BattleEventKind.Heal => new Color(0.4f, 1.0f, 0.5f),
                _ => Colors.White,
            };
            _effects.Add(new Effect { Kind = e.Kind, From = ToWorld(e.From, 1.3f), To = ToWorld(e.To, 1.0f), Colour = colour });
        }

        _previousRing = _currentRing;
        _currentRing = (float)Battle.RingRadiusAt(_battle.Tick).ToDouble();
    }

    private int _heardAlive = -1;

    /// <summary>Turns what happened this tick into sound: a few voices for the whole field, not one per soldier.</summary>
    private void Listen()
    {
        Battle battle = _battle!;
        int shots = 0, blasts = 0, charges = 0, raises = 0, heals = 0;
        foreach (BattleEvent e in battle.Events)
        {
            switch (e.Kind)
            {
                case BattleEventKind.Shot: shots++; break;
                case BattleEventKind.Blast: blasts++; break;
                case BattleEventKind.Charge: charges++; break;
                case BattleEventKind.Raise: raises++; break;
                default: heals++; break;
            }
        }
        if (shots > 0) Sound.Battle(Cue.Arrow, 0.25f + Math.Min(0.4f, shots * 0.03f), 110);
        if (blasts > 0) Sound.Battle(Cue.Blast, 0.75f, 250);
        if (charges > 0) Sound.Battle(Cue.Charge, 0.7f, 900);
        if (raises > 0) Sound.Battle(Cue.Raise, 0.35f, 1500);
        if (heals > 0) Sound.Battle(Cue.Heal, 0.25f, 1200);

        int alive = 0;
        for (int p = 0; p < battle.PlayerCount; p++) alive += battle.AliveCount(p);
        int fell = _heardAlive - alive;
        if (_heardAlive >= 0 && fell > 0)
        {
            Sound.Battle(Cue.Clash, 0.3f + Math.Min(0.4f, fell * 0.06f), 90);
            if (fell >= 3) Sound.Battle(Cue.Thud, 0.45f, 160);
        }
        _heardAlive = alive;

        if (battle.Tick > 1 && battle.Tick % Battle.BeatTicks == 1) Sound.Battle(Cue.Beat, 0.7f);
        if (battle.Tick == Battle.RingStartTick) Sound.Battle(Cue.Crows, 0.8f);
    }

    private void Hide(int unit)
    {
        _hidden[unit] = true;
        _meshes[_kind[unit]].SetInstanceTransform(unit, new Transform3D(Basis.Identity.Scaled(Vector3.One * 0.001f), new Vector3(0, -50, 0)));
    }

    /// <summary>Draws the battle <paramref name="alpha"/> of the way from the last tick to this one.</summary>
    public void Draw(float alpha)
    {
        if (_battle is null) return;
        var units = _battle.Units;
        var sums = new Vector3[Battle.BannersPerPlayer];
        var counts = new int[Battle.BannersPerPlayer];

        for (int i = 0; i < _known; i++)
        {
            MultiMesh mesh = _meshes[_kind[i]];
            if (!units[i].Alive)
            {
                // The dead stay where they fell, flat and dark: a record of where the fight went.
                if (_fallen[i]) continue;
                _fallen[i] = true;
                if (_hidden[i]) continue;
                // Fallen on its back, a little this way or that.
                var fallen = new Basis(Vector3.Up, _yaw[i] + (i % 7 - 3) * 0.5f) * new Basis(Vector3.Right, -Mathf.Pi / 2);
                float girth = _kind[i] is Large or Siege ? 0.45f : 0.2f;
                mesh.SetInstanceTransform(i, new Transform3D(fallen.Scaled(_scales[i]), new Vector3(_current[i].X, girth * _scales[i].Y, _current[i].Z)));
                mesh.SetInstanceColor(i, _colours[i].Darkened(0.62f));
                _fallenAt[(units[i].Position.X.Raw, units[i].Position.Y.Raw)] = i;
                continue;
            }
            Vector3 scale = _scales[i];
            Vector3 position = _previous[i].Lerp(_current[i], alpha);
            position.Y = 0;
            mesh.SetInstanceTransform(i, new Transform3D(new Basis(Vector3.Up, _yaw[i]).Scaled(scale), position));

            if (units[i].Owner != _localSeat) continue;
            sums[units[i].Banner] += position;
            counts[units[i].Banner]++;
        }

        for (int b = 0; b < _bannerLabels.Length; b++)
        {
            Label3D label = _bannerLabels[b];
            // Only the player's own banners are named; everyone else is told apart by colour.
            label.Visible = _labelsShown && _localSeat >= 0 && counts[b] > 0;
            if (!label.Visible) continue;
            Vector3 centre = sums[b] / counts[b];
            // Stacked up the screen so that banners fighting in one place can still be told apart.
            label.Position = new Vector3(centre.X, 5.5f, centre.Z) - _toHome * (3.2f * b);
            label.Text = BannerText(b);
        }

        DrawEffects();
        DrawCrows(Mathf.Lerp(_previousRing, _currentRing, alpha), (float)Time.GetTicksMsec() / 1000f);
    }

    private void DrawEffects()
    {
        _lines.ClearSurfaces();
        float delta = (float)_frame;
        _frame = 0;
        if (_effects.Count == 0) return;

        _lines.SurfaceBegin(Mesh.PrimitiveType.Lines, _lineMaterial);
        for (int i = _effects.Count - 1; i >= 0; i--)
        {
            Effect e = _effects[i];
            e.Age += delta;
            float life = e.Kind switch { BattleEventKind.Shot => 0.22f, BattleEventKind.Blast => 0.5f, BattleEventKind.Charge => 0.35f, _ => 0.7f };
            if (e.Age >= life)
            {
                _effects[i] = _effects[^1];
                _effects.RemoveAt(_effects.Count - 1);
                continue;
            }
            _effects[i] = e;
            float t = e.Age / life;
            Color colour = e.Colour;
            colour.A = 1 - t * 0.7f;

            switch (e.Kind)
            {
                case BattleEventKind.Shot:
                {
                    // A short streak flying from the shooter to the mark, lifted in the middle.
                    Vector3 head = Arc(e.From, e.To, t), tail = Arc(e.From, e.To, Math.Max(0, t - 0.3f));
                    Line(tail, head, colour);
                    break;
                }
                case BattleEventKind.Blast:
                {
                    float radius = 0.6f + 3.0f * t;
                    for (int s = 0; s < 16; s++)
                    {
                        float a = Mathf.Tau * s / 16, b = Mathf.Tau * (s + 1) / 16;
                        Line(e.To + new Vector3(Mathf.Cos(a), 0, Mathf.Sin(a)) * radius, e.To + new Vector3(Mathf.Cos(b), 0, Mathf.Sin(b)) * radius, colour);
                    }
                    Line(e.To, e.To + Vector3.Up * (4 * (1 - t)), colour);
                    break;
                }
                case BattleEventKind.Charge:
                    Line(e.From, e.To, colour);
                    Line(e.From + Vector3.Up * 0.5f, e.To + Vector3.Up * 0.5f, colour);
                    break;
                default:
                {
                    // Raised and healed: a mark rising from the ground.
                    Vector3 at = new(e.To.X, 0.2f + 3 * t, e.To.Z);
                    Line(at, at + Vector3.Up * 1.4f, colour);
                    Line(at + new Vector3(-0.5f, 0.7f, 0), at + new Vector3(0.5f, 0.7f, 0), colour);
                    break;
                }
            }
        }
        // A surface must hold something.
        Line(Vector3.Zero, Vector3.Zero, Colors.Transparent);
        _lines.SurfaceEnd();
    }

    private static Vector3 Arc(Vector3 from, Vector3 to, float t)
    {
        Vector3 point = from.Lerp(to, t);
        point.Y += from.DistanceTo(to) * 0.12f * 4 * t * (1 - t);
        return point;
    }

    private void Line(Vector3 from, Vector3 to, Color colour)
    {
        _lines.SurfaceSetColor(colour);
        _lines.SurfaceAddVertex(from);
        _lines.SurfaceSetColor(colour);
        _lines.SurfaceAddVertex(to);
    }

    public override void _Process(double delta)
    {
        _frame += delta;

        // Pan with WASD or the arrow keys; zoom with the mouse wheel (see _UnhandledInput).
        var right = new Vector3(_toHome.Z, 0, -_toHome.X);
        var move = Vector3.Zero;
        if (Input.IsKeyPressed(Key.W) || Input.IsKeyPressed(Key.Up)) move -= _toHome;
        if (Input.IsKeyPressed(Key.S) || Input.IsKeyPressed(Key.Down)) move += _toHome;
        if (Input.IsKeyPressed(Key.A) || Input.IsKeyPressed(Key.Left)) move -= right;
        if (Input.IsKeyPressed(Key.D) || Input.IsKeyPressed(Key.Right)) move += right;
        if (move == Vector3.Zero || GetViewport().GuiGetFocusOwner() is LineEdit) return;

        _focus += move * (float)delta * _distance * 0.6f;
        _focus.X = Mathf.Clamp(_focus.X, -60, 60);
        _focus.Z = Mathf.Clamp(_focus.Z, -60, 60);
        PlaceCamera();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (@event is not InputEventMouseButton { Pressed: true } button) return;
        if (button.ButtonIndex == MouseButton.WheelUp) _distance = Mathf.Max(35, _distance * 0.9f);
        else if (button.ButtonIndex == MouseButton.WheelDown) _distance = Mathf.Min(190, _distance * 1.1f);
        else return;
        PlaceCamera();
    }

    /// <summary>Moves the camera to look at a point on the field from a given distance.</summary>
    public void LookAt(Vector3 focus, float distance)
    {
        _focus = focus;
        _distance = distance;
        PlaceCamera();
    }

    /// <summary>Swings the camera around the point it is looking at, for the battle behind the menu.</summary>
    public void Orbit(float radians)
    {
        _toHome = _toHome.Rotated(Vector3.Up, radians);
        PlaceCamera();
    }

    /// <summary>Puts the camera back where a battle starts: the whole field, seen from the viewer's base.</summary>
    public void ResetCamera()
    {
        // Looking a little towards the viewer's own base keeps it clear of the banner cards.
        _focus = _toHome * 17;
        _distance = _battle is not null && _battle.PlayerCount > 2 ? 128 : 108;
        PlaceCamera();
    }

    /// <summary>The middle of the viewer's own army, or of the field if they have none.</summary>
    public Vector3 OwnArmy()
    {
        if (_battle is null || _localSeat < 0) return Vector3.Zero;
        Vector3 sum = Vector3.Zero;
        int count = 0;
        var units = _battle.Units;
        for (int i = 0; i < _known; i++)
        {
            if (!units[i].Alive || units[i].Owner != _localSeat) continue;
            sum += _current[i];
            count++;
        }
        return count == 0 ? Vector3.Zero : sum / count;
    }

    private void PlaceCamera()
    {
        // High and behind the viewer's own base, looking across the field.
        Vector3 offset = (_toHome * 0.52f + Vector3.Up * 0.86f).Normalized() * _distance;
        _camera.LookAtFromPosition(_focus + offset, _focus, Vector3.Up);
    }

    private string BannerText(int banner)
    {
        BannerState state = _battle!.Banner(_localSeat, banner);
        string text = $"{BannerNames[banner]}: {Words.Of(state.Order).ToLower()} {Words.Of(state.Direction).ToLower()}";
        int discipline = _battle.Discipline(_localSeat, banner), bloodlust = _battle.Bloodlust(_localSeat, banner);
        if (discipline > 0) text += $"  discipline {discipline}";
        if (bloodlust > 0) text += $"  bloodlust {bloodlust}";
        return text;
    }

    /// <summary>Names on the field are hidden while a screen covers it.</summary>
    public void ShowLabels(bool shown)
    {
        _labelsShown = shown;
        foreach (Label3D label in _bannerLabels)
            if (!shown) label.Visible = false;
        for (int seat = 0; seat < _baseLabels.Length; seat++) _baseLabels[seat].Visible = shown && seat != _localSeat;
    }

    private void DrawCrows(float radius, float time)
    {
        for (int i = 0; i < CrowCount; i++)
        {
            float angle = Mathf.Tau * i / CrowCount + time * 0.12f;
            float bob = 2.2f + 0.8f * Mathf.Sin(time * 2.3f + i * 1.7f);
            var position = new Vector3(Mathf.Cos(angle) * radius, bob + 1.5f, Mathf.Sin(angle) * radius);
            // Nose along the circle, rocking from wing to wing.
            var flight = new Basis(Vector3.Up, -angle) * new Basis(Vector3.Forward, 0.45f * Mathf.Sin(time * 5 + i * 2.1f));
            _crows.SetInstanceTransform(i, new Transform3D(flight.Scaled(Vector3.One * 1.7f), position));
        }
    }

    private static int KindOf(UnitDef def) =>
        def.Id == "trebuchet" ? Siege :
        def.Role == "heavy" ? Large :
        Array.IndexOf(def.Tags, "mounted") >= 0 ? Mounted :
        def.Role == "ranged" ? Archer :
        def.Role == "caster" ? Caster : Foot;

    private static Vector3 ScaleOf(UnitDef def) => 1.25f * (def.Role switch
    {
        "heavy" => def.Id == "trebuchet" ? new Vector3(2.2f, 2.2f, 2.2f) : new Vector3(3.0f, 3.0f, 3.0f),
        "shock" => new Vector3(1.0f, 1.0f, 1.0f),
        "line" => new Vector3(1.2f, 1.2f, 1.2f),
        "ranged" => new Vector3(1.0f, 1.0f, 1.0f),
        "caster" => new Vector3(1.25f, 1.25f, 1.25f),
        _ => new Vector3(0.95f, 0.95f, 0.95f),
    });

    /// <summary>The player's colour, shaded by role so a glance tells chaff from line from archers.</summary>
    private static Color ColourOf(Color colour, UnitDef def) => def.Role switch
    {
        "chaff" => colour.Darkened(0.18f),
        "ranged" => colour.Lightened(0.30f),
        "caster" => colour.Lightened(0.50f),
        "line" => colour.Lightened(0.08f),
        _ => colour.Lightened(0.04f),
    };

    private static readonly Color Mist = new(0.20f, 0.23f, 0.26f);

    private static StandardMaterial3D Flat(Color colour) => new() { AlbedoColor = colour, Roughness = 1 };

    /// <summary>Mottled ground: a noise pattern between two colours, repeated across the mesh.</summary>
    private static StandardMaterial3D Ground(Color low, Color high, float repeats, int seed)
    {
        var ramp = new Gradient();
        ramp.SetColor(0, low);
        ramp.SetColor(1, high);
        var noise = new NoiseTexture2D
        {
            Width = 512,
            Height = 512,
            Seamless = true,
            ColorRamp = ramp,
            Noise = new FastNoiseLite { Seed = seed, Frequency = 0.012f, FractalOctaves = 5, NoiseType = FastNoiseLite.NoiseTypeEnum.SimplexSmooth },
        };
        return new StandardMaterial3D { AlbedoTexture = noise, Roughness = 1, Uv1Scale = new Vector3(repeats, repeats, 1) };
    }

    /// <summary>Strews one model around the outside of the field. Decoration only: nothing in the game knows it is there.</summary>
    private void Scatter(Mesh mesh, Color colour, int count, float from, float to, float small, float large, int seed)
    {
        var random = new System.Random(seed);
        var many = new MultiMesh { TransformFormat = MultiMesh.TransformFormatEnum.Transform3D, Mesh = mesh, InstanceCount = count };
        for (int i = 0; i < count; i++)
        {
            double angle = random.NextDouble() * Math.PI * 2;
            // Thick near the field, thinning out toward the mist.
            double distance = from + (to - from) * Math.Pow(random.NextDouble(), 1.6);
            float size = small + (large - small) * (float)random.NextDouble();
            var basis = new Basis(Vector3.Up, (float)(random.NextDouble() * Math.PI * 2)).Scaled(Vector3.One * size);
            many.SetInstanceTransform(i, new Transform3D(basis, new Vector3((float)(Math.Cos(angle) * distance), 0, (float)(Math.Sin(angle) * distance))));
        }
        AddChild(new MultiMeshInstance3D { Multimesh = many, MaterialOverride = Flat(colour) });
    }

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

    public static string ShapeName(string shape) => shape switch
    {
        "graded" => "a graded mission",
        "all_or_nothing" => "an all-or-nothing mission",
        "multi_part" => "a multi-part mission",
        _ => "a campaign",
    };

    public static string Lock(string? code) => code switch
    {
        "no_fall_back" => "Locks: you cannot fall back",
        "all_advance_one_direction" => "Locks: every banner must advance in the chosen direction",
        "all_hold_all_around" => "Locks: every banner must hold, facing all around",
        "no_formation_change" => "Locks: formations cannot change during the battle",
        _ => "",
    };

    public static string Faction(string faction) => faction switch
    {
        "crown" => "Crown",
        "grave" => "Grave",
        "horde" => "Horde",
        _ => faction,
    };

    public static string FactionRule(string faction) => faction switch
    {
        "crown" => "Discipline: a banner that keeps its formation hits harder and shrugs off more with each beat, until it changes formation or loses half its squads.",
        "grave" => "Harvest: each beat your banners raise nearby corpses as bone thralls.",
        "horde" => "Bloodlust: each enemy squad a banner destroys makes it faster and fiercer; holding lets it drain.",
        _ => "",
    };
}
