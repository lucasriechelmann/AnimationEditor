using AnimationEditor.Core.Math;
using Xunit;

namespace AnimationEditor.Tests;

public class HermiteCurveTests
{
    [Fact]
    public void LinearCurve_EvaluatesMidpointAccurately()
    {
        var curve = new AnimationCurve();
        curve.AddKey(0f, 2f, TangentMode.Linear);
        curve.AddKey(2f, 10f, TangentMode.Linear);

        Assert.Equal(2f, curve.Evaluate(-1f), 4);
        Assert.Equal(6f, curve.Evaluate(1f), 4);
        Assert.Equal(10f, curve.Evaluate(5f), 4);
    }

    [Fact]
    public void FlatCubicHermite_MatchesSmoothstep()
    {
        var curve = new AnimationCurve();
        curve.AddKey(new Keyframe(0f, 0f, 0f, 0f, TangentMode.Flat));
        curve.AddKey(new Keyframe(1f, 1f, 0f, 0f, TangentMode.Flat));

        // Smoothstep(0.25) = 3*(0.25)^2 - 2*(0.25)^3 = 0.15625
        Assert.Equal(0.15625f, curve.Evaluate(0.25f), 5);
        Assert.Equal(0.5f, curve.Evaluate(0.5f), 5);
    }

    [Fact]
    public void WeightedBezier_WithStandardOneThirdWeights_MatchesStandardHermite()
    {
        var standard = new AnimationCurve();
        standard.AddKey(new Keyframe(0f, 0f, 0f, 2.5f, TangentMode.Free, weighted: false));
        standard.AddKey(new Keyframe(2f, 3f, -1.0f, 0f, TangentMode.Free, weighted: false));

        var weighted = new AnimationCurve();
        weighted.AddKey(new Keyframe(0f, 0f, 0f, 2.5f, TangentMode.Free, 1f / 3f, 1f / 3f, weighted: true));
        weighted.AddKey(new Keyframe(2f, 3f, -1.0f, 0f, TangentMode.Free, 1f / 3f, 1f / 3f, weighted: true));

        for (float t = 0f; t <= 2f; t += 0.1f)
        {
            Assert.InRange(MathF.Abs(standard.Evaluate(t) - weighted.Evaluate(t)), 0f, 1e-4f);
        }
    }

    [Fact]
    public void SteppedCurve_HoldsPreviousValue()
    {
        var curve = new AnimationCurve();
        curve.AddKey(0f, 5f, TangentMode.Stepped);
        curve.AddKey(1f, 20f, TangentMode.Stepped);

        Assert.Equal(5f, curve.Evaluate(0.99f), 4);
        Assert.Equal(20f, curve.Evaluate(1.0f), 4);
    }
}
