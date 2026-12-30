using System.Numerics;
using AnimationEditor.Core.Math;
using AnimationEditor.Core.Model;

namespace AnimationEditor.Core.Rigging;

/// <summary>
/// Creates a built-in articulated humanoid rig + idle animation so the editor opens with a live preview immediately.
/// </summary>
public static class ProceduralRigFactory
{
    public static (Rig Rig, AnimationClip IdleClip) CreateDefaultHumanoid()
    {
        var rig = new Rig { Name = "Default Humanoid (Procedural)" };

        int AddBone(string name, int parent, Vector3 localPos)
        {
            int idx = rig.Bones.Count;
            string path = parent >= 0 ? $"{rig.Bones[parent].Path}/{name}" : name;
            rig.Bones.Add(new BoneNode
            {
                Index = idx,
                Name = name,
                Path = path,
                ParentIndex = parent,
                LocalBindPosition = localPos,
                LocalBindRotation = Quaternion.Identity,
                LocalBindScale = Vector3.One,
                IsSkinnedBone = true
            });
            return idx;
        }

        int root = AddBone("Root", -1, Vector3.Zero);
        int hips = AddBone("Hips", root, new Vector3(0f, 0.96f, 0f));
        int spine = AddBone("Spine", hips, new Vector3(0f, 0.14f, 0f));
        int chest = AddBone("Chest", spine, new Vector3(0f, 0.22f, 0f));
        int neck = AddBone("Neck", chest, new Vector3(0f, 0.22f, 0f));
        int head = AddBone("Head", neck, new Vector3(0f, 0.12f, 0f));
        _ = AddBone("HeadTop", head, new Vector3(0f, 0.20f, 0f));

        int lShoulder = AddBone("LeftShoulder", chest, new Vector3(0.08f, 0.16f, 0f));
        int lUpperArm = AddBone("LeftUpperArm", lShoulder, new Vector3(0.11f, 0f, 0f));
        int lForeArm = AddBone("LeftForeArm", lUpperArm, new Vector3(0.28f, -0.04f, 0f));
        int lHand = AddBone("LeftHand", lForeArm, new Vector3(0.25f, -0.02f, 0f));
        _ = AddBone("LeftHandTip", lHand, new Vector3(0.12f, 0f, 0f));

        int rShoulder = AddBone("RightShoulder", chest, new Vector3(-0.08f, 0.16f, 0f));
        int rUpperArm = AddBone("RightUpperArm", rShoulder, new Vector3(-0.11f, 0f, 0f));
        int rForeArm = AddBone("RightForeArm", rUpperArm, new Vector3(-0.28f, -0.04f, 0f));
        int rHand = AddBone("RightHand", rForeArm, new Vector3(-0.25f, -0.02f, 0f));
        _ = AddBone("RightHandTip", rHand, new Vector3(-0.12f, 0f, 0f));

        int lUpperLeg = AddBone("LeftUpperLeg", hips, new Vector3(0.10f, -0.05f, 0f));
        int lLowerLeg = AddBone("LeftLowerLeg", lUpperLeg, new Vector3(0f, -0.43f, 0f));
        int lFoot = AddBone("LeftFoot", lLowerLeg, new Vector3(0f, -0.42f, 0f));
        _ = AddBone("LeftToe", lFoot, new Vector3(0f, -0.06f, 0.15f));

        int rUpperLeg = AddBone("RightUpperLeg", hips, new Vector3(-0.10f, -0.05f, 0f));
        int rLowerLeg = AddBone("RightLowerLeg", rUpperLeg, new Vector3(0f, -0.43f, 0f));
        int rFoot = AddBone("RightFoot", rLowerLeg, new Vector3(0f, -0.42f, 0f));
        _ = AddBone("RightToe", rFoot, new Vector3(0f, -0.06f, 0.15f));

        // Compute inverse bind matrices
        var world = new Matrix4x4[rig.Bones.Count];
        for (int i = 0; i < rig.Bones.Count; i++)
        {
            var b = rig.Bones[i];
            var local = Matrix4x4.CreateTranslation(b.LocalBindPosition);
            world[i] = b.ParentIndex >= 0 ? local * world[b.ParentIndex] : local;
            Matrix4x4.Invert(world[i], out var inv);
            b.InverseBindMatrix = inv;
        }

        rig.RebuildLookupsAndBounds();

        // Create a smooth breathing & subtle weight-shift idle clip
        var clip = new AnimationClip
        {
            Name = "Procedural_Idle",
            Duration = 2.0f,
            SampleRate = 30f,
            Loop = true
        };

        var hipsTrack = clip.GetOrCreateTrack(rig.Bones[hips].Path);
        hipsTrack.AddPositionKey(0.0f, new Vector3(0f, 0.96f, 0f), TangentMode.Auto);
        hipsTrack.AddPositionKey(1.0f, new Vector3(0.02f, 0.935f, 0f), TangentMode.Auto);
        hipsTrack.AddPositionKey(2.0f, new Vector3(0f, 0.96f, 0f), TangentMode.Auto);

        var chestTrack = clip.GetOrCreateTrack(rig.Bones[chest].Path);
        chestTrack.AddRotationKey(0.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(0f, 0f, 0f)), TangentMode.Auto);
        chestTrack.AddRotationKey(1.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(4f, 5f, 0f)), TangentMode.Auto);
        chestTrack.AddRotationKey(2.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(0f, 0f, 0f)), TangentMode.Auto);

        var lArmTrack = clip.GetOrCreateTrack(rig.Bones[lUpperArm].Path);
        lArmTrack.AddRotationKey(0.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(0f, 0f, -62f)), TangentMode.Auto);
        lArmTrack.AddRotationKey(1.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(6f, 0f, -56f)), TangentMode.Auto);
        lArmTrack.AddRotationKey(2.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(0f, 0f, -62f)), TangentMode.Auto);

        var rArmTrack = clip.GetOrCreateTrack(rig.Bones[rUpperArm].Path);
        rArmTrack.AddRotationKey(0.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(0f, 0f, 62f)), TangentMode.Auto);
        rArmTrack.AddRotationKey(1.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(-6f, 0f, 56f)), TangentMode.Auto);
        rArmTrack.AddRotationKey(2.0f, CoordinateSpace.EulerDegreesToQuaternion(new Vector3(0f, 0f, 62f)), TangentMode.Auto);

        foreach (var t in clip.Tracks)
        {
            t.EnsureQuaternionContinuity();
            t.PosX.RecomputeTangents();
            t.PosY.RecomputeTangents();
            t.PosZ.RecomputeTangents();
            t.RotX.RecomputeTangents();
            t.RotY.RecomputeTangents();
            t.RotZ.RecomputeTangents();
            t.RotW.RecomputeTangents();
        }

        return (rig, clip);
    }
}
