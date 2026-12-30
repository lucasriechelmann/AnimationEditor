namespace AnimationEditor.Core.Math;

public enum TangentMode
{
    Auto = 0,
    Linear = 1,
    Flat = 2,
    Free = 3,
    Broken = 4,
    Stepped = 5
}

/// <summary>
/// A single scalar keyframe supporting standard and Unity-compatible weighted cubic Hermite tangents.
/// </summary>
public struct Keyframe
{
    public float Time;
    public float Value;
    public float InTangent;
    public float OutTangent;
    public float InWeight;
    public float OutWeight;
    public bool Weighted;
    public TangentMode Mode;

    public Keyframe(
        float time,
        float value,
        float inTangent = 0f,
        float outTangent = 0f,
        TangentMode mode = TangentMode.Auto,
        float inWeight = 1f / 3f,
        float outWeight = 1f / 3f,
        bool weighted = false)
    {
        Time = time;
        Value = value;
        InTangent = inTangent;
        OutTangent = outTangent;
        InWeight = inWeight;
        OutWeight = outWeight;
        Weighted = weighted;
        Mode = mode;
    }
}

/// <summary>
/// Sorted scalar animation curve supporting stepped, linear, standard cubic Hermite, and weighted cubic Hermite interpolation.
/// </summary>
public sealed class AnimationCurve
{
    private readonly List<Keyframe> _keys = new();

    public IReadOnlyList<Keyframe> Keys => _keys;
    public int Count => _keys.Count;
    public bool IsEmpty => _keys.Count == 0;

    public float StartTime => _keys.Count > 0 ? _keys[0].Time : 0f;
    public float EndTime => _keys.Count > 0 ? _keys[^1].Time : 0f;

    public Keyframe this[int index]
    {
        get => _keys[index];
        set => _keys[index] = value;
    }

    public int AddKey(Keyframe key)
    {
        // Replace key if within epsilon of an existing key time
        for (int i = 0; i < _keys.Count; i++)
        {
            if (MathF.Abs(_keys[i].Time - key.Time) < 1e-5f)
            {
                _keys[i] = key;
                return i;
            }
            if (_keys[i].Time > key.Time)
            {
                _keys.Insert(i, key);
                return i;
            }
        }
        _keys.Add(key);
        return _keys.Count - 1;
    }

    public int AddKey(float time, float value, TangentMode mode = TangentMode.Linear)
        => AddKey(new Keyframe(time, value, 0f, 0f, mode));

    public void AddKeysSortedUnsafe(IEnumerable<Keyframe> sortedKeys)
    {
        _keys.AddRange(sortedKeys);
    }

    public void RemoveKeyAt(int index)
    {
        if (index >= 0 && index < _keys.Count)
            _keys.RemoveAt(index);
    }

    public void Clear() => _keys.Clear();

    public void SortKeys()
    {
        _keys.Sort((a, b) => a.Time.CompareTo(b.Time));
    }

    /// <summary>
    /// Evaluates the curve at the specified time in seconds.
    /// </summary>
    public float Evaluate(float time)
    {
        int count = _keys.Count;
        if (count == 0) return 0f;
        if (count == 1 || time <= _keys[0].Time) return _keys[0].Value;
        if (time >= _keys[count - 1].Time) return _keys[count - 1].Value;

        // Binary search for segment [lo, lo + 1]
        int lo = 0;
        int hi = count - 1;
        while (hi - lo > 1)
        {
            int mid = (lo + hi) >> 1;
            if (_keys[mid].Time <= time) lo = mid;
            else hi = mid;
        }

        Keyframe k0 = _keys[lo];
        Keyframe k1 = _keys[lo + 1];

        float dt = k1.Time - k0.Time;
        if (dt <= 1e-7f) return k0.Value;

        if (k0.Mode == TangentMode.Stepped || float.IsPositiveInfinity(k0.OutTangent) || float.IsPositiveInfinity(k1.InTangent))
            return k0.Value;

        if (k0.Mode == TangentMode.Linear && k1.Mode == TangentMode.Linear && !k0.Weighted && !k1.Weighted)
        {
            float alpha = (time - k0.Time) / dt;
            return k0.Value + (k1.Value - k0.Value) * alpha;
        }

        if (k0.Weighted || k1.Weighted)
        {
            return EvaluateWeightedBezier(k0, k1, time, dt);
        }

        return EvaluateCubicHermite(k0, k1, (time - k0.Time) / dt, dt);
    }

    private static float EvaluateCubicHermite(in Keyframe k0, in Keyframe k1, float t, float dt)
    {
        float t2 = t * t;
        float t3 = t2 * t;

        float h00 = 2f * t3 - 3f * t2 + 1f;
        float h10 = t3 - 2f * t2 + t;
        float h01 = -2f * t3 + 3f * t2;
        float h11 = t3 - t2;

        return h00 * k0.Value
             + h10 * (k0.OutTangent * dt)
             + h01 * k1.Value
             + h11 * (k1.InTangent * dt);
    }

    private static float EvaluateWeightedBezier(in Keyframe k0, in Keyframe k1, float time, float dt)
    {
        float w0 = k0.Weighted ? System.Math.Clamp(k0.OutWeight, 0.0001f, 1f) : (1f / 3f);
        float w1 = k1.Weighted ? System.Math.Clamp(k1.InWeight, 0.0001f, 1f) : (1f / 3f);

        float x1 = w0;
        float x2 = 1f - w1;
        float targetX = (time - k0.Time) / dt;

        // Solve cubic Bezier X(u) = targetX for u in [0, 1] using Newton-Raphson with bisection safeguard
        float u = targetX;
        float lo = 0f, hi = 1f;
        for (int iter = 0; iter < 8; iter++)
        {
            float inv = 1f - u;
            float x = 3f * inv * inv * u * x1 + 3f * inv * u * u * x2 + u * u * u;
            float err = x - targetX;
            if (MathF.Abs(err) < 1e-6f) break;

            if (err < 0f) lo = u; else hi = u;

            float dx = 3f * inv * inv * x1 + 6f * inv * u * (x2 - x1) + 3f * u * u * (1f - x2);
            if (MathF.Abs(dx) > 1e-6f)
            {
                float nextU = u - err / dx;
                u = (nextU > lo && nextU < hi) ? nextU : 0.5f * (lo + hi);
            }
            else
            {
                u = 0.5f * (lo + hi);
            }
        }

        float p0 = k0.Value;
        float p1 = k0.Value + k0.OutTangent * (dt * w0);
        float p2 = k1.Value - k1.InTangent * (dt * w1);
        float p3 = k1.Value;

        float omt = 1f - u;
        return omt * omt * omt * p0
             + 3f * omt * omt * u * p1
             + 3f * omt * u * u * p2
             + u * u * u * p3;
    }

    /// <summary>
    /// Recomputes smooth clamped tangents for keys set to Auto or Linear.
    /// </summary>
    public void RecomputeTangents()
    {
        int n = _keys.Count;
        if (n < 2) return;

        for (int i = 0; i < n; i++)
        {
            var k = _keys[i];
            if (k.Mode == TangentMode.Flat)
            {
                k.InTangent = 0f;
                k.OutTangent = 0f;
                _keys[i] = k;
                continue;
            }
            if (k.Mode == TangentMode.Linear)
            {
                k.InTangent = i > 0 ? Slope(_keys[i - 1], k) : 0f;
                k.OutTangent = i < n - 1 ? Slope(k, _keys[i + 1]) : 0f;
                _keys[i] = k;
                continue;
            }
            if (k.Mode == TangentMode.Auto)
            {
                if (i == 0)
                {
                    float s = Slope(k, _keys[1]);
                    k.InTangent = s;
                    k.OutTangent = s;
                }
                else if (i == n - 1)
                {
                    float s = Slope(_keys[n - 2], k);
                    k.InTangent = s;
                    k.OutTangent = s;
                }
                else
                {
                    float sPrev = Slope(_keys[i - 1], k);
                    float sNext = Slope(k, _keys[i + 1]);
                    // Clamped Fritsch-Carlson style tangent prevents overshoot on extrema
                    float tangent = (sPrev * sNext <= 0f) ? 0f : 0.5f * (sPrev + sNext);
                    k.InTangent = tangent;
                    k.OutTangent = tangent;
                }
                _keys[i] = k;
            }
        }
    }

    private static float Slope(in Keyframe a, in Keyframe b)
    {
        float dt = b.Time - a.Time;
        return dt > 1e-6f ? (b.Value - a.Value) / dt : 0f;
    }

    public AnimationCurve Clone()
    {
        var copy = new AnimationCurve();
        copy._keys.AddRange(_keys);
        return copy;
    }
}
