using System.Collections.Generic;
using Godot;

namespace Crows.Game;

/// <summary>
/// The figures on the field, built in code from a handful of simple solids. Each is one mesh
/// so a whole army can be drawn as one MultiMesh. A figure stands on the ground at its
/// origin and faces +Z. Its parts carry a shade of grey as vertex colour, which the
/// soldier's own colour is multiplied by: bodies take the player's colour, weapons and
/// horses come out darker, heads and flags brighter.
/// </summary>
public static class Models
{
    private sealed class Builder
    {
        private readonly List<Vector3> _vertices = new(), _normals = new();
        private readonly List<Color> _colours = new();
        private readonly List<int> _indices = new();

        public Builder Add(Mesh mesh, Transform3D place, float shade)
        {
            var arrays = mesh.SurfaceGetArrays(0);
            Vector3[] vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            Vector3[] normals = arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
            int[] indices = arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
            int first = _vertices.Count;
            var colour = new Color(shade, shade, shade);
            for (int i = 0; i < vertices.Length; i++)
            {
                _vertices.Add(place * vertices[i]);
                _normals.Add((place.Basis * normals[i]).Normalized());
                _colours.Add(colour);
            }
            foreach (int index in indices) _indices.Add(first + index);
            return this;
        }

        public Builder Box(float x, float y, float z, Vector3 at, float shade, Vector3? turn = null) =>
            Add(new BoxMesh { Size = new Vector3(x, y, z) }, Place(at, turn), shade);

        /// <summary>An upright cylinder or cone, <paramref name="at"/> its middle.</summary>
        public Builder Rod(float top, float bottom, float height, Vector3 at, float shade, Vector3? turn = null, int sides = 6) =>
            Add(new CylinderMesh { TopRadius = top, BottomRadius = bottom, Height = height, RadialSegments = sides, Rings = 1 }, Place(at, turn), shade);

        public Builder Ball(float radius, Vector3 at, float shade, Vector3? stretch = null) =>
            Add(new SphereMesh { Radius = radius, Height = radius * 2, RadialSegments = 7, Rings = 4 },
                new Transform3D(Basis.Identity.Scaled(stretch ?? Vector3.One), at), shade);

        private static Transform3D Place(Vector3 at, Vector3? turnDegrees)
        {
            Vector3 turn = (turnDegrees ?? Vector3.Zero) * (Mathf.Pi / 180);
            return new Transform3D(Basis.FromEuler(turn), at);
        }

        public ArrayMesh Build()
        {
            var arrays = new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex] = _vertices.ToArray();
            arrays[(int)Mesh.ArrayType.Normal] = _normals.ToArray();
            arrays[(int)Mesh.ArrayType.Color] = _colours.ToArray();
            arrays[(int)Mesh.ArrayType.Index] = _indices.ToArray();
            var mesh = new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
            return mesh;
        }
    }

    private static Vector3 V(float x, float y, float z) => new(x, y, z);

    /// <summary>A foot soldier with spear and round shield.</summary>
    public static Mesh Foot() => new Builder()
        .Rod(0.19f, 0.29f, 0.80f, V(0, 0.42f, 0), 0.82f)
        .Ball(0.18f, V(0, 1.02f, 0), 1.0f)
        .Rod(0.26f, 0.26f, 0.06f, V(0.20f, 0.58f, 0.24f), 0.55f, V(90, 0, 0), 8)
        .Rod(0.022f, 0.022f, 1.75f, V(-0.27f, 0.88f, 0.10f), 0.30f, null, 4)
        .Rod(0.0f, 0.05f, 0.20f, V(-0.27f, 1.85f, 0.10f), 1.0f, null, 4)
        .Build();

    /// <summary>An archer: slighter, hooded, bow in hand.</summary>
    public static Mesh Archer() => new Builder()
        .Rod(0.16f, 0.25f, 0.78f, V(0, 0.41f, 0), 0.80f)
        .Ball(0.165f, V(0, 0.98f, 0), 1.0f)
        .Rod(0.0f, 0.19f, 0.26f, V(0, 1.17f, -0.02f), 0.55f)
        .Rod(0.02f, 0.02f, 1.15f, V(-0.24f, 0.75f, 0.26f), 0.32f, V(8, 0, 0), 4)
        .Box(0.12f, 0.42f, 0.10f, V(0.08f, 0.70f, -0.22f), 0.40f, V(0, 0, 18))
        .Build();

    /// <summary>A rider on a horse with a couched lance.</summary>
    public static Mesh Mounted() => new Builder()
        .Box(0.44f, 0.50f, 1.30f, V(0, 0.78f, 0), 0.55f)
        .Box(0.24f, 0.56f, 0.30f, V(0, 1.12f, 0.62f), 0.55f, V(-28, 0, 0))
        .Box(0.20f, 0.22f, 0.44f, V(0, 1.36f, 0.86f), 0.50f, V(18, 0, 0))
        .Box(0.10f, 0.56f, 0.10f, V(0.15f, 0.28f, 0.50f), 0.42f)
        .Box(0.10f, 0.56f, 0.10f, V(-0.15f, 0.28f, 0.50f), 0.42f)
        .Box(0.10f, 0.56f, 0.10f, V(0.15f, 0.28f, -0.50f), 0.42f)
        .Box(0.10f, 0.56f, 0.10f, V(-0.15f, 0.28f, -0.50f), 0.42f)
        .Box(0.08f, 0.40f, 0.08f, V(0, 0.80f, -0.70f), 0.38f, V(25, 0, 0))
        .Rod(0.16f, 0.22f, 0.60f, V(0, 1.32f, -0.08f), 0.92f)
        .Ball(0.16f, V(0, 1.78f, -0.08f), 1.0f)
        .Rod(0.022f, 0.03f, 2.30f, V(0.27f, 1.30f, 0.55f), 0.30f, V(78, 0, 0), 4)
        .Build();

    /// <summary>A troll or colossus: hunched, long-armed, club in hand.</summary>
    public static Mesh Monster() => new Builder()
        .Rod(0.14f, 0.18f, 0.50f, V(0.19f, 0.25f, 0), 0.70f)
        .Rod(0.14f, 0.18f, 0.50f, V(-0.19f, 0.25f, 0), 0.70f)
        .Ball(0.44f, V(0, 0.86f, 0.02f), 0.86f, V(1.0f, 1.05f, 0.8f))
        .Ball(0.20f, V(0, 1.36f, 0.14f), 1.0f)
        .Rod(0.10f, 0.14f, 0.80f, V(0.52f, 0.74f, 0.10f), 0.76f, V(-12, 0, -10))
        .Rod(0.10f, 0.14f, 0.80f, V(-0.52f, 0.74f, 0.10f), 0.76f, V(-12, 0, 10))
        .Rod(0.13f, 0.06f, 0.95f, V(0.58f, 0.62f, 0.52f), 0.32f, V(65, 0, 0))
        .Build();

    /// <summary>A trebuchet: frame, throwing arm and counterweight.</summary>
    public static Mesh Siege() => new Builder()
        .Box(0.90f, 0.10f, 1.50f, V(0, 0.10f, 0), 0.42f)
        .Box(0.08f, 1.10f, 0.08f, V(0.36f, 0.62f, 0.18f), 0.50f, V(-16, 0, 0))
        .Box(0.08f, 1.10f, 0.08f, V(0.36f, 0.62f, -0.18f), 0.50f, V(16, 0, 0))
        .Box(0.08f, 1.10f, 0.08f, V(-0.36f, 0.62f, 0.18f), 0.50f, V(-16, 0, 0))
        .Box(0.08f, 1.10f, 0.08f, V(-0.36f, 0.62f, -0.18f), 0.50f, V(16, 0, 0))
        .Box(0.80f, 0.07f, 0.07f, V(0, 1.14f, 0), 0.35f)
        .Box(0.09f, 0.09f, 2.10f, V(0, 1.30f, -0.35f), 0.62f, V(28, 0, 0))
        .Box(0.34f, 0.34f, 0.34f, V(0, 0.82f, 0.42f), 0.28f)
        .Rod(0.22f, 0.22f, 0.10f, V(0.50f, 0.22f, 0.55f), 0.34f, V(0, 0, 90), 8)
        .Rod(0.22f, 0.22f, 0.10f, V(-0.50f, 0.22f, 0.55f), 0.34f, V(0, 0, 90), 8)
        .Rod(0.22f, 0.22f, 0.10f, V(0.50f, 0.22f, -0.55f), 0.34f, V(0, 0, 90), 8)
        .Rod(0.22f, 0.22f, 0.10f, V(-0.50f, 0.22f, -0.55f), 0.34f, V(0, 0, 90), 8)
        .Build();

    /// <summary>A caster: long robe, pointed hat, staff with a bright head.</summary>
    public static Mesh Caster() => new Builder()
        .Rod(0.11f, 0.36f, 1.00f, V(0, 0.50f, 0), 0.85f)
        .Ball(0.165f, V(0, 1.10f, 0), 1.0f)
        .Rod(0.0f, 0.22f, 0.50f, V(0, 1.42f, 0), 0.55f)
        .Rod(0.30f, 0.30f, 0.03f, V(0, 1.19f, 0), 0.50f, null, 8)
        .Rod(0.025f, 0.025f, 1.75f, V(0.30f, 0.88f, 0.10f), 0.30f, null, 4)
        .Ball(0.10f, V(0.30f, 1.82f, 0.10f), 1.0f)
        .Build();

    /// <summary>A hero: a big armoured figure with a cloak, carrying a standard.</summary>
    public static Mesh Hero() => new Builder()
        .Rod(0.24f, 0.33f, 0.90f, V(0, 0.47f, 0), 0.80f)
        .Box(0.62f, 0.16f, 0.30f, V(0, 0.92f, 0), 0.95f)
        .Ball(0.19f, V(0, 1.16f, 0), 1.0f)
        .Rod(0.0f, 0.07f, 0.28f, V(0, 1.44f, 0), 1.0f, null, 4)
        .Box(0.56f, 0.85f, 0.05f, V(0, 0.58f, -0.24f), 0.45f, V(-10, 0, 0))
        .Rod(0.025f, 0.025f, 2.50f, V(-0.34f, 1.25f, -0.05f), 0.30f, null, 4)
        .Box(0.03f, 0.46f, 0.70f, V(-0.34f, 2.24f, -0.42f), 1.0f)
        .Build();

    /// <summary>A crow on the wing, facing +Z.</summary>
    public static Mesh Crow() => new Builder()
        .Ball(0.22f, V(0, 0, 0), 1.0f, V(0.8f, 0.7f, 2.2f))
        .Box(0.95f, 0.03f, 0.42f, V(0.52f, 0.12f, 0.05f), 1.0f, V(0, 0, 16))
        .Box(0.95f, 0.03f, 0.42f, V(-0.52f, 0.12f, 0.05f), 1.0f, V(0, 0, -16))
        .Rod(0.0f, 0.06f, 0.25f, V(0, -0.02f, 0.58f), 1.0f, V(90, 0, 0), 4)
        .Box(0.26f, 0.02f, 0.32f, V(0, 0.0f, -0.52f), 1.0f)
        .Build();

    /// <summary>A bare, dead tree for the edge of the field.</summary>
    public static Mesh Tree() => new Builder()
        .Rod(0.12f, 0.26f, 3.2f, V(0, 1.6f, 0), 0.9f, null, 5)
        .Rod(0.04f, 0.10f, 1.8f, V(0.50f, 2.9f, 0), 0.9f, V(0, 0, -38), 4)
        .Rod(0.04f, 0.10f, 1.6f, V(-0.42f, 3.2f, 0.15f), 0.9f, V(12, 0, 34), 4)
        .Rod(0.03f, 0.08f, 1.4f, V(0.05f, 3.7f, -0.35f), 0.9f, V(-30, 0, 4), 4)
        .Rod(0.02f, 0.05f, 0.9f, V(0.95f, 3.75f, 0), 0.9f, V(0, 0, -12), 4)
        .Build();

    /// <summary>A standing stone.</summary>
    public static Mesh Stone() => new Builder()
        .Box(0.9f, 1.7f, 0.6f, V(0, 0.8f, 0), 1.0f, V(4, 20, 6))
        .Box(0.7f, 0.5f, 0.6f, V(0.7f, 0.22f, 0.2f), 0.85f, V(0, 40, 12))
        .Build();

    /// <summary>A player's base: a stone keep flying their colour.</summary>
    public static Node3D Keep(Color colour)
    {
        var keep = new Node3D();
        var stone = new StandardMaterial3D { AlbedoColor = new Color(0.42f, 0.41f, 0.40f).Lerp(colour, 0.12f), Roughness = 1 };
        var dark = new StandardMaterial3D { AlbedoColor = new Color(0.16f, 0.14f, 0.12f), Roughness = 1 };
        var cloth = new StandardMaterial3D { AlbedoColor = colour, Roughness = 0.9f, CullMode = BaseMaterial3D.CullModeEnum.Disabled };

        void Part(Mesh mesh, Material material, Vector3 at, Vector3? turn = null)
        {
            var part = new MeshInstance3D { Mesh = mesh, MaterialOverride = material, Position = at };
            if (turn is { } degrees) part.RotationDegrees = degrees;
            keep.AddChild(part);
        }

        Part(new CylinderMesh { TopRadius = 1.9f, BottomRadius = 2.3f, Height = 3.6f, RadialSegments = 10 }, stone, V(0, 1.8f, 0));
        Part(new CylinderMesh { TopRadius = 2.15f, BottomRadius = 2.15f, Height = 0.35f, RadialSegments = 10 }, stone, V(0, 3.75f, 0));
        for (int i = 0; i < 10; i += 2)
        {
            float angle = Mathf.Tau * i / 10;
            Part(new BoxMesh { Size = V(0.75f, 0.6f, 0.45f) }, stone, V(Mathf.Cos(angle) * 1.92f, 4.2f, Mathf.Sin(angle) * 1.92f), V(0, -Mathf.RadToDeg(angle) + 90, 0));
        }
        Part(new BoxMesh { Size = V(0.9f, 1.5f, 0.2f) }, dark, V(0, 0.75f, 2.12f));
        // The owner's colour: a painted band under the battlements, hangings on the wall and a big flag.
        Part(new CylinderMesh { TopRadius = 2.02f, BottomRadius = 2.10f, Height = 0.7f, RadialSegments = 10 }, cloth, V(0, 3.1f, 0));
        Part(new BoxMesh { Size = V(0.8f, 1.8f, 0.06f) }, cloth, V(1.15f, 1.9f, 1.83f), V(-6, 30, 0));
        Part(new BoxMesh { Size = V(0.8f, 1.8f, 0.06f) }, cloth, V(-1.15f, 1.9f, 1.83f), V(-6, -30, 0));
        Part(new CylinderMesh { TopRadius = 0.07f, BottomRadius = 0.07f, Height = 4.4f, RadialSegments = 5 }, dark, V(0, 6.1f, 0));
        Part(new BoxMesh { Size = V(3.0f, 1.7f, 0.05f) }, cloth, V(1.55f, 7.4f, 0));
        return keep;
    }
}
