using AnimationEditor.Core.Model;

namespace AnimationEditor.IO;

public interface IAnimationExporter
{
    string FormatName { get; }
    string DefaultExtension { get; }
    void Export(Rig rig, AnimationClip clip, string filePath);
}

public sealed class ExportOptions
{
    public bool StripSyntheticRootNode { get; set; } = true;
}
