using AnimationEditor.Core.Model;
using AnimationEditor.IO.Fbx;
using AnimationEditor.IO.Gltf;
using AnimationEditor.IO.Unity;

namespace AnimationEditor.IO;

/// <summary>
/// Central registry for exporting animations to Unity .anim, universal glTF/GLB, and FBX.
/// </summary>
public sealed class AssetExportService
{
    public UnityAnimCodec UnityAnim { get; } = new();
    public GltfExporter Gltf { get; } = new();
    public FbxExporter Fbx { get; } = new();

    public void Export(Rig rig, AnimationClip clip, string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        IAnimationExporter exporter = ext switch
        {
            ".anim" => UnityAnim,
            ".glb" or ".gltf" => Gltf,
            ".fbx" => Fbx,
            _ => throw new NotSupportedException($"Unsupported export extension '{ext}'. Supported: .anim, .glb, .gltf, .fbx")
        };

        exporter.Export(rig, clip, filePath);
    }
}
