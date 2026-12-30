using AnimationEditor.IO.Fbx;
using AnimationEditor.IO.Gltf;
using AnimationEditor.IO.Unity;

namespace AnimationEditor.IO;

/// <summary>
/// Central registry for importing assets across all supported formats.
/// </summary>
public sealed class AssetImportService
{
    private readonly List<IAssetImporter> _importers = new();

    public AssetImportService()
    {
        _importers.Add(new FbxImporter());
        _importers.Add(new GltfImporter());
        _importers.Add(new UnityAnimCodec());
    }

    public AssetImportResult Import(string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        var importer = _importers.FirstOrDefault(i => i.SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase));
        if (importer == null)
            throw new NotSupportedException($"Unsupported asset format '{ext}'. Supported: {string.Join(", ", GetSupportedExtensions())}");

        return importer.Import(filePath);
    }

    public IEnumerable<string> GetSupportedExtensions()
        => _importers.SelectMany(i => i.SupportedExtensions).Distinct(StringComparer.OrdinalIgnoreCase);
}
