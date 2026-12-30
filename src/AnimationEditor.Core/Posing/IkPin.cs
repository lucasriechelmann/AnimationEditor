using System.Numerics;

namespace AnimationEditor.Core.Posing;

public enum IkSolverType
{
    TwoBone,
    Fabrik
}

/// <summary>
/// Represents an active world-space IK target pinning a limb or bone chain.
/// </summary>
public sealed class IkPin
{
    public string Name { get; set; } = "IK Pin";
    public IkSolverType SolverType { get; set; } = IkSolverType.TwoBone;
    public int EndBoneIndex { get; set; } = -1;
    public int ChainLength { get; set; } = 3; // Number of joints including root & end (3 = 2 bones)
    public Vector3 TargetPosition { get; set; }
    public Vector3 PolePosition { get; set; }
    public bool UsePoleTarget { get; set; } = true;
    public bool Enabled { get; set; } = true;
}
