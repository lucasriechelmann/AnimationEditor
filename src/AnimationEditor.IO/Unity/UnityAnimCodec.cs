using System.Globalization;
using System.Numerics;
using System.Text;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;

namespace AnimationEditor.IO.Unity;

/// <summary>
/// Native pure-C# Unity YAML AnimationClip (.anim) importer and exporter.
/// Converts cleanly between internal Right-Handed Y-Up space and Unity's Left-Handed Y-Up space,
/// preserving weighted cubic Hermite slopes/weights, loop flags, sample rate, and Animation Events.
/// </summary>
public sealed class UnityAnimCodec : IAssetImporter, IAnimationExporter
{
    private static readonly string[] Extensions = [".anim"];
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public IReadOnlyCollection<string> SupportedExtensions => Extensions;
    public string FormatName => "Unity AnimationClip (.anim)";
    public string DefaultExtension => ".anim";

    public void Export(Rig rig, AnimationClip clip, string filePath)
    {
        var sb = new StringBuilder(64 * 1024);
        sb.AppendLine("%YAML 1.1");
        sb.AppendLine("%TAG !u! tag:unity3d.com,2011:");
        sb.AppendLine("--- !u!74 &7400000");
        sb.AppendLine("AnimationClip:");
        sb.AppendLine("  m_ObjectHideFlags: 0");
        sb.AppendLine("  m_CorrespondingSourceObject: {fileID: 0}");
        sb.AppendLine("  m_PrefabInstance: {fileID: 0}");
        sb.AppendLine("  m_PrefabAsset: {fileID: 0}");
        sb.AppendLine($"  m_Name: {EscapeYamlScalar(clip.Name)}");
        sb.AppendLine("  serializedVersion: 7");
        sb.AppendLine("  m_Legacy: 0");
        sb.AppendLine("  m_Compressed: 0");
        sb.AppendLine("  m_UseHighQualityCurve: 1");

        // 1. m_RotationCurves (Quaternion x,y,z,w in Unity Left-Handed space)
        var rotTracks = clip.Tracks.Where(t => t.HasRotation).ToList();
        if (rotTracks.Count == 0)
        {
            sb.AppendLine("  m_RotationCurves: []");
        }
        else
        {
            sb.AppendLine("  m_RotationCurves:");
            foreach (var track in rotTracks)
            {
                WriteVector4RotationCurve(sb, track, FormatUnityBonePath(track.BonePath));
            }
        }

        sb.AppendLine("  m_CompressedRotationCurves: []");
        sb.AppendLine("  m_EulerCurves: []");

        // 2. m_PositionCurves (Vector3 x,y,z in Unity Left-Handed space: X mirrored)
        var posTracks = clip.Tracks.Where(t => t.HasPosition).ToList();
        if (posTracks.Count == 0)
        {
            sb.AppendLine("  m_PositionCurves: []");
        }
        else
        {
            sb.AppendLine("  m_PositionCurves:");
            foreach (var track in posTracks)
            {
                WriteVector3Curve(sb, track.PosX, track.PosY, track.PosZ, FormatUnityBonePath(track.BonePath), mirrorX: true);
            }
        }

        // 3. m_ScaleCurves (Vector3 x,y,z — scale is invariant under reflection)
        var scaleTracks = clip.Tracks.Where(t => t.HasScale).ToList();
        if (scaleTracks.Count == 0)
        {
            sb.AppendLine("  m_ScaleCurves: []");
        }
        else
        {
            sb.AppendLine("  m_ScaleCurves:");
            foreach (var track in scaleTracks)
            {
                WriteVector3Curve(sb, track.ScaleX, track.ScaleY, track.ScaleZ, FormatUnityBonePath(track.BonePath), mirrorX: false);
            }
        }

        if (clip.FloatCurves.Count == 0)
        {
            sb.AppendLine("  m_FloatCurves: []");
        }
        else
        {
            sb.AppendLine("  m_FloatCurves:");
            foreach (var fc in clip.FloatCurves)
            {
                WriteScalarFloatCurve(sb, fc);
            }
        }
        sb.AppendLine("  m_PPtrCurves: []");
        sb.AppendLine($"  m_SampleRate: {F(clip.SampleRate > 1f ? clip.SampleRate : 30f)}");
        sb.AppendLine("  m_WrapMode: 0");
        sb.AppendLine("  m_Bounds:");
        sb.AppendLine("    m_Center: {x: 0, y: 0, z: 0}");
        sb.AppendLine("    m_Extent: {x: 0, y: 0, z: 0}");
        sb.AppendLine("  m_ClipBindingConstant:");
        sb.AppendLine("    genericBindings: []");
        sb.AppendLine("    pptrCurveMapping: []");
        sb.AppendLine("  m_AnimationClipSettings:");
        sb.AppendLine("    serializedVersion: 2");
        sb.AppendLine("    m_AdditiveReferencePoseClip: {fileID: 0}");
        sb.AppendLine("    m_AdditiveReferencePoseTime: 0");
        sb.AppendLine("    m_StartTime: 0");
        sb.AppendLine($"    m_StopTime: {F(clip.Duration)}");
        sb.AppendLine("    m_OrientationOffsetY: 0");
        sb.AppendLine("    m_Level: 0");
        sb.AppendLine("    m_CycleOffset: 0");
        sb.AppendLine("    m_HasAdditiveReferencePose: 0");
        sb.AppendLine($"    m_LoopTime: {(clip.Loop ? 1 : 0)}");
        sb.AppendLine("    m_LoopBlend: 0");
        sb.AppendLine("    m_LoopBlendOrientation: 0");
        sb.AppendLine("    m_LoopBlendPositionY: 0");
        sb.AppendLine("    m_LoopBlendPositionXZ: 0");
        sb.AppendLine("    m_KeepOriginalOrientation: 0");
        sb.AppendLine("    m_KeepOriginalPositionY: 1");
        sb.AppendLine("    m_KeepOriginalPositionXZ: 0");
        sb.AppendLine("    m_HeightFromFeet: 0");
        sb.AppendLine("    m_Mirror: 0");
        sb.AppendLine("  m_EditorCurves: []");
        sb.AppendLine("  m_EulerEditorCurves: []");
        sb.AppendLine("  m_HasGenericRootTransform: 0");
        sb.AppendLine("  m_HasMotionFloatCurves: 0");

        if (clip.Events.Count == 0)
        {
            sb.AppendLine("  m_Events: []");
        }
        else
        {
            sb.AppendLine("  m_Events:");
            foreach (var ev in clip.Events.OrderBy(e => e.Time))
            {
                sb.AppendLine($"  - time: {F(ev.Time)}");
                sb.AppendLine($"    functionName: {EscapeYamlScalar(ev.FunctionName)}");
                sb.AppendLine($"    data: {EscapeYamlScalar(ev.StringParameter)}");
                sb.AppendLine("    objectReferenceParameter: {fileID: 0}");
                sb.AppendLine($"    floatParameter: {F(ev.FloatParameter)}");
                sb.AppendLine($"    intParameter: {ev.IntParameter}");
                sb.AppendLine("    messageOptions: 0");
            }
        }

        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private static void WriteVector3Curve(
        StringBuilder sb,
        AnimationCurve cx,
        AnimationCurve cy,
        AnimationCurve cz,
        string unityPath,
        bool mirrorX)
    {
        var times = CollectUniqueTimes(cx, cy, cz);
        sb.AppendLine("  - curve:");
        sb.AppendLine("      serializedVersion: 2");
        sb.AppendLine("      m_Curve:");

        float sx = mirrorX ? -1f : 1f;
        foreach (float t in times)
        {
            var kx = SampleKeyOrInterpolate(cx, t, 0f);
            var ky = SampleKeyOrInterpolate(cy, t, 0f);
            var kz = SampleKeyOrInterpolate(cz, t, 0f);

            int weightedMode = (kx.Weighted || ky.Weighted || kz.Weighted) ? 3 : 0;
            sb.AppendLine("      - serializedVersion: 3");
            sb.AppendLine($"        time: {F(t)}");
            sb.AppendLine($"        value: {{x: {F(kx.Value * sx)}, y: {F(ky.Value)}, z: {F(kz.Value)}}}");
            sb.AppendLine($"        inSlope: {{x: {F(kx.InTangent * sx)}, y: {F(ky.InTangent)}, z: {F(kz.InTangent)}}}");
            sb.AppendLine($"        outSlope: {{x: {F(kx.OutTangent * sx)}, y: {F(ky.OutTangent)}, z: {F(kz.OutTangent)}}}");
            sb.AppendLine("        tangentMode: 0");
            sb.AppendLine($"        weightedMode: {weightedMode}");
            sb.AppendLine($"        inWeight: {{x: {F(kx.InWeight)}, y: {F(ky.InWeight)}, z: {F(kz.InWeight)}}}");
            sb.AppendLine($"        outWeight: {{x: {F(kx.OutWeight)}, y: {F(ky.OutWeight)}, z: {F(kz.OutWeight)}}}");
        }

        sb.AppendLine("      m_PreInfinity: 2");
        sb.AppendLine("      m_PostInfinity: 2");
        sb.AppendLine("      m_RotationOrder: 4");
        sb.AppendLine($"    path: {EscapeYamlScalar(unityPath)}");
    }

    private static void WriteVector4RotationCurve(StringBuilder sb, BoneTrack track, string unityPath)
    {
        var times = CollectUniqueTimes(track.RotX, track.RotY, track.RotZ, track.RotW);
        sb.AppendLine("  - curve:");
        sb.AppendLine("      serializedVersion: 2");
        sb.AppendLine("      m_Curve:");

        // Unity Left-Handed Quaternion conversion: (x, -y, -z, w)
        foreach (float t in times)
        {
            var kx = SampleKeyOrInterpolate(track.RotX, t, 0f);
            var ky = SampleKeyOrInterpolate(track.RotY, t, 0f);
            var kz = SampleKeyOrInterpolate(track.RotZ, t, 0f);
            var kw = SampleKeyOrInterpolate(track.RotW, t, 1f);

            int weightedMode = (kx.Weighted || ky.Weighted || kz.Weighted || kw.Weighted) ? 3 : 0;
            sb.AppendLine("      - serializedVersion: 3");
            sb.AppendLine($"        time: {F(t)}");
            sb.AppendLine($"        value: {{x: {F(kx.Value)}, y: {F(-ky.Value)}, z: {F(-kz.Value)}, w: {F(kw.Value)}}}");
            sb.AppendLine($"        inSlope: {{x: {F(kx.InTangent)}, y: {F(-ky.InTangent)}, z: {F(-kz.InTangent)}, w: {F(kw.InTangent)}}}");
            sb.AppendLine($"        outSlope: {{x: {F(kx.OutTangent)}, y: {F(-ky.OutTangent)}, z: {F(-kz.OutTangent)}, w: {F(kw.OutTangent)}}}");
            sb.AppendLine("        tangentMode: 0");
            sb.AppendLine($"        weightedMode: {weightedMode}");
            sb.AppendLine($"        inWeight: {{x: {F(kx.InWeight)}, y: {F(ky.InWeight)}, z: {F(kz.InWeight)}, w: {F(kw.InWeight)}}}");
            sb.AppendLine($"        outWeight: {{x: {F(kx.OutWeight)}, y: {F(ky.OutWeight)}, z: {F(kz.OutWeight)}, w: {F(kw.OutWeight)}}}");
        }

        sb.AppendLine("      m_PreInfinity: 2");
        sb.AppendLine("      m_PostInfinity: 2");
        sb.AppendLine("      m_RotationOrder: 4");
        sb.AppendLine($"    path: {EscapeYamlScalar(unityPath)}");
    }

    private static void WriteScalarFloatCurve(StringBuilder sb, CustomFloatCurve fc)
    {
        sb.AppendLine("  - serializedVersion: 2");
        sb.AppendLine("    curve:");
        sb.AppendLine("      serializedVersion: 2");
        sb.AppendLine("      m_Curve:");
        for (int i = 0; i < fc.Curve.Count; i++)
        {
            var k = fc.Curve[i];
            int weightedMode = k.Weighted ? 3 : 0;
            sb.AppendLine("      - serializedVersion: 3");
            sb.AppendLine($"        time: {F(k.Time)}");
            sb.AppendLine($"        value: {F(k.Value)}");
            sb.AppendLine($"        inSlope: {F(k.InTangent)}");
            sb.AppendLine($"        outSlope: {F(k.OutTangent)}");
            sb.AppendLine("        tangentMode: 0");
            sb.AppendLine($"        weightedMode: {weightedMode}");
            sb.AppendLine($"        inWeight: {F(k.InWeight)}");
            sb.AppendLine($"        outWeight: {F(k.OutWeight)}");
        }
        sb.AppendLine("      m_PreInfinity: 2");
        sb.AppendLine("      m_PostInfinity: 2");
        sb.AppendLine("      m_RotationOrder: 4");
        sb.AppendLine($"    attribute: {EscapeYamlScalar(fc.Name)}");
        sb.AppendLine($"    path: {EscapeYamlScalar(fc.Path)}");
        sb.AppendLine("    classID: 95");
        sb.AppendLine("    script: {fileID: 0}");
        sb.AppendLine("    flags: 0");
    }

    public AssetImportResult Import(string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException($"Unity .anim file not found: {filePath}", filePath);

        string[] lines = File.ReadAllLines(filePath);
        var clip = new AnimationClip
        {
            Name = Path.GetFileNameWithoutExtension(filePath),
            SourcePath = filePath,
            SampleRate = 30f,
            Loop = true
        };

        var result = new AssetImportResult();
        string section = string.Empty;

        // Current curve block accumulator
        var pendingKeys = new List<UnityRawKey>();
        UnityRawKey? currentKey = null;
        AnimationEventMarker? currentEvent = null;
        string pendingFloatAttribute = string.Empty;
        string pendingFloatPath = string.Empty;

        void FlushCurrentKey()
        {
            if (currentKey.HasValue)
            {
                pendingKeys.Add(currentKey.Value);
                currentKey = null;
            }
        }

        void CommitCurve(string curveSection, string bonePath)
        {
            FlushCurrentKey();
            if (pendingKeys.Count == 0) return;

            var track = clip.GetOrCreateTrack(string.IsNullOrEmpty(bonePath) ? "Root" : bonePath);

            if (curveSection == "m_PositionCurves")
            {
                foreach (var k in pendingKeys)
                {
                    bool weighted = k.WeightedMode != 0;
                    var mode = weighted ? TangentMode.Free : TangentMode.Free;
                    // Unity Left-Handed -> Internal Right-Handed: negate X value and X slopes
                    track.PosX.AddKey(new Keyframe(k.Time, -k.Val.X, -k.InSlope.X, -k.OutSlope.X, mode, k.InWeight.X, k.OutWeight.X, weighted));
                    track.PosY.AddKey(new Keyframe(k.Time, k.Val.Y, k.InSlope.Y, k.OutSlope.Y, mode, k.InWeight.Y, k.OutWeight.Y, weighted));
                    track.PosZ.AddKey(new Keyframe(k.Time, k.Val.Z, k.InSlope.Z, k.OutSlope.Z, mode, k.InWeight.Z, k.OutWeight.Z, weighted));
                }
            }
            else if (curveSection == "m_RotationCurves")
            {
                foreach (var k in pendingKeys)
                {
                    bool weighted = k.WeightedMode != 0;
                    var mode = TangentMode.Free;
                    // Unity LH Quaternion -> RH Quaternion: (x, -y, -z, w)
                    track.RotX.AddKey(new Keyframe(k.Time, k.Val.X, k.InSlope.X, k.OutSlope.X, mode, k.InWeight.X, k.OutWeight.X, weighted));
                    track.RotY.AddKey(new Keyframe(k.Time, -k.Val.Y, -k.InSlope.Y, -k.OutSlope.Y, mode, k.InWeight.Y, k.OutWeight.Y, weighted));
                    track.RotZ.AddKey(new Keyframe(k.Time, -k.Val.Z, -k.InSlope.Z, -k.OutSlope.Z, mode, k.InWeight.Z, k.OutWeight.Z, weighted));
                    track.RotW.AddKey(new Keyframe(k.Time, k.Val.W, k.InSlope.W, k.OutSlope.W, mode, k.InWeight.W, k.OutWeight.W, weighted));
                }
                track.EnsureQuaternionContinuity();
            }
            else if (curveSection == "m_EulerCurves")
            {
                foreach (var k in pendingKeys)
                {
                    // Convert Unity LH Euler degrees to Unity quaternion, then convert to RH quaternion
                    var qUnity = CoordinateSpace.EulerDegreesToQuaternion(new Vector3(k.Val.X, k.Val.Y, k.Val.Z));
                    var qRh = CoordinateSpace.FromUnityRotation(qUnity);
                    track.AddRotationKey(k.Time, qRh, TangentMode.Linear);
                }
                track.EnsureQuaternionContinuity();
            }
            else if (curveSection == "m_ScaleCurves")
            {
                foreach (var k in pendingKeys)
                {
                    bool weighted = k.WeightedMode != 0;
                    var mode = TangentMode.Free;
                    track.ScaleX.AddKey(new Keyframe(k.Time, k.Val.X, k.InSlope.X, k.OutSlope.X, mode, k.InWeight.X, k.OutWeight.X, weighted));
                    track.ScaleY.AddKey(new Keyframe(k.Time, k.Val.Y, k.InSlope.Y, k.OutSlope.Y, mode, k.InWeight.Y, k.OutWeight.Y, weighted));
                    track.ScaleZ.AddKey(new Keyframe(k.Time, k.Val.Z, k.InSlope.Z, k.OutSlope.Z, mode, k.InWeight.Z, k.OutWeight.Z, weighted));
                }
            }

            pendingKeys.Clear();
        }

        void CommitFloatCurve()
        {
            FlushCurrentKey();
            if (pendingKeys.Count == 0 || string.IsNullOrEmpty(pendingFloatAttribute))
            {
                pendingKeys.Clear();
                pendingFloatAttribute = string.Empty;
                pendingFloatPath = string.Empty;
                return;
            }

            var fc = new CustomFloatCurve
            {
                Name = pendingFloatAttribute,
                Path = pendingFloatPath
            };
            foreach (var k in pendingKeys)
            {
                bool weighted = k.WeightedMode != 0;
                fc.Curve.AddKey(new Keyframe(k.Time, k.Val.X, k.InSlope.X, k.OutSlope.X, TangentMode.Free, k.InWeight.X, k.OutWeight.X, weighted));
            }
            clip.FloatCurves.Add(fc);
            pendingKeys.Clear();
            pendingFloatAttribute = string.Empty;
            pendingFloatPath = string.Empty;
        }

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#')) continue;

            int indent = CountLeadingSpaces(rawLine);

            // Top-level AnimationClip properties (indent == 2)
            if (indent == 2 && !trimmed.StartsWith('-'))
            {
                if (section == "m_FloatCurves") CommitFloatCurve();
                FlushCurrentKey();
                if (currentEvent != null) { clip.Events.Add(currentEvent); currentEvent = null; }

                if (trimmed.StartsWith("m_Name:"))
                    clip.Name = UnescapeYamlScalar(trimmed["m_Name:".Length..]);
                else if (trimmed.StartsWith("m_SampleRate:"))
                    clip.SampleRate = ParseFloat(trimmed["m_SampleRate:".Length..], 30f);
                else if (trimmed.StartsWith("m_RotationCurves:"))
                    section = trimmed.EndsWith("[]") ? "" : "m_RotationCurves";
                else if (trimmed.StartsWith("m_EulerCurves:"))
                    section = trimmed.EndsWith("[]") ? "" : "m_EulerCurves";
                else if (trimmed.StartsWith("m_PositionCurves:"))
                    section = trimmed.EndsWith("[]") ? "" : "m_PositionCurves";
                else if (trimmed.StartsWith("m_ScaleCurves:"))
                    section = trimmed.EndsWith("[]") ? "" : "m_ScaleCurves";
                else if (trimmed.StartsWith("m_FloatCurves:"))
                    section = trimmed.EndsWith("[]") ? "" : "m_FloatCurves";
                else if (trimmed.StartsWith("m_AnimationClipSettings:"))
                    section = "m_AnimationClipSettings";
                else if (trimmed.StartsWith("m_Events:"))
                    section = trimmed.EndsWith("[]") ? "" : "m_Events";
                else
                    section = string.Empty;

                continue;
            }

            if (section == "m_FloatCurves")
            {
                if ((trimmed.StartsWith("- serializedVersion:") && indent == 2) || (trimmed.StartsWith("- curve:") && indent == 2))
                {
                    CommitFloatCurve();
                }
                else if (trimmed.StartsWith("- serializedVersion:") && indent >= 6)
                {
                    FlushCurrentKey();
                    currentKey = UnityRawKey.Default();
                }
                else if (trimmed.StartsWith("time:") && currentKey.HasValue)
                {
                    var k = currentKey.Value; k.Time = ParseFloat(trimmed["time:".Length..], 0f); currentKey = k;
                }
                else if (trimmed.StartsWith("value:") && currentKey.HasValue)
                {
                    var k = currentKey.Value; k.Val = new Vector4(ParseFloat(trimmed["value:".Length..], 0f), 0, 0, 0); currentKey = k;
                }
                else if (trimmed.StartsWith("inSlope:") && currentKey.HasValue)
                {
                    var k = currentKey.Value; k.InSlope = new Vector4(ParseFloat(trimmed["inSlope:".Length..], 0f), 0, 0, 0); currentKey = k;
                }
                else if (trimmed.StartsWith("outSlope:") && currentKey.HasValue)
                {
                    var k = currentKey.Value; k.OutSlope = new Vector4(ParseFloat(trimmed["outSlope:".Length..], 0f), 0, 0, 0); currentKey = k;
                }
                else if (trimmed.StartsWith("weightedMode:") && currentKey.HasValue)
                {
                    var k = currentKey.Value; if (int.TryParse(trimmed["weightedMode:".Length..].Trim(), out int wm)) k.WeightedMode = wm; currentKey = k;
                }
                else if (trimmed.StartsWith("inWeight:") && currentKey.HasValue)
                {
                    var k = currentKey.Value; k.InWeight = new Vector4(ParseFloat(trimmed["inWeight:".Length..], 1f / 3f), 0, 0, 0); currentKey = k;
                }
                else if (trimmed.StartsWith("outWeight:") && currentKey.HasValue)
                {
                    var k = currentKey.Value; k.OutWeight = new Vector4(ParseFloat(trimmed["outWeight:".Length..], 1f / 3f), 0, 0, 0); currentKey = k;
                }
                else if (trimmed.StartsWith("attribute:") && indent == 4)
                {
                    pendingFloatAttribute = UnescapeYamlScalar(trimmed["attribute:".Length..]);
                }
                else if (trimmed.StartsWith("path:") && indent == 4)
                {
                    pendingFloatPath = UnescapeYamlScalar(trimmed["path:".Length..]);
                }
                continue;
            }

            if (section == "m_AnimationClipSettings")
            {
                if (trimmed.StartsWith("m_StopTime:"))
                    clip.Duration = ParseFloat(trimmed["m_StopTime:".Length..], clip.Duration);
                else if (trimmed.StartsWith("m_LoopTime:"))
                    clip.Loop = trimmed["m_LoopTime:".Length..].Trim() != "0";
                continue;
            }

            if (section == "m_Events")
            {
                if (trimmed.StartsWith("- time:"))
                {
                    if (currentEvent != null) clip.Events.Add(currentEvent);
                    currentEvent = new AnimationEventMarker
                    {
                        Time = ParseFloat(trimmed["- time:".Length..], 0f)
                    };
                }
                else if (currentEvent != null)
                {
                    if (trimmed.StartsWith("functionName:"))
                        currentEvent.FunctionName = UnescapeYamlScalar(trimmed["functionName:".Length..]);
                    else if (trimmed.StartsWith("data:"))
                        currentEvent.StringParameter = UnescapeYamlScalar(trimmed["data:".Length..]);
                    else if (trimmed.StartsWith("floatParameter:"))
                        currentEvent.FloatParameter = ParseFloat(trimmed["floatParameter:".Length..], 0f);
                    else if (trimmed.StartsWith("intParameter:") && int.TryParse(trimmed["intParameter:".Length..].Trim(), out int iv))
                        currentEvent.IntParameter = iv;
                }
                continue;
            }

            if (section is "m_RotationCurves" or "m_EulerCurves" or "m_PositionCurves" or "m_ScaleCurves")
            {
                if (trimmed.StartsWith("- curve:"))
                {
                    pendingKeys.Clear();
                    currentKey = null;
                }
                else if (trimmed.StartsWith("- serializedVersion:") || (trimmed.StartsWith("- time:") && indent >= 6))
                {
                    FlushCurrentKey();
                    var rk = UnityRawKey.Default();
                    if (trimmed.StartsWith("- time:"))
                        rk.Time = ParseFloat(trimmed["- time:".Length..], 0f);
                    currentKey = rk;
                }
                else if (trimmed.StartsWith("time:") && currentKey.HasValue)
                {
                    var k = currentKey.Value;
                    k.Time = ParseFloat(trimmed["time:".Length..], 0f);
                    currentKey = k;
                }
                else if (trimmed.StartsWith("value:") && currentKey.HasValue)
                {
                    var k = currentKey.Value;
                    k.Val = ParseInlineVector4(trimmed["value:".Length..]);
                    currentKey = k;
                }
                else if (trimmed.StartsWith("inSlope:") && currentKey.HasValue)
                {
                    var k = currentKey.Value;
                    k.InSlope = ParseInlineVector4(trimmed["inSlope:".Length..]);
                    currentKey = k;
                }
                else if (trimmed.StartsWith("outSlope:") && currentKey.HasValue)
                {
                    var k = currentKey.Value;
                    k.OutSlope = ParseInlineVector4(trimmed["outSlope:".Length..]);
                    currentKey = k;
                }
                else if (trimmed.StartsWith("weightedMode:") && currentKey.HasValue)
                {
                    var k = currentKey.Value;
                    if (int.TryParse(trimmed["weightedMode:".Length..].Trim(), out int wm)) k.WeightedMode = wm;
                    currentKey = k;
                }
                else if (trimmed.StartsWith("inWeight:") && currentKey.HasValue)
                {
                    var k = currentKey.Value;
                    k.InWeight = ParseInlineVector4(trimmed["inWeight:".Length..], 1f / 3f);
                    currentKey = k;
                }
                else if (trimmed.StartsWith("outWeight:") && currentKey.HasValue)
                {
                    var k = currentKey.Value;
                    k.OutWeight = ParseInlineVector4(trimmed["outWeight:".Length..], 1f / 3f);
                    currentKey = k;
                }
                else if (trimmed.StartsWith("path:") && indent == 4)
                {
                    string bonePath = UnescapeYamlScalar(trimmed["path:".Length..]);
                    CommitCurve(section, bonePath);
                }
            }
        }

        if (currentEvent != null) clip.Events.Add(currentEvent);

        clip.RecalculateDuration();
        if (clip.Tracks.Count == 0)
        {
            result.Warnings.Add("No Generic bone transform curves found in .anim file (it may be a Unity Humanoid Muscle-only clip).");
        }
        result.Clips.Add(clip);
        return result;
    }

    private struct UnityRawKey
    {
        public float Time;
        public Vector4 Val;
        public Vector4 InSlope;
        public Vector4 OutSlope;
        public Vector4 InWeight;
        public Vector4 OutWeight;
        public int WeightedMode;

        public static UnityRawKey Default() => new()
        {
            InWeight = new Vector4(1f / 3f),
            OutWeight = new Vector4(1f / 3f)
        };
    }

    private static List<float> CollectUniqueTimes(params AnimationCurve[] curves)
    {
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

    private static Keyframe SampleKeyOrInterpolate(AnimationCurve curve, float time, float defaultVal)
    {
        if (curve.IsEmpty) return new Keyframe(time, defaultVal);

        for (int i = 0; i < curve.Count; i++)
        {
            if (MathF.Abs(curve[i].Time - time) <= 1e-5f)
                return curve[i];
        }

        return new Keyframe(time, curve.Evaluate(time));
    }

    private static string FormatUnityBonePath(string bonePath)
    {
        // Strip synthetic Assimp "RootNode/" prefix so paths match Unity's prefab hierarchy
        if (bonePath.StartsWith("RootNode/", StringComparison.OrdinalIgnoreCase))
            return bonePath["RootNode/".Length..];
        if (bonePath.Equals("RootNode", StringComparison.OrdinalIgnoreCase))
            return string.Empty;
        return bonePath;
    }

    private static Vector4 ParseInlineVector4(string text, float defaultComponent = 0f)
    {
        float x = defaultComponent, y = defaultComponent, z = defaultComponent, w = defaultComponent;
        int start = text.IndexOf('{');
        int end = text.IndexOf('}');
        if (start < 0 || end <= start) return new Vector4(x, y, z, w);

        string inner = text.Substring(start + 1, end - start - 1);
        foreach (string part in inner.Split(','))
        {
            int colon = part.IndexOf(':');
            if (colon < 0) continue;
            string key = part[..colon].Trim();
            float val = ParseFloat(part[(colon + 1)..], defaultComponent);
            switch (key)
            {
                case "x": x = val; break;
                case "y": y = val; break;
                case "z": z = val; break;
                case "w": w = val; break;
            }
        }
        return new Vector4(x, y, z, w);
    }

    private static float ParseFloat(string s, float fallback)
        => float.TryParse(s.Trim(), NumberStyles.Float, Inv, out float v) ? v : fallback;

    private static int CountLeadingSpaces(string s)
    {
        int i = 0;
        while (i < s.Length && s[i] == ' ') i++;
        return i;
    }

    private static string F(float v) => float.IsFinite(v) ? v.ToString("G7", Inv) : "0";

    private static string EscapeYamlScalar(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        if (s.Contains(':') || s.Contains('#') || s.StartsWith(' ') || s.EndsWith(' '))
            return $"\"{s.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
        return s;
    }

    private static string UnescapeYamlScalar(string s)
    {
        s = s.Trim();
        if (s.Length >= 2 && ((s[0] == '"' && s[^1] == '"') || (s[0] == '\'' && s[^1] == '\'')))
            return s[1..^1];
        return s;
    }
}
