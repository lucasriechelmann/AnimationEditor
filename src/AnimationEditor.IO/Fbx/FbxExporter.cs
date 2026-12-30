using System.Globalization;
using System.Numerics;
using System.Text;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;

namespace AnimationEditor.IO.Fbx;

/// <summary>
/// Pure-C# FBX 7400 ASCII skeleton + animation exporter.
/// Natively compatible with Unity, Unreal Engine, Godot, Blender, Maya, and Assimp.
/// </summary>
public sealed class FbxExporter : IAnimationExporter
{
    private const long FbxTicksPerSecond = 46186158000L;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public string FormatName => "FBX Animation (.fbx)";
    public string DefaultExtension => ".fbx";

    public void Export(Rig rig, AnimationClip clip, string filePath)
    {
        var sb = new StringBuilder(128 * 1024);

        long nextId = 100000000L;
        long AllocId() => nextId++;

        // Skip synthetic Assimp "RootNode" container so Unity/Blender don't get an extra wrapper bone
        bool skipRootContainer = rig.Bones.Count > 1 && rig.Bones[0].Name.Equals("RootNode", StringComparison.OrdinalIgnoreCase);
        float unitScale = 100f; // Export in centimeters (standard FBX UnitScaleFactor = 1.0) so Unity imports 1:1 meters cleanly!

        var boneIndices = new List<int>(rig.Bones.Count);
        for (int i = 0; i < rig.Bones.Count; i++)
        {
            if (skipRootContainer && i == 0) continue;
            boneIndices.Add(i);
        }

        // If RootNode had a scale (e.g. 0.01 from centimeter normalization), fold it into top-level children positions
        float rootContainerScale = skipRootContainer ? rig.Bones[0].LocalBindScale.X : 1f;
        float posToCm = unitScale * rootContainerScale;

        var boneModelIds = new Dictionary<int, long>();
        var boneAttrIds = new Dictionary<int, long>();
        foreach (int bi in boneIndices)
        {
            boneModelIds[bi] = AllocId();
            boneAttrIds[bi] = AllocId();
        }

        long animStackId = AllocId();
        long animLayerId = AllocId();

        // Prepare curve data per animated bone
        var exportedCurves = new List<ExportedBoneCurve>();
        float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;

        foreach (int bi in boneIndices)
        {
            var bone = rig.Bones[bi];
            var track = FindTrackForBone(clip, bone);
            if (track == null) continue;

            bool isTopChildOfRoot = skipRootContainer && bone.ParentIndex == 0;
            float scalePos = isTopChildOfRoot ? posToCm : unitScale;

            var bc = new ExportedBoneCurve { BoneIndex = bi, ModelId = boneModelIds[bi] };

            if (track.HasPosition)
            {
                var times = CollectTimes(clip.Duration, fps, track.PosX, track.PosY, track.PosZ);
                bc.TransNodeId = AllocId();
                bc.TransCurveIds = (AllocId(), AllocId(), AllocId());
                bc.TransTimes = times;
                bc.TransValues = new Vector3[times.Count];
                for (int k = 0; k < times.Count; k++)
                    bc.TransValues[k] = track.EvaluatePosition(times[k], bone.LocalBindPosition) * scalePos;
            }

            if (track.HasRotation)
            {
                var times = CollectTimes(clip.Duration, fps, track.RotX, track.RotY, track.RotZ, track.RotW);
                bc.RotNodeId = AllocId();
                bc.RotCurveIds = (AllocId(), AllocId(), AllocId());
                bc.RotTimes = times;
                bc.RotValues = new Vector3[times.Count];
                Vector3 prevEuler = Vector3.Zero;
                for (int k = 0; k < times.Count; k++)
                {
                    var q = track.EvaluateRotation(times[k], bone.LocalBindRotation);
                    var euler = QuaternionToFbxEulerXYZDegrees(q);
                    if (k > 0) euler = CoordinateSpace.UnwrapEulerDegrees(euler, prevEuler);
                    bc.RotValues[k] = euler;
                    prevEuler = euler;
                }
            }

            if (track.HasScale)
            {
                var times = CollectTimes(clip.Duration, fps, track.ScaleX, track.ScaleY, track.ScaleZ);
                bc.ScaleNodeId = AllocId();
                bc.ScaleCurveIds = (AllocId(), AllocId(), AllocId());
                bc.ScaleTimes = times;
                bc.ScaleValues = new Vector3[times.Count];
                for (int k = 0; k < times.Count; k++)
                    bc.ScaleValues[k] = track.EvaluateScale(times[k], bone.LocalBindScale);
            }

            if (bc.TransNodeId != 0 || bc.RotNodeId != 0 || bc.ScaleNodeId != 0)
                exportedCurves.Add(bc);
        }

        int curveNodeCount = exportedCurves.Sum(c => (c.TransNodeId != 0 ? 1 : 0) + (c.RotNodeId != 0 ? 1 : 0) + (c.ScaleNodeId != 0 ? 1 : 0));
        int curveCount = curveNodeCount * 3;
        long stopTicks = (long)Math.Round(clip.Duration * FbxTicksPerSecond);

        // Header
        sb.AppendLine("; FBX 7.4.0 project file");
        sb.AppendLine("; Generated by AnimationEditor (.NET 11)");
        sb.AppendLine("FBXHeaderExtension:  {");
        sb.AppendLine("    FBXHeaderVersion: 1003");
        sb.AppendLine("    FBXVersion: 7400");
        sb.AppendLine("    Creator: \"AnimationEditor\"");
        sb.AppendLine("}");
        sb.AppendLine();

        // GlobalSettings (Standard Right-Handed Y-Up, Centimeters)
        sb.AppendLine("GlobalSettings:  {");
        sb.AppendLine("    Version: 1000");
        sb.AppendLine("    Properties70:  {");
        sb.AppendLine("        P: \"UpAxis\", \"int\", \"Integer\", \"\",1");
        sb.AppendLine("        P: \"UpAxisSign\", \"int\", \"Integer\", \"\",1");
        sb.AppendLine("        P: \"FrontAxis\", \"int\", \"Integer\", \"\",2");
        sb.AppendLine("        P: \"FrontAxisSign\", \"int\", \"Integer\", \"\",1");
        sb.AppendLine("        P: \"CoordAxis\", \"int\", \"Integer\", \"\",0");
        sb.AppendLine("        P: \"CoordAxisSign\", \"int\", \"Integer\", \"\",1");
        sb.AppendLine("        P: \"OriginalUpAxis\", \"int\", \"Integer\", \"\",1");
        sb.AppendLine("        P: \"OriginalUpAxisSign\", \"int\", \"Integer\", \"\",1");
        sb.AppendLine("        P: \"UnitScaleFactor\", \"double\", \"Number\", \"\",1");
        sb.AppendLine("        P: \"OriginalUnitScaleFactor\", \"double\", \"Number\", \"\",1");
        sb.AppendLine($"        P: \"CustomFrameRate\", \"double\", \"Number\", \"\",{F(fps)}");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();

        // Documents
        sb.AppendLine("Documents:  {");
        sb.AppendLine("    Count: 1");
        sb.AppendLine("    Document: 1000, \"\", \"Scene\" {");
        sb.AppendLine("        Properties70:  {");
        sb.AppendLine("            P: \"SourceObject\", \"object\", \"\", \"\"");
        sb.AppendLine($"            P: \"ActiveAnimStackName\", \"KString\", \"\", \"\", \"{Escape(clip.Name)}\"");
        sb.AppendLine("        }");
        sb.AppendLine("        RootNode: 0");
        sb.AppendLine("    }");
        sb.AppendLine("}");
        sb.AppendLine();

        // Definitions
        sb.AppendLine("Definitions:  {");
        sb.AppendLine("    Version: 100");
        sb.AppendLine($"    Count: {1 + boneIndices.Count * 2 + 2 + curveNodeCount + curveCount}");
        sb.AppendLine("    ObjectType: \"GlobalSettings\" { Count: 1 }");
        sb.AppendLine($"    ObjectType: \"NodeAttribute\" {{ Count: {boneIndices.Count} }}");
        sb.AppendLine($"    ObjectType: \"Model\" {{ Count: {boneIndices.Count} }}");
        sb.AppendLine("    ObjectType: \"AnimationStack\" { Count: 1 }");
        sb.AppendLine("    ObjectType: \"AnimationLayer\" { Count: 1 }");
        sb.AppendLine($"    ObjectType: \"AnimationCurveNode\" {{ Count: {curveNodeCount} }}");
        sb.AppendLine($"    ObjectType: \"AnimationCurve\" {{ Count: {curveCount} }}");
        sb.AppendLine("}");
        sb.AppendLine();

        // Objects
        sb.AppendLine("Objects:  {");

        foreach (int bi in boneIndices)
        {
            var bone = rig.Bones[bi];
            bool isTopChildOfRoot = skipRootContainer && bone.ParentIndex == 0;
            Vector3 lclPos = bone.LocalBindPosition * (isTopChildOfRoot ? posToCm : unitScale);
            Vector3 lclRot = QuaternionToFbxEulerXYZDegrees(bone.LocalBindRotation);
            Vector3 lclScale = bone.LocalBindScale;

            sb.AppendLine($"    NodeAttribute: {boneAttrIds[bi]}, \"NodeAttribute::{Escape(bone.Name)}\", \"LimbNode\" {{");
            sb.AppendLine("        TypeFlags: \"Skeleton\"");
            sb.AppendLine("    }");

            sb.AppendLine($"    Model: {boneModelIds[bi]}, \"Model::{Escape(bone.Name)}\", \"LimbNode\" {{");
            sb.AppendLine("        Version: 232");
            sb.AppendLine("        Properties70:  {");
            sb.AppendLine("            P: \"RotationActive\", \"bool\", \"\", \"\",1");
            sb.AppendLine("            P: \"InheritType\", \"enum\", \"\", \"\",1");
            sb.AppendLine($"            P: \"Lcl Translation\", \"Lcl Translation\", \"\", \"A\",{F(lclPos.X)},{F(lclPos.Y)},{F(lclPos.Z)}");
            sb.AppendLine($"            P: \"Lcl Rotation\", \"Lcl Rotation\", \"\", \"A\",{F(lclRot.X)},{F(lclRot.Y)},{F(lclRot.Z)}");
            sb.AppendLine($"            P: \"Lcl Scaling\", \"Lcl Scaling\", \"\", \"A\",{F(lclScale.X)},{F(lclScale.Y)},{F(lclScale.Z)}");
            sb.AppendLine("        }");
            sb.AppendLine("        Shading: Y");
            sb.AppendLine("        Culling: \"CullingOff\"");
            sb.AppendLine("    }");
        }

        // AnimationStack & AnimationLayer
        sb.AppendLine($"    AnimationStack: {animStackId}, \"AnimStack::{Escape(clip.Name)}\", \"\" {{");
        sb.AppendLine("        Properties70:  {");
        sb.AppendLine($"            P: \"LocalStop\", \"KTime\", \"Time\", \"\",{stopTicks}");
        sb.AppendLine($"            P: \"ReferenceStop\", \"KTime\", \"Time\", \"\",{stopTicks}");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
        sb.AppendLine($"    AnimationLayer: {animLayerId}, \"AnimLayer::BaseLayer\", \"\" {{");
        sb.AppendLine("    }");

        // AnimationCurveNodes & AnimationCurves
        foreach (var bc in exportedCurves)
        {
            if (bc.TransNodeId != 0)
            {
                WriteCurveNode(sb, bc.TransNodeId, "T", bc.TransValues![0]);
                WriteCurve(sb, bc.TransCurveIds.X, bc.TransTimes!, bc.TransValues, 0);
                WriteCurve(sb, bc.TransCurveIds.Y, bc.TransTimes!, bc.TransValues, 1);
                WriteCurve(sb, bc.TransCurveIds.Z, bc.TransTimes!, bc.TransValues, 2);
            }
            if (bc.RotNodeId != 0)
            {
                WriteCurveNode(sb, bc.RotNodeId, "R", bc.RotValues![0]);
                WriteCurve(sb, bc.RotCurveIds.X, bc.RotTimes!, bc.RotValues, 0);
                WriteCurve(sb, bc.RotCurveIds.Y, bc.RotTimes!, bc.RotValues, 1);
                WriteCurve(sb, bc.RotCurveIds.Z, bc.RotTimes!, bc.RotValues, 2);
            }
            if (bc.ScaleNodeId != 0)
            {
                WriteCurveNode(sb, bc.ScaleNodeId, "S", bc.ScaleValues![0]);
                WriteCurve(sb, bc.ScaleCurveIds.X, bc.ScaleTimes!, bc.ScaleValues, 0);
                WriteCurve(sb, bc.ScaleCurveIds.Y, bc.ScaleTimes!, bc.ScaleValues, 1);
                WriteCurve(sb, bc.ScaleCurveIds.Z, bc.ScaleTimes!, bc.ScaleValues, 2);
            }
        }

        sb.AppendLine("}");
        sb.AppendLine();

        // Connections
        sb.AppendLine("Connections:  {");
        foreach (int bi in boneIndices)
        {
            var bone = rig.Bones[bi];
            long parentId = (bone.ParentIndex >= 0 && boneModelIds.TryGetValue(bone.ParentIndex, out long pid)) ? pid : 0L;
            sb.AppendLine($"    C: \"OO\",{boneModelIds[bi]},{parentId}");
            sb.AppendLine($"    C: \"OO\",{boneAttrIds[bi]},{boneModelIds[bi]}");
        }

        sb.AppendLine($"    C: \"OO\",{animLayerId},{animStackId}");

        foreach (var bc in exportedCurves)
        {
            if (bc.TransNodeId != 0)
            {
                sb.AppendLine($"    C: \"OO\",{bc.TransNodeId},{animLayerId}");
                sb.AppendLine($"    C: \"OP\",{bc.TransNodeId},{bc.ModelId}, \"Lcl Translation\"");
                sb.AppendLine($"    C: \"OP\",{bc.TransCurveIds.X},{bc.TransNodeId}, \"d|X\"");
                sb.AppendLine($"    C: \"OP\",{bc.TransCurveIds.Y},{bc.TransNodeId}, \"d|Y\"");
                sb.AppendLine($"    C: \"OP\",{bc.TransCurveIds.Z},{bc.TransNodeId}, \"d|Z\"");
            }
            if (bc.RotNodeId != 0)
            {
                sb.AppendLine($"    C: \"OO\",{bc.RotNodeId},{animLayerId}");
                sb.AppendLine($"    C: \"OP\",{bc.RotNodeId},{bc.ModelId}, \"Lcl Rotation\"");
                sb.AppendLine($"    C: \"OP\",{bc.RotCurveIds.X},{bc.RotNodeId}, \"d|X\"");
                sb.AppendLine($"    C: \"OP\",{bc.RotCurveIds.Y},{bc.RotNodeId}, \"d|Y\"");
                sb.AppendLine($"    C: \"OP\",{bc.RotCurveIds.Z},{bc.RotNodeId}, \"d|Z\"");
            }
            if (bc.ScaleNodeId != 0)
            {
                sb.AppendLine($"    C: \"OO\",{bc.ScaleNodeId},{animLayerId}");
                sb.AppendLine($"    C: \"OP\",{bc.ScaleNodeId},{bc.ModelId}, \"Lcl Scaling\"");
                sb.AppendLine($"    C: \"OP\",{bc.ScaleCurveIds.X},{bc.ScaleNodeId}, \"d|X\"");
                sb.AppendLine($"    C: \"OP\",{bc.ScaleCurveIds.Y},{bc.ScaleNodeId}, \"d|Y\"");
                sb.AppendLine($"    C: \"OP\",{bc.ScaleCurveIds.Z},{bc.ScaleNodeId}, \"d|Z\"");
            }
        }

        sb.AppendLine("}");
        sb.AppendLine();

        // Takes metadata (used by Unity & Maya)
        sb.AppendLine("Takes:  {");
        sb.AppendLine($"    Current: \"{Escape(clip.Name)}\"");
        sb.AppendLine($"    Take: \"{Escape(clip.Name)}\" {{");
        sb.AppendLine($"        FileName: \"{Escape(clip.Name)}.tak\"");
        sb.AppendLine($"        LocalTime: 0,{stopTicks}");
        sb.AppendLine($"        ReferenceTime: 0,{stopTicks}");
        sb.AppendLine("    }");
        sb.AppendLine("}");

        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private sealed class ExportedBoneCurve
    {
        public int BoneIndex;
        public long ModelId;
        public long TransNodeId;
        public (long X, long Y, long Z) TransCurveIds;
        public List<float>? TransTimes;
        public Vector3[]? TransValues;

        public long RotNodeId;
        public (long X, long Y, long Z) RotCurveIds;
        public List<float>? RotTimes;
        public Vector3[]? RotValues;

        public long ScaleNodeId;
        public (long X, long Y, long Z) ScaleCurveIds;
        public List<float>? ScaleTimes;
        public Vector3[]? ScaleValues;
    }

    private static void WriteCurveNode(StringBuilder sb, long id, string channelName, Vector3 defaultVal)
    {
        sb.AppendLine($"    AnimationCurveNode: {id}, \"AnimCurveNode::{channelName}\", \"\" {{");
        sb.AppendLine("        Properties70:  {");
        sb.AppendLine($"            P: \"d|X\", \"Number\", \"\", \"A\",{F(defaultVal.X)}");
        sb.AppendLine($"            P: \"d|Y\", \"Number\", \"\", \"A\",{F(defaultVal.Y)}");
        sb.AppendLine($"            P: \"d|Z\", \"Number\", \"\", \"A\",{F(defaultVal.Z)}");
        sb.AppendLine("        }");
        sb.AppendLine("    }");
    }

    private static void WriteCurve(StringBuilder sb, long id, List<float> times, Vector3[] values, int axis)
    {
        int n = times.Count;
        sb.AppendLine($"    AnimationCurve: {id}, \"AnimCurve::\", \"\" {{");
        sb.AppendLine("        Default: 0");
        sb.AppendLine("        KeyVer: 4008");
        sb.Append($"        KeyTime: *{n} {{\n            a: ");
        for (int i = 0; i < n; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append((long)Math.Round(times[i] * FbxTicksPerSecond));
        }
        sb.AppendLine("\n        }");

        sb.Append($"        KeyValueFloat: *{n} {{\n            a: ");
        for (int i = 0; i < n; i++)
        {
            if (i > 0) sb.Append(',');
            float v = axis switch { 0 => values[i].X, 1 => values[i].Y, _ => values[i].Z };
            sb.Append(F(v));
        }
        sb.AppendLine("\n        }");
        sb.AppendLine("        KeyAttrFlags: *1 {\n            a: 24836\n        }");
        sb.AppendLine("        KeyAttrDataFloat: *4 {\n            a: 0,0,0,0\n        }");
        sb.AppendLine($"        KeyAttrRefCount: *1 {{\n            a: {n}\n        }}");
        sb.AppendLine("    }");
    }

    /// <summary>
    /// Converts a quaternion to FBX default intrinsic XYZ Euler degrees:
    /// Matrix4x4.CreateFromQuaternion(q) == CreateRotationX(rx) * CreateRotationY(ry) * CreateRotationZ(rz).
    /// </summary>
    public static Vector3 QuaternionToFbxEulerXYZDegrees(Quaternion q)
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(q));
        float sinY = Math.Clamp(-m.M13, -1f, 1f);
        float ry = MathF.Asin(sinY);
        float rx, rz;

        if (MathF.Abs(MathF.Cos(ry)) > 1e-5f)
        {
            rx = MathF.Atan2(m.M23, m.M33);
            rz = MathF.Atan2(m.M12, m.M11);
        }
        else
        {
            rx = MathF.Atan2(-m.M32, m.M22);
            rz = 0f;
        }

        return new Vector3(rx * CoordinateSpace.Rad2Deg, ry * CoordinateSpace.Rad2Deg, rz * CoordinateSpace.Rad2Deg);
    }

    private static BoneTrack? FindTrackForBone(AnimationClip clip, BoneNode bone)
    {
        foreach (var t in clip.Tracks)
        {
            if (string.Equals(t.BonePath, bone.Path, StringComparison.Ordinal)
                || string.Equals(t.BonePath, bone.Name, StringComparison.OrdinalIgnoreCase))
                return t;
        }
        return null;
    }

    private static List<float> CollectTimes(float duration, float fps, params AnimationCurve[] curves)
    {
        bool hasNonLinear = curves.Any(c => Enumerable.Range(0, c.Count).Any(i => c[i].Mode is not TangentMode.Linear and not TangentMode.Stepped));
        if (hasNonLinear && duration > 1e-4f)
        {
            int frames = Math.Max(2, (int)MathF.Ceiling(duration * fps));
            var list = new List<float>(frames + 1);
            for (int i = 0; i <= frames; i++) list.Add(MathF.Min(duration, i / fps));
            return list;
        }

        var all = new List<float>();
        foreach (var c in curves)
        {
            for (int i = 0; i < c.Count; i++) all.Add(c[i].Time);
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

    private static string F(float v) => float.IsFinite(v) ? v.ToString("G7", Inv) : "0";
    private static string Escape(string s) => s.Replace("\"", "_");
}
