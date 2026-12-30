using System.Numerics;
using System.Runtime.InteropServices;

namespace AnimationEditor.Core.Model;

public sealed class BoneNode
{
    public int Index { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public int ParentIndex { get; set; } = -1;
    public List<int> Children { get; } = new();

    public Vector3 LocalBindPosition { get; set; } = Vector3.Zero;
    public Quaternion LocalBindRotation { get; set; } = Quaternion.Identity;
    public Vector3 LocalBindScale { get; set; } = Vector3.One;

    /// <summary>
    /// Transforms a vertex from mesh bind space into this bone's local space (row-vector convention).
    /// </summary>
    public Matrix4x4 InverseBindMatrix { get; set; } = Matrix4x4.Identity;

    public bool IsSkinnedBone { get; set; }
}

[StructLayout(LayoutKind.Sequential)]
public struct SkinnedVertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 TexCoord;
    public int Bone0, Bone1, Bone2, Bone3;
    public float Weight0, Weight1, Weight2, Weight3;

    public void AddBoneWeight(int boneIndex, float weight)
    {
        if (weight <= 0f) return;

        // Place in first empty slot, or replace smallest weight if larger
        if (Weight0 <= 0f) { Bone0 = boneIndex; Weight0 = weight; return; }
        if (Weight1 <= 0f) { Bone1 = boneIndex; Weight1 = weight; return; }
        if (Weight2 <= 0f) { Bone2 = boneIndex; Weight2 = weight; return; }
        if (Weight3 <= 0f) { Bone3 = boneIndex; Weight3 = weight; return; }

        int minSlot = 0;
        float minW = Weight0;
        if (Weight1 < minW) { minW = Weight1; minSlot = 1; }
        if (Weight2 < minW) { minW = Weight2; minSlot = 2; }
        if (Weight3 < minW) { minW = Weight3; minSlot = 3; }

        if (weight > minW)
        {
            switch (minSlot)
            {
                case 0: Bone0 = boneIndex; Weight0 = weight; break;
                case 1: Bone1 = boneIndex; Weight1 = weight; break;
                case 2: Bone2 = boneIndex; Weight2 = weight; break;
                case 3: Bone3 = boneIndex; Weight3 = weight; break;
            }
        }
    }

    public void NormalizeWeights()
    {
        float sum = Weight0 + Weight1 + Weight2 + Weight3;
        if (sum > 1e-6f)
        {
            float inv = 1f / sum;
            Weight0 *= inv;
            Weight1 *= inv;
            Weight2 *= inv;
            Weight3 *= inv;
        }
        else
        {
            Bone0 = 0;
            Weight0 = 1f;
            Weight1 = Weight2 = Weight3 = 0f;
        }
    }
}

public sealed class RigMesh
{
    public string Name { get; set; } = string.Empty;
    public SkinnedVertex[] Vertices { get; set; } = Array.Empty<SkinnedVertex>();
    public uint[] Indices { get; set; } = Array.Empty<uint>();
    public Vector4 BaseColor { get; set; } = new(0.72f, 0.76f, 0.82f, 1f);
}

/// <summary>
/// Engine-agnostic 3D skeletal rig with optional skinned meshes.
/// </summary>
public sealed class Rig
{
    public string Name { get; set; } = "Untitled Rig";
    public string? SourcePath { get; set; }
    public List<BoneNode> Bones { get; } = new();
    public List<RigMesh> Meshes { get; } = new();

    public Dictionary<string, int> BoneByPath { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> BoneByName { get; } = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _boneByStrippedName = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Bone index used when toggling Root Motion (typically Hips, Pelvis, or Root).
    /// </summary>
    public int RootMotionBoneIndex { get; set; } = -1;

    public Vector3 BoundsMin { get; set; } = new(-0.5f, 0f, -0.5f);
    public Vector3 BoundsMax { get; set; } = new(0.5f, 1.8f, 0.5f);
    public Vector3 BoundsCenter => 0.5f * (BoundsMin + BoundsMax);
    public float BoundsRadius => MathF.Max(0.5f, Vector3.Distance(BoundsMin, BoundsMax) * 0.5f);

    public void RebuildLookupsAndBounds()
    {
        BoneByPath.Clear();
        BoneByName.Clear();
        _boneByStrippedName.Clear();

        for (int i = 0; i < Bones.Count; i++)
        {
            var b = Bones[i];
            b.Index = i;
            b.Children.Clear();
        }

        for (int i = 0; i < Bones.Count; i++)
        {
            var b = Bones[i];
            if (b.ParentIndex >= 0 && b.ParentIndex < Bones.Count)
            {
                Bones[b.ParentIndex].Children.Add(i);
            }
            BoneByPath[b.Path] = i;
            BoneByName.TryAdd(b.Name, i);
            string stripped = StripNamespace(b.Name);
            _boneByStrippedName.TryAdd(stripped, i);
        }

        DetectRootMotionBone();
        ComputeBindPoseBounds();
    }

    /// <summary>
    /// Resolves a bone path or name against this rig using exact path, suffix path, exact name, or namespace-stripped name.
    /// </summary>
    public int ResolveBoneIndex(string pathOrName)
    {
        if (string.IsNullOrWhiteSpace(pathOrName)) return -1;
        if (BoneByPath.TryGetValue(pathOrName, out int idx)) return idx;
        if (BoneByName.TryGetValue(pathOrName, out idx)) return idx;

        int slash = pathOrName.LastIndexOf('/');
        string leaf = slash >= 0 ? pathOrName[(slash + 1)..] : pathOrName;
        if (BoneByName.TryGetValue(leaf, out idx)) return idx;

        string stripped = StripNamespace(leaf);
        if (_boneByStrippedName.TryGetValue(stripped, out idx)) return idx;

        return -1;
    }

    private void DetectRootMotionBone()
    {
        if (Bones.Count == 0)
        {
            RootMotionBoneIndex = -1;
            return;
        }

        // Prefer classic humanoid hips / pelvis / root names
        string[] preferred = ["Hips", "Pelvis", "Root", "mixamorig:Hips", "Bip01 Pelvis", "Bip01", "Armature"];
        foreach (var candidate in preferred)
        {
            int idx = ResolveBoneIndex(candidate);
            if (idx >= 0)
            {
                RootMotionBoneIndex = idx;
                return;
            }
        }

        // Fallback: first bone that has children, or bone 0
        for (int i = 0; i < Bones.Count; i++)
        {
            if (Bones[i].Children.Count > 0)
            {
                RootMotionBoneIndex = i;
                return;
            }
        }
        RootMotionBoneIndex = 0;
    }

    private void ComputeBindPoseBounds()
    {
        Vector3 min = new(float.PositiveInfinity);
        Vector3 max = new(float.NegativeInfinity);
        bool hasPoints = false;

        if (Meshes.Count > 0)
        {
            foreach (var mesh in Meshes)
            {
                foreach (var v in mesh.Vertices)
                {
                    min = Vector3.Min(min, v.Position);
                    max = Vector3.Max(max, v.Position);
                    hasPoints = true;
                }
            }
        }

        if (!hasPoints && Bones.Count > 0)
        {
            var world = new Matrix4x4[Bones.Count];
            for (int i = 0; i < Bones.Count; i++)
            {
                var b = Bones[i];
                var local = Matrix4x4.CreateScale(b.LocalBindScale)
                          * Matrix4x4.CreateFromQuaternion(b.LocalBindRotation)
                          * Matrix4x4.CreateTranslation(b.LocalBindPosition);
                world[i] = b.ParentIndex >= 0 ? local * world[b.ParentIndex] : local;
                var pos = world[i].Translation;
                min = Vector3.Min(min, pos);
                max = Vector3.Max(max, pos);
                hasPoints = true;
            }
        }

        if (hasPoints)
        {
            BoundsMin = min;
            BoundsMax = max;
        }
        else
        {
            BoundsMin = new(-0.5f, 0f, -0.5f);
            BoundsMax = new(0.5f, 1.8f, 0.5f);
        }
    }

    public static string StripNamespace(string name)
    {
        int colon = name.LastIndexOf(':');
        return colon >= 0 && colon + 1 < name.Length ? name[(colon + 1)..] : name;
    }
}
