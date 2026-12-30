using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;

namespace AnimationEditor.IO.Project;

/// <summary>
/// Lossless native project format (.animproj) preserving skeleton bind poses, all animation clips,
/// weighted Hermite tangents, animation events, and editor metadata.
/// </summary>
public static class AnimProjectCodec
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public sealed class ProjectData
    {
        public int Version { get; set; } = 1;
        public string RigName { get; set; } = "Untitled";
        public string? RigSourcePath { get; set; }
        public int RootMotionBoneIndex { get; set; } = -1;
        public int ActiveClipIndex { get; set; } = 0;
        public List<BoneDto> Bones { get; set; } = new();
        public List<ClipDto> Clips { get; set; } = new();
    }

    public sealed class BoneDto
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public int ParentIndex { get; set; } = -1;
        public float[] Pos { get; set; } = [0, 0, 0];
        public float[] Rot { get; set; } = [0, 0, 0, 1];
        public float[] Scale { get; set; } = [1, 1, 1];
        public bool IsSkinnedBone { get; set; }
    }

    public sealed class ClipDto
    {
        public string Name { get; set; } = string.Empty;
        public string? SourcePath { get; set; }
        public float Duration { get; set; }
        public float SampleRate { get; set; } = 30f;
        public bool Loop { get; set; } = true;
        public List<TrackDto> Tracks { get; set; } = new();
        public List<EventDto> Events { get; set; } = new();
        public List<FloatCurveDto>? FloatCurves { get; set; }
        public List<HitboxDto>? Hitboxes { get; set; }
    }

    public sealed class FloatCurveDto
    {
        public string Name { get; set; } = string.Empty;
        public string Path { get; set; } = string.Empty;
        public List<KeyDto>? Keys { get; set; }
    }

    public sealed class HitboxDto
    {
        public string Name { get; set; } = string.Empty;
        public string BonePath { get; set; } = string.Empty;
        public int Shape { get; set; }
        public float[] Offset { get; set; } = [0, 0, 0];
        public float[] Size { get; set; } = [0.2f, 0.5f, 0.2f];
        public float StartTime { get; set; }
        public float EndTime { get; set; }
        public bool IsHurtbox { get; set; }
    }

    public sealed class TrackDto
    {
        public string BonePath { get; set; } = string.Empty;
        public List<KeyDto>? PosX { get; set; }
        public List<KeyDto>? PosY { get; set; }
        public List<KeyDto>? PosZ { get; set; }
        public List<KeyDto>? RotX { get; set; }
        public List<KeyDto>? RotY { get; set; }
        public List<KeyDto>? RotZ { get; set; }
        public List<KeyDto>? RotW { get; set; }
        public List<KeyDto>? ScaleX { get; set; }
        public List<KeyDto>? ScaleY { get; set; }
        public List<KeyDto>? ScaleZ { get; set; }
    }

    public sealed class KeyDto
    {
        public float T { get; set; }
        public float V { get; set; }
        public float In { get; set; }
        public float Out { get; set; }
        public float InW { get; set; } = 1f / 3f;
        public float OutW { get; set; } = 1f / 3f;
        public bool W { get; set; }
        public int M { get; set; }
    }

    public sealed class EventDto
    {
        public float Time { get; set; }
        public string FunctionName { get; set; } = string.Empty;
        public string StringParam { get; set; } = string.Empty;
        public float FloatParam { get; set; }
        public int IntParam { get; set; }
    }

    public static void Save(string filePath, Rig rig, IReadOnlyList<AnimationClip> clips, int activeClipIndex)
    {
        var dto = new ProjectData
        {
            RigName = rig.Name,
            RigSourcePath = rig.SourcePath,
            RootMotionBoneIndex = rig.RootMotionBoneIndex,
            ActiveClipIndex = activeClipIndex
        };

        foreach (var b in rig.Bones)
        {
            dto.Bones.Add(new BoneDto
            {
                Name = b.Name,
                Path = b.Path,
                ParentIndex = b.ParentIndex,
                Pos = [b.LocalBindPosition.X, b.LocalBindPosition.Y, b.LocalBindPosition.Z],
                Rot = [b.LocalBindRotation.X, b.LocalBindRotation.Y, b.LocalBindRotation.Z, b.LocalBindRotation.W],
                Scale = [b.LocalBindScale.X, b.LocalBindScale.Y, b.LocalBindScale.Z],
                IsSkinnedBone = b.IsSkinnedBone
            });
        }

        foreach (var clip in clips)
        {
            var cd = new ClipDto
            {
                Name = clip.Name,
                SourcePath = clip.SourcePath,
                Duration = clip.Duration,
                SampleRate = clip.SampleRate,
                Loop = clip.Loop
            };

            foreach (var t in clip.Tracks)
            {
                cd.Tracks.Add(new TrackDto
                {
                    BonePath = t.BonePath,
                    PosX = ToKeys(t.PosX),
                    PosY = ToKeys(t.PosY),
                    PosZ = ToKeys(t.PosZ),
                    RotX = ToKeys(t.RotX),
                    RotY = ToKeys(t.RotY),
                    RotZ = ToKeys(t.RotZ),
                    RotW = ToKeys(t.RotW),
                    ScaleX = ToKeys(t.ScaleX),
                    ScaleY = ToKeys(t.ScaleY),
                    ScaleZ = ToKeys(t.ScaleZ)
                });
            }

            foreach (var ev in clip.Events)
            {
                cd.Events.Add(new EventDto
                {
                    Time = ev.Time,
                    FunctionName = ev.FunctionName,
                    StringParam = ev.StringParameter,
                    FloatParam = ev.FloatParameter,
                    IntParam = ev.IntParameter
                });
            }

            if (clip.FloatCurves.Count > 0)
            {
                cd.FloatCurves = clip.FloatCurves.Select(fc => new FloatCurveDto
                {
                    Name = fc.Name,
                    Path = fc.Path,
                    Keys = ToKeys(fc.Curve)
                }).ToList();
            }

            if (clip.Hitboxes.Count > 0)
            {
                cd.Hitboxes = clip.Hitboxes.Select(hb => new HitboxDto
                {
                    Name = hb.Name,
                    BonePath = hb.BonePath,
                    Shape = (int)hb.Shape,
                    Offset = [hb.LocalOffset.X, hb.LocalOffset.Y, hb.LocalOffset.Z],
                    Size = [hb.Size.X, hb.Size.Y, hb.Size.Z],
                    StartTime = hb.StartTime,
                    EndTime = hb.EndTime,
                    IsHurtbox = hb.IsHurtbox
                }).ToList();
            }

            dto.Clips.Add(cd);
        }

        string json = JsonSerializer.Serialize(dto, JsonOptions);
        File.WriteAllText(filePath, json);
    }

    public static (Rig Rig, List<AnimationClip> Clips, int ActiveClipIndex) Load(string filePath)
    {
        string json = File.ReadAllText(filePath);
        var dto = JsonSerializer.Deserialize<ProjectData>(json, JsonOptions)
                  ?? throw new InvalidDataException($"Invalid .animproj file: {filePath}");

        var rig = new Rig
        {
            Name = dto.RigName,
            SourcePath = dto.RigSourcePath
        };

        for (int i = 0; i < dto.Bones.Count; i++)
        {
            var b = dto.Bones[i];
            rig.Bones.Add(new BoneNode
            {
                Index = i,
                Name = b.Name,
                Path = b.Path,
                ParentIndex = b.ParentIndex,
                LocalBindPosition = b.Pos.Length >= 3 ? new Vector3(b.Pos[0], b.Pos[1], b.Pos[2]) : Vector3.Zero,
                LocalBindRotation = b.Rot.Length >= 4 ? Quaternion.Normalize(new Quaternion(b.Rot[0], b.Rot[1], b.Rot[2], b.Rot[3])) : Quaternion.Identity,
                LocalBindScale = b.Scale.Length >= 3 ? new Vector3(b.Scale[0], b.Scale[1], b.Scale[2]) : Vector3.One,
                IsSkinnedBone = b.IsSkinnedBone
            });
        }

        // Compute inverse bind matrices from bind pose
        var world = new Matrix4x4[rig.Bones.Count];
        for (int i = 0; i < rig.Bones.Count; i++)
        {
            var b = rig.Bones[i];
            var local = Matrix4x4.CreateScale(b.LocalBindScale)
                      * Matrix4x4.CreateFromQuaternion(b.LocalBindRotation)
                      * Matrix4x4.CreateTranslation(b.LocalBindPosition);
            world[i] = b.ParentIndex >= 0 && b.ParentIndex < i ? local * world[b.ParentIndex] : local;
            if (Matrix4x4.Invert(world[i], out var inv))
                b.InverseBindMatrix = inv;
        }

        rig.RebuildLookupsAndBounds();
        if (dto.RootMotionBoneIndex >= 0 && dto.RootMotionBoneIndex < rig.Bones.Count)
            rig.RootMotionBoneIndex = dto.RootMotionBoneIndex;

        var clips = new List<AnimationClip>();
        foreach (var cd in dto.Clips)
        {
            var clip = new AnimationClip
            {
                Name = cd.Name,
                SourcePath = cd.SourcePath,
                Duration = cd.Duration,
                SampleRate = cd.SampleRate,
                Loop = cd.Loop
            };

            foreach (var td in cd.Tracks)
            {
                var track = clip.GetOrCreateTrack(td.BonePath);
                LoadKeys(track.PosX, td.PosX);
                LoadKeys(track.PosY, td.PosY);
                LoadKeys(track.PosZ, td.PosZ);
                LoadKeys(track.RotX, td.RotX);
                LoadKeys(track.RotY, td.RotY);
                LoadKeys(track.RotZ, td.RotZ);
                LoadKeys(track.RotW, td.RotW);
                LoadKeys(track.ScaleX, td.ScaleX);
                LoadKeys(track.ScaleY, td.ScaleY);
                LoadKeys(track.ScaleZ, td.ScaleZ);
            }

            foreach (var ev in cd.Events)
            {
                clip.Events.Add(new AnimationEventMarker
                {
                    Time = ev.Time,
                    FunctionName = ev.FunctionName,
                    StringParameter = ev.StringParam,
                    FloatParameter = ev.FloatParam,
                    IntParameter = ev.IntParam
                });
            }

            if (cd.FloatCurves != null)
            {
                foreach (var fcd in cd.FloatCurves)
                {
                    var fc = new CustomFloatCurve { Name = fcd.Name, Path = fcd.Path };
                    LoadKeys(fc.Curve, fcd.Keys);
                    clip.FloatCurves.Add(fc);
                }
            }

            if (cd.Hitboxes != null)
            {
                foreach (var hbd in cd.Hitboxes)
                {
                    clip.Hitboxes.Add(new HitboxVolume
                    {
                        Name = hbd.Name,
                        BonePath = hbd.BonePath,
                        Shape = (HitboxShape)hbd.Shape,
                        LocalOffset = hbd.Offset.Length >= 3 ? new Vector3(hbd.Offset[0], hbd.Offset[1], hbd.Offset[2]) : Vector3.Zero,
                        Size = hbd.Size.Length >= 3 ? new Vector3(hbd.Size[0], hbd.Size[1], hbd.Size[2]) : new Vector3(0.2f, 0.5f, 0.2f),
                        StartTime = hbd.StartTime,
                        EndTime = hbd.EndTime,
                        IsHurtbox = hbd.IsHurtbox
                    });
                }
            }

            clips.Add(clip);
        }

        return (rig, clips, dto.ActiveClipIndex);
    }

    private static List<KeyDto>? ToKeys(AnimationCurve curve)
    {
        if (curve.IsEmpty) return null;
        var list = new List<KeyDto>(curve.Count);
        for (int i = 0; i < curve.Count; i++)
        {
            var k = curve[i];
            list.Add(new KeyDto
            {
                T = k.Time,
                V = k.Value,
                In = k.InTangent,
                Out = k.OutTangent,
                InW = k.InWeight,
                OutW = k.OutWeight,
                W = k.Weighted,
                M = (int)k.Mode
            });
        }
        return list;
    }

    private static void LoadKeys(AnimationCurve curve, List<KeyDto>? keys)
    {
        if (keys == null || keys.Count == 0) return;
        foreach (var k in keys)
        {
            curve.AddKey(new Keyframe(k.T, k.V, k.In, k.Out, (TangentMode)k.M, k.InW, k.OutW, k.W));
        }
    }
}
