using System.Numerics;

namespace AnimationEditor.Viewport;

public readonly record struct SimpleVertex(Vector3 Position, Vector3 Normal);

/// <summary>
/// Builds unit 3D geometry primitives (octahedral bones & icosphere joints) for crisp lit skeleton visualization.
/// </summary>
public static class PrimitiveMeshBuilder
{
    /// <summary>
    /// Creates a Blender/Maya-style tapered octahedral bone extending from (0,0,0) to (0,1,0) with flat face normals.
    /// </summary>
    public static (SimpleVertex[] Vertices, uint[] Indices) CreateOctahedralBone(float width = 0.11f, float waistY = 0.18f)
    {
        var baseTip = new Vector3(0f, 0f, 0f);
        var endTip = new Vector3(0f, 1f, 0f);
        var p0 = new Vector3(-width, waistY, -width);
        var p1 = new Vector3(width, waistY, -width);
        var p2 = new Vector3(width, waistY, width);
        var p3 = new Vector3(-width, waistY, width);

        var verts = new List<SimpleVertex>(24);
        var inds = new List<uint>(24);

        void AddTri(Vector3 a, Vector3 b, Vector3 c)
        {
            var n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
            uint start = (uint)verts.Count;
            verts.Add(new SimpleVertex(a, n));
            verts.Add(new SimpleVertex(b, n));
            verts.Add(new SimpleVertex(c, n));
            inds.Add(start);
            inds.Add(start + 1);
            inds.Add(start + 2);
        }

        // Bottom pyramid (base -> waist)
        AddTri(baseTip, p1, p0);
        AddTri(baseTip, p2, p1);
        AddTri(baseTip, p3, p2);
        AddTri(baseTip, p0, p3);

        // Top pyramid (waist -> endTip)
        AddTri(p0, p1, endTip);
        AddTri(p1, p2, endTip);
        AddTri(p2, p3, endTip);
        AddTri(p3, p0, endTip);

        return (verts.ToArray(), inds.ToArray());
    }

    /// <summary>
    /// Creates a smooth UV sphere of radius 1 centered at origin for joint visualization.
    /// </summary>
    public static (SimpleVertex[] Vertices, uint[] Indices) CreateSphere(int stacks = 10, int slices = 14)
    {
        var verts = new List<SimpleVertex>();
        var inds = new List<uint>();

        for (int i = 0; i <= stacks; i++)
        {
            float v = (float)i / stacks;
            float phi = v * MathF.PI;
            float y = MathF.Cos(phi);
            float r = MathF.Sin(phi);

            for (int j = 0; j <= slices; j++)
            {
                float u = (float)j / slices;
                float theta = u * MathF.PI * 2f;
                var pos = new Vector3(r * MathF.Cos(theta), y, r * MathF.Sin(theta));
                verts.Add(new SimpleVertex(pos, Vector3.Normalize(pos)));
            }
        }

        int ring = slices + 1;
        for (int i = 0; i < stacks; i++)
        {
            for (int j = 0; j < slices; j++)
            {
                uint a = (uint)(i * ring + j);
                uint b = (uint)((i + 1) * ring + j);
                uint c = (uint)((i + 1) * ring + j + 1);
                uint d = (uint)(i * ring + j + 1);

                inds.Add(a); inds.Add(b); inds.Add(d);
                inds.Add(b); inds.Add(c); inds.Add(d);
            }
        }

        return (verts.ToArray(), inds.ToArray());
    }

    /// <summary>
    /// Creates a unit cube centered at origin ([-0.5, 0.5]^3) with crisp flat face normals.
    /// </summary>
    public static (SimpleVertex[] Vertices, uint[] Indices) CreateBox()
    {
        var verts = new List<SimpleVertex>(24);
        var inds = new List<uint>(36);

        void AddFace(Vector3 n, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            uint s = (uint)verts.Count;
            verts.Add(new SimpleVertex(a, n));
            verts.Add(new SimpleVertex(b, n));
            verts.Add(new SimpleVertex(c, n));
            verts.Add(new SimpleVertex(d, n));
            inds.Add(s); inds.Add(s + 1); inds.Add(s + 2);
            inds.Add(s); inds.Add(s + 2); inds.Add(s + 3);
        }

        const float h = 0.5f;
        AddFace(Vector3.UnitZ, new(-h, -h, h), new(h, -h, h), new(h, h, h), new(-h, h, h));
        AddFace(-Vector3.UnitZ, new(h, -h, -h), new(-h, -h, -h), new(-h, h, -h), new(h, h, -h));
        AddFace(Vector3.UnitX, new(h, -h, h), new(h, -h, -h), new(h, h, -h), new(h, h, h));
        AddFace(-Vector3.UnitX, new(-h, -h, -h), new(-h, -h, h), new(-h, h, h), new(-h, h, -h));
        AddFace(Vector3.UnitY, new(-h, h, h), new(h, h, h), new(h, h, -h), new(-h, h, -h));
        AddFace(-Vector3.UnitY, new(-h, -h, -h), new(h, -h, -h), new(h, -h, h), new(-h, -h, h));

        return (verts.ToArray(), inds.ToArray());
    }

    /// <summary>
    /// Creates a capped unit cylinder along +Y from Y=0 to Y=1 with radius 1.
    /// </summary>
    public static (SimpleVertex[] Vertices, uint[] Indices) CreateCylinder(int slices = 14)
    {
        var verts = new List<SimpleVertex>();
        var inds = new List<uint>();

        for (int i = 0; i <= slices; i++)
        {
            float theta = (i / (float)slices) * MathF.PI * 2f;
            float cx = MathF.Cos(theta);
            float sz = MathF.Sin(theta);
            var n = new Vector3(cx, 0f, sz);
            verts.Add(new SimpleVertex(new Vector3(cx, 0f, sz), n));
            verts.Add(new SimpleVertex(new Vector3(cx, 1f, sz), n));
        }

        for (int i = 0; i < slices; i++)
        {
            uint a = (uint)(i * 2);
            uint b = a + 1;
            uint c = a + 2;
            uint d = a + 3;
            inds.Add(a); inds.Add(c); inds.Add(b);
            inds.Add(b); inds.Add(c); inds.Add(d);
        }

        return (verts.ToArray(), inds.ToArray());
    }
}
