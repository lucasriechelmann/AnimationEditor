using System.Numerics;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using SharpGLTF.Schema2;

namespace AnimationEditor.IO.Gltf;

/// <summary>
/// Imports glTF 2.0 and binary GLB rigged characters and animations into canonical Rig and AnimationClips.
/// </summary>
public sealed class GltfImporter : IAssetImporter
{
    private static readonly string[] Extensions = [".glb", ".gltf"];
    public IReadOnlyCollection<string> SupportedExtensions => Extensions;

    public AssetImportResult Import(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"glTF asset not found: {filePath}", filePath);

        var model = ModelRoot.Load(filePath);
        var result = new AssetImportResult
        {
            Rig = BuildRig(model, filePath)
        };

        ExtractClips(model, filePath, result.Rig, result.Clips);
        return result;
    }

    private static Rig BuildRig(ModelRoot model, string filePath)
    {
        var rig = new Rig
        {
            Name = Path.GetFileNameWithoutExtension(filePath),
            SourcePath = filePath
        };

        var logicalNodeToBone = new Dictionary<int, int>();

        var scene = model.DefaultScene ?? model.LogicalScenes.FirstOrDefault();
        if (scene != null)
        {
            foreach (var rootNode in scene.VisualChildren)
            {
                TraverseNode(rootNode, parentIndex: -1, parentPath: "", rig, logicalNodeToBone);
            }
        }

        // Apply skin inverse bind matrices
        foreach (var skin in model.LogicalSkins)
        {
            for (int j = 0; j < skin.JointsCount; j++)
            {
                var (jointNode, ibm) = skin.GetJoint(j);
                if (logicalNodeToBone.TryGetValue(jointNode.LogicalIndex, out int boneIdx))
                {
                    rig.Bones[boneIdx].IsSkinnedBone = true;
                    rig.Bones[boneIdx].InverseBindMatrix = ibm;
                }
            }
        }

        // Extract meshes
        foreach (var node in model.LogicalNodes)
        {
            if (node.Mesh == null) continue;
            var skin = node.Skin;

            foreach (var prim in node.Mesh.Primitives)
            {
                var positions = prim.GetVertexAccessor("POSITION")?.AsVector3Array();
                if (positions == null || positions.Count == 0) continue;

                var normals = prim.GetVertexAccessor("NORMAL")?.AsVector3Array();
                var uvs = prim.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
                var joints = prim.GetVertexAccessor("JOINTS_0")?.AsVector4Array();
                var weights = prim.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array();

                var verts = new SkinnedVertex[positions.Count];
                int fallbackBone = logicalNodeToBone.TryGetValue(node.LogicalIndex, out int nodeBone) ? nodeBone : 0;

                for (int i = 0; i < positions.Count; i++)
                {
                    var v = new SkinnedVertex
                    {
                        Position = positions[i],
                        Normal = normals != null && i < normals.Count ? Vector3.Normalize(normals[i]) : Vector3.UnitY,
                        TexCoord = uvs != null && i < uvs.Count ? uvs[i] : Vector2.Zero
                    };

                    if (skin != null && joints != null && weights != null && i < joints.Count && i < weights.Count)
                    {
                        var j4 = joints[i];
                        var w4 = weights[i];
                        AddSkinJoint(ref v, skin, (int)j4.X, w4.X, logicalNodeToBone);
                        AddSkinJoint(ref v, skin, (int)j4.Y, w4.Y, logicalNodeToBone);
                        AddSkinJoint(ref v, skin, (int)j4.Z, w4.Z, logicalNodeToBone);
                        AddSkinJoint(ref v, skin, (int)j4.W, w4.W, logicalNodeToBone);
                        v.NormalizeWeights();
                    }
                    else
                    {
                        v.Bone0 = fallbackBone;
                        v.Weight0 = 1f;
                    }

                    verts[i] = v;
                }

                var triIndices = prim.GetTriangleIndices()
                    .SelectMany(t => new[] { (uint)t.A, (uint)t.B, (uint)t.C })
                    .ToArray();

                if (triIndices.Length == 0) continue;

                rig.Meshes.Add(new RigMesh
                {
                    Name = node.Mesh.Name ?? $"GltfMesh_{rig.Meshes.Count}",
                    Vertices = verts,
                    Indices = triIndices,
                    BaseColor = new Vector4(0.72f, 0.76f, 0.82f, 1f)
                });
            }
        }

        rig.RebuildLookupsAndBounds();
        return rig;
    }

    private static void AddSkinJoint(
        ref SkinnedVertex v,
        Skin skin,
        int skinJointIndex,
        float weight,
        Dictionary<int, int> logicalNodeToBone)
    {
        if (weight <= 0f || skinJointIndex < 0 || skinJointIndex >= skin.JointsCount) return;
        var (jointNode, _) = skin.GetJoint(skinJointIndex);
        if (logicalNodeToBone.TryGetValue(jointNode.LogicalIndex, out int boneIdx))
        {
            v.AddBoneWeight(boneIdx, weight);
        }
    }

    private static void TraverseNode(
        Node node,
        int parentIndex,
        string parentPath,
        Rig rig,
        Dictionary<int, int> logicalNodeToBone)
    {
        string name = string.IsNullOrWhiteSpace(node.Name) ? $"Node_{node.LogicalIndex}" : node.Name;
        string path = string.IsNullOrEmpty(parentPath) ? name : $"{parentPath}/{name}";
        int index = rig.Bones.Count;

        var xform = node.LocalTransform;
        rig.Bones.Add(new BoneNode
        {
            Index = index,
            Name = name,
            Path = path,
            ParentIndex = parentIndex,
            LocalBindPosition = xform.Translation,
            LocalBindRotation = Quaternion.Normalize(xform.Rotation),
            LocalBindScale = xform.Scale
        });

        logicalNodeToBone[node.LogicalIndex] = index;

        foreach (var child in node.VisualChildren)
        {
            TraverseNode(child, index, path, rig, logicalNodeToBone);
        }
    }

    private static void ExtractClips(ModelRoot model, string filePath, Rig rig, List<AnimationClip> output)
    {
        string stem = Path.GetFileNameWithoutExtension(filePath);
        int animIdx = 0;

        foreach (var anim in model.LogicalAnimations)
        {
            var clip = new AnimationClip
            {
                Name = string.IsNullOrWhiteSpace(anim.Name) ? $"{stem}_Clip{animIdx}" : anim.Name,
                SourcePath = filePath,
                Duration = anim.Duration > 0f ? anim.Duration : 0.1f,
                SampleRate = 30f,
                Loop = true
            };
            animIdx++;

            foreach (var ch in anim.Channels)
            {
                var target = ch.TargetNode;
                if (target == null) continue;

                string nodeName = string.IsNullOrWhiteSpace(target.Name) ? $"Node_{target.LogicalIndex}" : target.Name;
                int boneIdx = rig.ResolveBoneIndex(nodeName);
                string bonePath = boneIdx >= 0 ? rig.Bones[boneIdx].Path : nodeName;
                var track = clip.GetOrCreateTrack(bonePath);

                var transSampler = ch.GetTranslationSampler();
                if (transSampler != null)
                {
                    var mode = transSampler.InterpolationMode == AnimationInterpolationMode.STEP
                        ? TangentMode.Stepped
                        : TangentMode.Linear;
                    foreach (var (time, value) in transSampler.GetLinearKeys())
                        track.AddPositionKey(time, value, mode);
                }

                var rotSampler = ch.GetRotationSampler();
                if (rotSampler != null)
                {
                    var mode = rotSampler.InterpolationMode == AnimationInterpolationMode.STEP
                        ? TangentMode.Stepped
                        : TangentMode.Linear;
                    foreach (var (time, value) in rotSampler.GetLinearKeys())
                        track.AddRotationKey(time, value, mode);
                }

                var scaleSampler = ch.GetScaleSampler();
                if (scaleSampler != null)
                {
                    var mode = scaleSampler.InterpolationMode == AnimationInterpolationMode.STEP
                        ? TangentMode.Stepped
                        : TangentMode.Linear;
                    foreach (var (time, value) in scaleSampler.GetLinearKeys())
                        track.AddScaleKey(time, value, mode);
                }

                track.EnsureQuaternionContinuity();
            }

            if (clip.Tracks.Count > 0)
            {
                clip.RecalculateDuration();
                output.Add(clip);
            }
        }
    }
}
