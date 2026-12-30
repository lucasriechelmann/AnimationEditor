using System.Numerics;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;
using Silk.NET.Assimp;
using AssimpApi = Silk.NET.Assimp.Assimp;
using AssimpNode = Silk.NET.Assimp.Node;
using AssimpScene = Silk.NET.Assimp.Scene;

namespace AnimationEditor.IO.Fbx;

/// <summary>
/// Imports FBX (including Kaydara FBX Binary v7500) and other Assimp-supported formats into canonical Rig and AnimationClips.
/// </summary>
public sealed class FbxImporter : IAssetImporter
{
    private static readonly string[] Extensions = [".fbx", ".dae", ".obj", ".bvh"];
    public IReadOnlyCollection<string> SupportedExtensions => Extensions;

    public unsafe AssetImportResult Import(string filePath)
    {
        if (!System.IO.File.Exists(filePath))
            throw new FileNotFoundException($"Asset file not found: {filePath}", filePath);

        using var assimp = AssimpApi.GetApi();

        // Collapse synthetic _$AssimpFbx$_PreRotation/_Rotation/_Translation pivot nodes so
        // FBX pre-rotations are applied once (never double-applied with animation channels)
        // and rigs of any type (biped, quadruped, prop) import with clean upright orientation.
        PropertyStore* props = assimp.CreatePropertyStore();
        assimp.SetImportPropertyInteger(props, "IMPORT_FBX_PRESERVE_PIVOTS", 0);

        uint flags = (uint)(
            PostProcessSteps.Triangulate |
            PostProcessSteps.GenerateSmoothNormals |
            PostProcessSteps.LimitBoneWeights |
            PostProcessSteps.JoinIdenticalVertices |
            PostProcessSteps.SortByPrimitiveType);

        AssimpScene* scene;
        try
        {
            scene = assimp.ImportFileExWithProperties(filePath, flags, null, props);
        }
        finally
        {
            assimp.ReleasePropertyStore(props);
        }
        if (scene == null || scene->MRootNode == null)
        {
            string err = assimp.GetErrorStringS();
            throw new InvalidDataException($"Assimp failed to import '{filePath}': {err}");
        }

        try
        {
            var result = new AssetImportResult
            {
                Rig = BuildRig(scene, filePath, resultWarnings: out var warnings)
            };
            result.Warnings.AddRange(warnings);

            ExtractClips(scene, filePath, result.Rig, result.Clips);

            // If centimeter normalization scaled Bones[0] on a rig whose Bones[0] is animated, scale its root track too
            if (result.Warnings.Any(w => w.StartsWith("Normalized centimeter FBX scale", StringComparison.Ordinal)) && result.Rig.Bones.Count > 0)
            {
                string rootPath = result.Rig.Bones[0].Path;
                foreach (var clip in result.Clips)
                {
                    var rootTrack = clip.FindTrack(rootPath);
                    if (rootTrack == null) continue;
                    ScaleCurveValues(rootTrack.PosX, 0.01f);
                    ScaleCurveValues(rootTrack.PosY, 0.01f);
                    ScaleCurveValues(rootTrack.PosZ, 0.01f);
                    ScaleCurveValues(rootTrack.ScaleX, 0.01f);
                    ScaleCurveValues(rootTrack.ScaleY, 0.01f);
                    ScaleCurveValues(rootTrack.ScaleZ, 0.01f);
                }
            }

            return result;
        }
        finally
        {
            assimp.ReleaseImport(scene);
        }
    }

    private static unsafe Rig BuildRig(AssimpScene* scene, string filePath, out List<string> resultWarnings)
    {
        resultWarnings = new List<string>();
        var rig = new Rig
        {
            Name = Path.GetFileNameWithoutExtension(filePath),
            SourcePath = filePath
        };

        // 1. Traverse node hierarchy in pre-order (guaranteed parentIndex < childIndex)
        var nodeNameToIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        TraverseNodes(scene->MRootNode, parentIndex: -1, parentPath: "", rig, nodeNameToIndex);

        // 2. Detect if root or FBX scene uses centimeters (typical for Maya/Mixamo/Unity FBX: ~100..200 units tall)
        // Compute raw bind pose world matrices first to check unit scale
        var rawWorld = ComputeBindWorldMatrices(rig);

        // 3. Extract skinned & static meshes
        var boneGlobalOffsetAssigned = new HashSet<int>();
        for (uint m = 0; m < scene->MNumMeshes; m++)
        {
            var mesh = scene->MMeshes[m];
            if (mesh == null || mesh->MNumVertices == 0) continue;

            var verts = new SkinnedVertex[mesh->MNumVertices];
            for (uint v = 0; v < mesh->MNumVertices; v++)
            {
                var pos = mesh->MVertices[v];
                var norm = mesh->MNormals != null ? mesh->MNormals[v] : Vector3.UnitY;
                var uv = mesh->MTextureCoords[0] != null
                    ? new Vector2(mesh->MTextureCoords[0][v].X, mesh->MTextureCoords[0][v].Y)
                    : Vector2.Zero;

                verts[v] = new SkinnedVertex
                {
                    Position = pos,
                    Normal = norm.LengthSquared() > 1e-8f ? Vector3.Normalize(norm) : Vector3.UnitY,
                    TexCoord = uv
                };
            }

            // Collect skin weights & inverse bind matrices
            if (mesh->MNumBones > 0)
            {
                for (uint b = 0; b < mesh->MNumBones; b++)
                {
                    var bone = mesh->MBones[b];
                    string boneName = bone->MName.AsString;
                    if (!nodeNameToIndex.TryGetValue(boneName, out int boneIdx))
                    {
                        boneIdx = rig.ResolveBoneIndex(boneName);
                    }
                    if (boneIdx < 0) continue;

                    rig.Bones[boneIdx].IsSkinnedBone = true;
                    // Assimp matrices are column-vector; transpose to System.Numerics row-vector
                    if (boneGlobalOffsetAssigned.Add(boneIdx))
                    {
                        rig.Bones[boneIdx].InverseBindMatrix = Matrix4x4.Transpose(bone->MOffsetMatrix);
                    }

                    for (uint w = 0; w < bone->MNumWeights; w++)
                    {
                        var weight = bone->MWeights[w];
                        if (weight.MVertexId < verts.Length)
                        {
                            verts[weight.MVertexId].AddBoneWeight(boneIdx, weight.MWeight);
                        }
                    }
                }

                for (int v = 0; v < verts.Length; v++)
                    verts[v].NormalizeWeights();
            }
            else
            {
                // Unskinned mesh: bind rigid to root bone 0
                for (int v = 0; v < verts.Length; v++)
                {
                    verts[v].Bone0 = 0;
                    verts[v].Weight0 = 1f;
                }
            }

            var indices = new List<uint>((int)(mesh->MNumFaces * 3));
            for (uint f = 0; f < mesh->MNumFaces; f++)
            {
                var face = mesh->MFaces[f];
                if (face.MNumIndices == 3)
                {
                    indices.Add(face.MIndices[0]);
                    indices.Add(face.MIndices[1]);
                    indices.Add(face.MIndices[2]);
                }
            }

            if (indices.Count == 0) continue;

            Vector4 baseColor = new(0.70f, 0.75f, 0.82f, 1f);
            if (mesh->MMaterialIndex < scene->MNumMaterials)
            {
                var mat = scene->MMaterials[mesh->MMaterialIndex];
                Vector4 diffuse = default;
                // Keep neutral studio clay tint when material is missing or black
                if (mat != null && diffuse.W > 0f) baseColor = diffuse;
            }

            rig.Meshes.Add(new RigMesh
            {
                Name = mesh->MName.AsString ?? $"Mesh_{m}",
                Vertices = verts,
                Indices = indices.ToArray(),
                BaseColor = baseColor
            });
        }

        // For bones without an explicit mesh OffsetMatrix, compute inverse bind from bind pose world transform
        for (int i = 0; i < rig.Bones.Count; i++)
        {
            if (!boneGlobalOffsetAssigned.Contains(i))
            {
                if (Matrix4x4.Invert(rawWorld[i], out var inv))
                    rig.Bones[i].InverseBindMatrix = inv;
            }
        }

        // Check if model is in centimeters (e.g., bounding box height > 20 units) and normalize root scale to meters
        rig.RebuildLookupsAndBounds();
        float height = rig.BoundsMax.Y - rig.BoundsMin.Y;
        float span = Vector3.Distance(rig.BoundsMin, rig.BoundsMax);
        if (span > 25f && rig.Bones.Count > 0)
        {
            // Normalize centimeter FBX scenes cleanly to meters on the root node
            float scale = 0.01f;
            rig.Bones[0].LocalBindScale *= scale;
            rig.Bones[0].LocalBindPosition *= scale;
            foreach (var mesh in rig.Meshes)
            {
                for (int v = 0; v < mesh.Vertices.Length; v++)
                    mesh.Vertices[v].Position *= scale;
            }
            for (int i = 0; i < rig.Bones.Count; i++)
            {
                // Adjust inverse bind translation to match scaled mesh vertices
                var inv = rig.Bones[i].InverseBindMatrix;
                // inv' = S^-1 * inv * S -> only translation (row 4) scales by 1/scale? Wait:
                // Actually: v_new = v * scale; boneWorld_new = boneWorld * scale (translation scaled).
                // So v_new * inv_new = v_local -> (v * scale) * inv_new = v * inv => inv_new = (1/scale) * inv?
                // Wait: boneWorld_new has root scale = scale baked into rotation/scale rows!
                // So v_new * inv_new * boneWorld_new = (v * scale) * inv_new * (boneWorld * scale_on_world)
                // Simplest exact formula: scale_matrix = CreateScale(scale), inv_scale = CreateScale(1/scale):
                // v_new = v * S; world_new = world * S; we want v_new * inv_new * world_new = (v * inv * world) * S
                // => (v * S) * inv_new * (world * S) = v * inv * world * S => S * inv_new = inv => inv_new = S^-1 * inv!
                // Wait: if root LocalBindScale *= scale, then every child's WorldMatrix is scaled by S on the RIGHT (local * parentWorld * S)!
                // Wait: local * (parentWorld * S) != (local * parentWorld) * S unless translation is also scaled!
                // Let's verify: (T_local) * (M_parent * S) = (T_local * M_parent) * S! YES, associative!
                // So WorldMatrix_new[i] = WorldMatrix_old[i] * S!
                // And v_new = v * S.
                // Therefore v_new * inv_new * WorldMatrix_new = v * S * inv_new * WorldMatrix_old * S.
                // We want that to equal (v * inv_old * WorldMatrix_old) * S!
                // So S * inv_new = inv_old  =>  inv_new = CreateScale(1/scale) * inv_old!
                rig.Bones[i].InverseBindMatrix = Matrix4x4.CreateScale(1f / scale) * inv;
            }
            rig.RebuildLookupsAndBounds();
            resultWarnings.Add($"Normalized centimeter FBX scale ({height:F1} units -> {rig.BoundsMax.Y - rig.BoundsMin.Y:F2} m).");
        }

        return rig;
    }

    private static unsafe void TraverseNodes(
        AssimpNode* node,
        int parentIndex,
        string parentPath,
        Rig rig,
        Dictionary<string, int> nodeNameToIndex)
    {
        string rawName = node->MName.AsString;
        if (string.IsNullOrEmpty(rawName)) rawName = $"Node_{rig.Bones.Count}";

        string path = string.IsNullOrEmpty(parentPath) ? rawName : $"{parentPath}/{rawName}";
        int index = rig.Bones.Count;

        // Convert Assimp column-vector matrix to System.Numerics row-vector matrix
        Matrix4x4 local = Matrix4x4.Transpose(node->MTransformation);
        if (!Matrix4x4.Decompose(local, out Vector3 scale, out Quaternion rot, out Vector3 pos))
        {
            scale = Vector3.One;
            rot = Quaternion.Identity;
            pos = local.Translation;
        }
        rot = Quaternion.Normalize(rot);

        rig.Bones.Add(new BoneNode
        {
            Index = index,
            Name = rawName,
            Path = path,
            ParentIndex = parentIndex,
            LocalBindPosition = pos,
            LocalBindRotation = rot,
            LocalBindScale = scale
        });

        nodeNameToIndex.TryAdd(rawName, index);

        for (uint c = 0; c < node->MNumChildren; c++)
        {
            TraverseNodes(node->MChildren[c], index, path, rig, nodeNameToIndex);
        }
    }

    private static Matrix4x4[] ComputeBindWorldMatrices(Rig rig)
    {
        var world = new Matrix4x4[rig.Bones.Count];
        for (int i = 0; i < rig.Bones.Count; i++)
        {
            var b = rig.Bones[i];
            var local = Matrix4x4.CreateScale(b.LocalBindScale)
                      * Matrix4x4.CreateFromQuaternion(b.LocalBindRotation)
                      * Matrix4x4.CreateTranslation(b.LocalBindPosition);
            world[i] = b.ParentIndex >= 0 ? local * world[b.ParentIndex] : local;
        }
        return world;
    }

    private static unsafe void ExtractClips(AssimpScene* scene, string filePath, Rig rig, List<AnimationClip> output)
    {
        string fileStem = Path.GetFileNameWithoutExtension(filePath);
        int atIdx = fileStem.IndexOf('@');
        string cleanFileClipName = (atIdx >= 0 && atIdx + 1 < fileStem.Length)
            ? fileStem[(atIdx + 1)..]
            : fileStem;

        for (uint a = 0; a < scene->MNumAnimations; a++)
        {
            var anim = scene->MAnimations[a];
            if (anim == null) continue;

            double tps = anim->MTicksPerSecond > 1e-6 ? anim->MTicksPerSecond : 30.0;
            float duration = (float)(anim->MDuration / tps);

            string rawClipName = anim->MName.AsString ?? string.Empty;
            string clipName = string.IsNullOrWhiteSpace(rawClipName)
                || rawClipName.Equals("Take 001", StringComparison.OrdinalIgnoreCase)
                || rawClipName.Equals("mixamo.com", StringComparison.OrdinalIgnoreCase)
                || rawClipName.StartsWith("Armature|", StringComparison.OrdinalIgnoreCase)
                ? (scene->MNumAnimations == 1 ? cleanFileClipName : $"{cleanFileClipName}_{a}")
                : rawClipName;

            var clip = new AnimationClip
            {
                Name = clipName,
                SourcePath = filePath,
                Duration = duration > 0f ? duration : 0.1f,
                SampleRate = (float)tps,
                Loop = true
            };

            for (uint c = 0; c < anim->MNumChannels; c++)
            {
                var ch = anim->MChannels[c];
                if (ch == null) continue;

                string nodeName = ch->MNodeName.AsString;
                int boneIdx = rig.ResolveBoneIndex(nodeName);
                string bonePath = boneIdx >= 0 ? rig.Bones[boneIdx].Path : nodeName;

                var track = clip.GetOrCreateTrack(bonePath);

                for (uint k = 0; k < ch->MNumPositionKeys; k++)
                {
                    var pk = ch->MPositionKeys[k];
                    float t = (float)(pk.MTime / tps);
                    track.AddPositionKey(t, pk.MValue, TangentMode.Linear);
                }

                for (uint k = 0; k < ch->MNumRotationKeys; k++)
                {
                    var rk = ch->MRotationKeys[k];
                    float t = (float)(rk.MTime / tps);
                    var aq = rk.MValue;
                    // AssimpQuaternion stores W, X, Y, Z explicitly — construct System.Numerics.Quaternion safely
                    var q = new Quaternion(aq.X, aq.Y, aq.Z, aq.W);
                    track.AddRotationKey(t, q, TangentMode.Linear);
                }

                for (uint k = 0; k < ch->MNumScalingKeys; k++)
                {
                    var sk = ch->MScalingKeys[k];
                    float t = (float)(sk.MTime / tps);
                    track.AddScaleKey(t, sk.MValue, TangentMode.Linear);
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

    private static void ScaleCurveValues(AnimationCurve curve, float factor)
    {
        for (int i = 0; i < curve.Count; i++)
        {
            var k = curve[i];
            k.Value *= factor;
            k.InTangent *= factor;
            k.OutTangent *= factor;
            curve[i] = k;
        }
    }
}
