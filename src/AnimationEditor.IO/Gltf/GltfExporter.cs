using System.Numerics;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;

namespace AnimationEditor.IO.Gltf;

/// <summary>
/// Exports canonical Rig (skeleton + optional skinned meshes) and AnimationClip to universal glTF 2.0 / GLB.
/// Compatible with Unity (glTFast), Godot, Unreal Engine, and Blender.
/// </summary>
public sealed class GltfExporter : IAnimationExporter
{
    public string FormatName => "Universal glTF / GLB (.glb)";
    public string DefaultExtension => ".glb";

    public void Export(Rig rig, AnimationClip clip, string filePath)
    {
        Export(rig, [clip], filePath);
    }

    public void Export(Rig rig, IReadOnlyList<AnimationClip> clips, string filePath)
    {
        var model = ModelRoot.CreateModel();
        var scene = model.UseScene(string.IsNullOrWhiteSpace(rig.Name) ? "Scene" : rig.Name);

        // 1. Build bone node hierarchy
        var gltfNodes = new Node[rig.Bones.Count];
        for (int i = 0; i < rig.Bones.Count; i++)
        {
            var bone = rig.Bones[i];
            Node node = bone.ParentIndex >= 0 && bone.ParentIndex < i
                ? gltfNodes[bone.ParentIndex].CreateNode(bone.Name)
                : scene.CreateNode(bone.Name);

            node.LocalTransform = new AffineTransform(
                bone.LocalBindScale,
                Quaternion.Normalize(bone.LocalBindRotation),
                bone.LocalBindPosition);

            gltfNodes[i] = node;
        }

        // 2. Build optional skinned meshes
        if (rig.Meshes.Count > 0 && rig.Bones.Count > 0)
        {
            var matBuilder = new MaterialBuilder("StudioClay")
                .WithMetallicRoughnessShader()
                .WithBaseColor(new Vector4(0.75f, 0.78f, 0.84f, 1f))
                .WithMetallicRoughness(0.05f, 0.65f);

            var skin = model.CreateSkin("RigSkin");
            var jointBindings = new (Node Joint, Matrix4x4 InverseBindMatrix)[rig.Bones.Count];
            for (int i = 0; i < rig.Bones.Count; i++)
            {
                jointBindings[i] = (gltfNodes[i], rig.Bones[i].InverseBindMatrix);
            }
            skin.BindJoints(jointBindings);

            foreach (var rigMesh in rig.Meshes)
            {
                if (rigMesh.Vertices.Length == 0 || rigMesh.Indices.Length < 3) continue;

                var mb = new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4>(rigMesh.Name);
                var prim = mb.UsePrimitive(matBuilder);

                for (int t = 0; t + 2 < rigMesh.Indices.Length; t += 3)
                {
                    var va = MakeGltfVertex(rigMesh.Vertices[rigMesh.Indices[t]]);
                    var vb = MakeGltfVertex(rigMesh.Vertices[rigMesh.Indices[t + 1]]);
                    var vc = MakeGltfVertex(rigMesh.Vertices[rigMesh.Indices[t + 2]]);
                    prim.AddTriangle(va, vb, vc);
                }

                var meshNode = scene.CreateNode(rigMesh.Name);
                meshNode.Mesh = model.CreateMesh(mb);
                meshNode.Skin = skin;
            }
        }

        // 3. Export animation clips
        foreach (var clip in clips)
        {
            var anim = model.UseAnimation(string.IsNullOrWhiteSpace(clip.Name) ? "Clip" : clip.Name);
            float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;

            foreach (var track in clip.Tracks)
            {
                int boneIdx = rig.ResolveBoneIndex(track.BonePath);
                if (boneIdx < 0 || boneIdx >= gltfNodes.Length) continue;
                var node = gltfNodes[boneIdx];
                var bind = rig.Bones[boneIdx];

                if (track.HasPosition)
                {
                    var times = CollectSampleTimes(clip.Duration, fps, track.PosX, track.PosY, track.PosZ);
                    var dict = new Dictionary<float, Vector3>(times.Count);
                    foreach (float t in times)
                        dict[t] = track.EvaluatePosition(t, bind.LocalBindPosition);
                    anim.CreateTranslationChannel(node, dict);
                }

                if (track.HasRotation)
                {
                    var times = CollectSampleTimes(clip.Duration, fps, track.RotX, track.RotY, track.RotZ, track.RotW);
                    var dict = new Dictionary<float, Quaternion>(times.Count);
                    foreach (float t in times)
                        dict[t] = Quaternion.Normalize(track.EvaluateRotation(t, bind.LocalBindRotation));
                    anim.CreateRotationChannel(node, dict);
                }

                if (track.HasScale)
                {
                    var times = CollectSampleTimes(clip.Duration, fps, track.ScaleX, track.ScaleY, track.ScaleZ);
                    var dict = new Dictionary<float, Vector3>(times.Count);
                    foreach (float t in times)
                        dict[t] = track.EvaluateScale(t, bind.LocalBindScale);
                    anim.CreateScaleChannel(node, dict);
                }
            }
        }

        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        if (ext == ".gltf")
            model.SaveGLTF(filePath);
        else
            model.SaveGLB(filePath);
    }

    private static VertexBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4> MakeGltfVertex(in SkinnedVertex v)
    {
        var n = v.Normal.LengthSquared() > 1e-8f ? Vector3.Normalize(v.Normal) : Vector3.UnitY;
        var geom = new VertexPositionNormal(v.Position, n);
        var mat = new VertexTexture1(v.TexCoord);
        var skin = new VertexJoints4(
            (v.Bone0, v.Weight0),
            (v.Bone1, v.Weight1),
            (v.Bone2, v.Weight2),
            (v.Bone3, v.Weight3));
        return new VertexBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4>(geom, mat, skin);
    }

    private static List<float> CollectSampleTimes(float duration, float fps, params AnimationCurve[] curves)
    {
        // Check if any curve uses non-linear Hermite tangents; if so, resample cleanly at clip FPS
        bool hasNonLinear = false;
        foreach (var c in curves)
        {
            for (int i = 0; i < c.Count; i++)
            {
                if (c[i].Mode is not TangentMode.Linear and not TangentMode.Stepped)
                {
                    hasNonLinear = true;
                    break;
                }
            }
        }

        if (hasNonLinear && duration > 1e-4f)
        {
            int frames = Math.Max(2, (int)MathF.Ceiling(duration * fps));
            var sampled = new List<float>(frames + 1);
            for (int i = 0; i <= frames; i++)
                sampled.Add(MathF.Min(duration, i / fps));
            return sampled;
        }

        var all = new List<float>();
        foreach (var c in curves)
        {
            for (int i = 0; i < c.Count; i++)
                all.Add(c[i].Time);
        }
        all.Sort();
        var unique = new List<float>(all.Count);
        foreach (float t in all)
        {
            if (unique.Count == 0 || MathF.Abs(t - unique[^1]) > 1e-5f)
                unique.Add(t);
        }
        return unique;
    }
}
