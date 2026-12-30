using AnimationEditor.Core.Model;

namespace AnimationEditor.IO;

public sealed class AssetImportResult
{
    public Rig? Rig { get; init; }
    public List<AnimationClip> Clips { get; } = new();
    public List<string> Warnings { get; } = new();
}

public interface IAssetImporter
{
    IReadOnlyCollection<string> SupportedExtensions { get; }
    AssetImportResult Import(string filePath);
}
