using System.Numerics;
using AnimationEditor.Core.Editing;
using AnimationEditor.Core.Evaluation;
using AnimationEditor.Core.Model;
using Silk.NET.OpenGL;

namespace AnimationEditor.Viewport;

public sealed class ViewportRenderOptions
{
    public bool ShowGrid { get; set; } = true;
    public bool ShowMesh { get; set; } = true;
    public bool ShowMannequinProxy { get; set; } = true;
    public bool ShowSkeleton { get; set; } = true;
    public bool SkeletonXRay { get; set; } = true;
    public bool Wireframe { get; set; } = false;

    public bool ShowMotionTrail { get; set; } = false;
    public bool ShowRootMotionPath { get; set; } = false;
    public bool ShowHitboxes { get; set; } = true;

    public bool OnionSkinEnabled { get; set; } = false;
    public int OnionSkinPrevCount { get; set; } = 2;
    public int OnionSkinNextCount { get; set; } = 2;
    public int OnionSkinFrameStep { get; set; } = 3;
}

/// <summary>
/// Manages the offscreen FBO color/depth target and orchestrates grid, skinned mesh, skeleton, and onion-skin ghost passes.
/// </summary>
public sealed class ViewportRenderer : IDisposable
{
    private readonly GL _gl;
    private readonly GridRenderer _grid;
    private readonly SkinnedMeshRenderer _meshRenderer;
    private readonly SkeletonRenderer _skeletonRenderer;
    private readonly SceneExtrasRenderer _extrasRenderer;

    private uint _fbo;
    private uint _colorTex;
    private uint _depthRbo;
    private PoseState? _ghostPoseBuffer;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public uint ColorTextureId => _colorTex;
    public OrbitCamera Camera { get; } = new();

    public ViewportRenderer(GL gl)
    {
        _gl = gl;
        _grid = new GridRenderer(gl);
        _meshRenderer = new SkinnedMeshRenderer(gl);
        _skeletonRenderer = new SkeletonRenderer(gl);
        _extrasRenderer = new SceneExtrasRenderer(gl);
        Resize(1280, 720);
    }

    public void SetRig(Rig? rig)
    {
        _meshRenderer.UploadRigMeshes(rig);
        _ghostPoseBuffer = rig != null ? new PoseState(rig.Bones.Count) : null;
        if (rig != null)
        {
            Camera.FrameBounds(rig.BoundsCenter, rig.BoundsRadius);
        }
    }

    public unsafe void Resize(int width, int height)
    {
        width = Math.Max(width, 1);
        height = Math.Max(height, 1);
        if (width == Width && height == Height && _fbo != 0) return;

        Width = width;
        Height = height;

        if (_fbo != 0)
        {
            _gl.DeleteFramebuffer(_fbo);
            _gl.DeleteTexture(_colorTex);
            _gl.DeleteRenderbuffer(_depthRbo);
        }

        _fbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);

        _colorTex = _gl.GenTexture();
        _gl.BindTexture(TextureTarget.Texture2D, _colorTex);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, null);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, _colorTex, 0);

        _depthRbo = _gl.GenRenderbuffer();
        _gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _depthRbo);
        _gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.Depth24Stencil8, (uint)width, (uint)height);
        _gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthStencilAttachment, RenderbufferTarget.Renderbuffer, _depthRbo);

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    public void Render(
        Rig? rig,
        AnimationClip? clip,
        PoseState? currentPose,
        float currentTime,
        PoseEvaluationOptions evalOptions,
        int selectedBoneIndex,
        ViewportRenderOptions options,
        IReadOnlyList<PropAttachment>? props = null,
        IReadOnlyList<FootSlideFrame>? footSlideFrames = null)
    {
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, _fbo);
        _gl.Viewport(0, 0, (uint)Width, (uint)Height);

        _gl.Enable(EnableCap.DepthTest);
        _gl.DepthMask(true);
        _gl.ClearColor(0.115f, 0.128f, 0.155f, 1.0f);
        _gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        float aspect = (float)Width / Math.Max(1, Height);
        var view = Camera.GetViewMatrix();
        var proj = Camera.GetProjectionMatrix(aspect);
        var camPos = Camera.Position;

        // 1. Onion Skinning / Ghost passes (drawn behind main character)
        if (options.OnionSkinEnabled && rig != null && clip != null && _ghostPoseBuffer != null && clip.Duration > 1e-4f)
        {
            float fps = clip.SampleRate > 1f ? clip.SampleRate : 30f;
            float dt = options.OnionSkinFrameStep / fps;

            for (int i = options.OnionSkinPrevCount; i >= 1; i--)
            {
                float t = WrapOrClamp(currentTime - i * dt, clip.Duration, clip.Loop);
                float alpha = 0.34f / i;
                var tint = new Vector4(0.22f, 0.72f, 1.0f, alpha);
                RenderGhost(rig, clip, t, evalOptions, view, proj, camPos, tint, options);
            }

            for (int i = options.OnionSkinNextCount; i >= 1; i--)
            {
                float t = WrapOrClamp(currentTime + i * dt, clip.Duration, clip.Loop);
                float alpha = 0.34f / i;
                var tint = new Vector4(1.0f, 0.45f, 0.28f, alpha);
                RenderGhost(rig, clip, t, evalOptions, view, proj, camPos, tint, options);
            }
        }

        // 2. Main character skinned mesh OR stylized mannequin proxy for skeleton-only rigs
        bool hasSolidBody = false;
        if (rig != null && currentPose != null && options.ShowMesh && _meshRenderer.HasMeshes)
        {
            _meshRenderer.Render(currentPose, view, proj, camPos, options.Wireframe);
            hasSolidBody = true;
        }
        else if (rig != null && currentPose != null && options.ShowMannequinProxy)
        {
            _extrasRenderer.RenderMannequinProxy(rig, currentPose, view, proj, camPos);
            hasSolidBody = true;
        }

        // 3. Attached proxy weapons / props
        if (rig != null && currentPose != null && props != null && props.Count > 0)
        {
            _extrasRenderer.RenderProps(rig, currentPose, props, view, proj, camPos);
        }

        // 4. Infinite anti-aliased ground grid
        if (options.ShowGrid)
        {
            _grid.Render(view, proj, camPos);
        }

        // 5. 3D Motion Trails, Root Motion Floor Path, Foot-Slide Warning Rings
        _extrasRenderer.RenderDebugLines(
            rig,
            clip,
            evalOptions,
            currentTime,
            selectedBoneIndex,
            options.ShowMotionTrail,
            options.ShowRootMotionPath,
            footSlideFrames,
            view,
            proj);

        // 6. Active 3D Hitbox / Hurtbox Volumes
        if (rig != null && currentPose != null && clip != null && options.ShowHitboxes && clip.Hitboxes.Count > 0)
        {
            _extrasRenderer.RenderHitboxes(rig, currentPose, clip.Hitboxes, currentTime, view, proj, camPos);
        }

        // 7. Skeleton overlay
        if (rig != null && currentPose != null && (options.ShowSkeleton || !hasSolidBody))
        {
            bool useXRay = options.SkeletonXRay && hasSolidBody;
            _skeletonRenderer.Render(rig, currentPose, view, proj, camPos, selectedBoneIndex, useXRay);
        }

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
    }

    private void RenderGhost(
        Rig rig,
        AnimationClip clip,
        float time,
        PoseEvaluationOptions evalOptions,
        in Matrix4x4 view,
        in Matrix4x4 proj,
        Vector3 camPos,
        Vector4 tint,
        ViewportRenderOptions options)
    {
        PoseEvaluator.Evaluate(rig, clip, time, _ghostPoseBuffer!, evalOptions);
        if (_meshRenderer.HasMeshes && options.ShowMesh)
        {
            _meshRenderer.Render(_ghostPoseBuffer!, view, proj, camPos, wireframe: false, ghostTint: tint);
        }
        else
        {
            _skeletonRenderer.Render(rig, _ghostPoseBuffer!, view, proj, camPos, selectedBoneIndex: -1, xRay: false, ghostTint: tint);
        }
    }

    /// <summary>
    /// Picks the closest bone joint to a screen-space UV click inside the viewport.
    /// </summary>
    public int PickBone(Rig rig, PoseState pose, float u, float v)
    {
        float aspect = (float)Width / Math.Max(1, Height);
        var (origin, dir) = Camera.ScreenPointToRay(u, v, aspect);

        float pickRadius = Math.Clamp(rig.BoundsRadius * 0.045f, 0.025f, 0.09f);
        int bestBone = -1;
        float bestRayDist = float.PositiveInfinity;

        for (int i = 0; i < rig.Bones.Count; i++)
        {
            if (i == 0 && rig.Bones[0].Name.Equals("RootNode", StringComparison.OrdinalIgnoreCase)) continue;
            Vector3 jointPos = pose.WorldMatrices[i].Translation;
            Vector3 toJoint = jointPos - origin;
            float t = Vector3.Dot(toJoint, dir);
            if (t <= 0f) continue;

            Vector3 closest = origin + dir * t;
            float perpDist = Vector3.Distance(closest, jointPos);
            if (perpDist <= pickRadius && t < bestRayDist)
            {
                bestRayDist = t;
                bestBone = i;
            }
        }

        return bestBone;
    }

    private static float WrapOrClamp(float t, float duration, bool loop)
    {
        if (duration <= 1e-6f) return 0f;
        if (!loop) return Math.Clamp(t, 0f, duration);
        float m = t % duration;
        return m < 0f ? m + duration : m;
    }

    public void Dispose()
    {
        if (_fbo != 0)
        {
            _gl.DeleteFramebuffer(_fbo);
            _gl.DeleteTexture(_colorTex);
            _gl.DeleteRenderbuffer(_depthRbo);
        }
        _grid.Dispose();
        _meshRenderer.Dispose();
        _skeletonRenderer.Dispose();
        _extrasRenderer.Dispose();
    }
}
