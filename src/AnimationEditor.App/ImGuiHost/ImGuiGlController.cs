using System.Numerics;
using System.Runtime.CompilerServices;
using Hexa.NET.ImGui;
using Hexa.NET.ImGuizmo;
using Silk.NET.Input;
using Silk.NET.OpenGL;
using Silk.NET.Windowing;

namespace AnimationEditor.App.ImGuiHost;

/// <summary>
/// Clean Silk.NET OpenGL 3.3 + Input backend for Hexa.NET.ImGui (Docking) and Hexa.NET.ImGuizmo.
/// Avoids native GLFW symbol conflicts and gives deterministic control over DPI, docking, and shortcuts.
/// </summary>
public sealed unsafe class ImGuiGlController : IDisposable
{
    private readonly GL _gl;
    private readonly IWindow _window;
    private readonly IInputContext _input;
    private ImGuiContextPtr _context;

    private uint _shaderProgram;
    private uint _fontTexture;
    private uint _vao, _vbo, _ebo;
    private int _attribTex, _attribProjMtx;
    private int _vboSize = 1024 * 64;
    private int _eboSize = 1024 * 32;

    private const string VertexShader = """
        #version 330 core
        layout (location = 0) in vec2 Position;
        layout (location = 1) in vec2 UV;
        layout (location = 2) in vec4 Color;
        uniform mat4 ProjMtx;
        out vec2 Frag_UV;
        out vec4 Frag_Color;
        void main() {
            Frag_UV = UV;
            Frag_Color = Color;
            gl_Position = ProjMtx * vec4(Position.xy, 0.0, 1.0);
        }
        """;

    private const string FragmentShader = """
        #version 330 core
        in vec2 Frag_UV;
        in vec4 Frag_Color;
        uniform sampler2D Texture;
        layout (location = 0) out vec4 Out_Color;
        void main() {
            Out_Color = Frag_Color * texture(Texture, Frag_UV.st);
        }
        """;

    public ImGuiGlController(GL gl, IWindow window, IInputContext input)
    {
        _gl = gl;
        _window = window;
        _input = input;

        _context = ImGui.CreateContext();
        ImGui.SetCurrentContext(_context);
        ImGuizmo.SetImGuiContext(_context);

        var io = ImGui.GetIO();
        io.ConfigFlags |= ImGuiConfigFlags.NavEnableKeyboard | ImGuiConfigFlags.DockingEnable;
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset | ImGuiBackendFlags.RendererHasTextures;

        ConfigureFonts(io);
        ApplyDarkStudioTheme();
        CreateDeviceObjects();
        HookInputEvents();
    }

    private static void ConfigureFonts(ImGuiIOPtr io)
    {
        string[] fontCandidates =
        [
            @"C:\Windows\Fonts\segoeui.ttf",
            "/usr/share/fonts/truetype/ubuntu/Ubuntu-R.ttf",
            "/usr/share/fonts/truetype/ubuntu/Ubuntu[wdth,wght].ttf",
            "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf",
            "/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf",
            "/usr/share/fonts/truetype/noto/NotoSans-Regular.ttf",
            "/usr/share/fonts/TTF/DejaVuSans.ttf",
            "/System/Library/Fonts/SFNS.ttf",
            "/System/Library/Fonts/Supplemental/Arial.ttf"
        ];

        foreach (string path in fontCandidates)
        {
            if (File.Exists(path))
            {
                io.Fonts.AddFontFromFileTTF(path, 16.0f);
                return;
            }
        }

        io.Fonts.AddFontDefault();
    }

    private static void ApplyDarkStudioTheme()
    {
        ImGui.StyleColorsDark();
        var style = ImGui.GetStyle();
        style.WindowRounding = 4f;
        style.ChildRounding = 3f;
        style.FrameRounding = 3f;
        style.PopupRounding = 4f;
        style.ScrollbarRounding = 6f;
        style.GrabRounding = 3f;
        style.TabRounding = 3f;
        style.WindowBorderSize = 1f;
        style.FramePadding = new Vector2(7f, 4f);
        style.ItemSpacing = new Vector2(7f, 5f);
        style.IndentSpacing = 16f;

        var c = style.Colors;
        c[(int)ImGuiCol.WindowBg] = new Vector4(0.105f, 0.115f, 0.135f, 1.0f);
        c[(int)ImGuiCol.ChildBg] = new Vector4(0.095f, 0.105f, 0.125f, 1.0f);
        c[(int)ImGuiCol.PopupBg] = new Vector4(0.125f, 0.138f, 0.165f, 0.98f);
        c[(int)ImGuiCol.Border] = new Vector4(0.22f, 0.25f, 0.30f, 0.70f);
        c[(int)ImGuiCol.FrameBg] = new Vector4(0.155f, 0.172f, 0.205f, 1.0f);
        c[(int)ImGuiCol.FrameBgHovered] = new Vector4(0.21f, 0.235f, 0.28f, 1.0f);
        c[(int)ImGuiCol.FrameBgActive] = new Vector4(0.24f, 0.275f, 0.33f, 1.0f);
        c[(int)ImGuiCol.TitleBg] = new Vector4(0.085f, 0.095f, 0.115f, 1.0f);
        c[(int)ImGuiCol.TitleBgActive] = new Vector4(0.12f, 0.135f, 0.165f, 1.0f);
        c[(int)ImGuiCol.MenuBarBg] = new Vector4(0.09f, 0.10f, 0.12f, 1.0f);
        c[(int)ImGuiCol.Tab] = new Vector4(0.12f, 0.135f, 0.165f, 1.0f);
        c[(int)ImGuiCol.TabHovered] = new Vector4(0.22f, 0.45f, 0.72f, 0.85f);
        c[(int)ImGuiCol.TabSelected] = new Vector4(0.19f, 0.38f, 0.62f, 1.0f);
        c[(int)ImGuiCol.TabDimmed] = new Vector4(0.095f, 0.105f, 0.13f, 1.0f);
        c[(int)ImGuiCol.TabDimmedSelected] = new Vector4(0.145f, 0.24f, 0.38f, 1.0f);
        c[(int)ImGuiCol.Header] = new Vector4(0.19f, 0.36f, 0.58f, 0.55f);
        c[(int)ImGuiCol.HeaderHovered] = new Vector4(0.24f, 0.46f, 0.72f, 0.75f);
        c[(int)ImGuiCol.HeaderActive] = new Vector4(0.26f, 0.52f, 0.82f, 0.90f);
        c[(int)ImGuiCol.Button] = new Vector4(0.18f, 0.205f, 0.25f, 1.0f);
        c[(int)ImGuiCol.ButtonHovered] = new Vector4(0.24f, 0.46f, 0.72f, 0.90f);
        c[(int)ImGuiCol.ButtonActive] = new Vector4(0.28f, 0.54f, 0.85f, 1.0f);
        c[(int)ImGuiCol.CheckMark] = new Vector4(0.38f, 0.74f, 1.0f, 1.0f);
        c[(int)ImGuiCol.SliderGrab] = new Vector4(0.32f, 0.62f, 0.92f, 1.0f);
        c[(int)ImGuiCol.SliderGrabActive] = new Vector4(0.45f, 0.76f, 1.0f, 1.0f);
        c[(int)ImGuiCol.DockingPreview] = new Vector4(0.28f, 0.62f, 0.95f, 0.65f);
    }

    private void HookInputEvents()
    {
        foreach (var kb in _input.Keyboards)
        {
            kb.KeyDown += (_, key, _) => OnKeyEvent(key, true);
            kb.KeyUp += (_, key, _) => OnKeyEvent(key, false);
            kb.KeyChar += (_, ch) => ImGui.GetIO().AddInputCharacter(ch);
        }

        foreach (var mouse in _input.Mice)
        {
            mouse.MouseMove += (_, pos) => ImGui.GetIO().AddMousePosEvent(pos.X, pos.Y);
            mouse.MouseDown += (_, btn) => OnMouseButton(btn, true);
            mouse.MouseUp += (_, btn) => OnMouseButton(btn, false);
            mouse.Scroll += (_, wheel) => ImGui.GetIO().AddMouseWheelEvent(wheel.X, wheel.Y);
        }
    }

    private static void OnMouseButton(MouseButton btn, bool down)
    {
        int mapped = btn switch
        {
            MouseButton.Left => 0,
            MouseButton.Right => 1,
            MouseButton.Middle => 2,
            MouseButton.Button4 => 3,
            MouseButton.Button5 => 4,
            _ => -1
        };
        if (mapped >= 0) ImGui.GetIO().AddMouseButtonEvent(mapped, down);
    }

    private static void OnKeyEvent(Key key, bool down)
    {
        var io = ImGui.GetIO();
        var mapped = MapKey(key);
        if (mapped != ImGuiKey.None)
            io.AddKeyEvent(mapped, down);

        if (key is Key.ControlLeft or Key.ControlRight) io.AddKeyEvent(ImGuiKey.ModCtrl, down);
        if (key is Key.ShiftLeft or Key.ShiftRight) io.AddKeyEvent(ImGuiKey.ModShift, down);
        if (key is Key.AltLeft or Key.AltRight) io.AddKeyEvent(ImGuiKey.ModAlt, down);
        if (key is Key.SuperLeft or Key.SuperRight) io.AddKeyEvent(ImGuiKey.ModSuper, down);
    }

    private static ImGuiKey MapKey(Key key) => key switch
    {
        Key.Tab => ImGuiKey.Tab,
        Key.Left => ImGuiKey.LeftArrow,
        Key.Right => ImGuiKey.RightArrow,
        Key.Up => ImGuiKey.UpArrow,
        Key.Down => ImGuiKey.DownArrow,
        Key.PageUp => ImGuiKey.PageUp,
        Key.PageDown => ImGuiKey.PageDown,
        Key.Home => ImGuiKey.Home,
        Key.End => ImGuiKey.End,
        Key.Insert => ImGuiKey.Insert,
        Key.Delete => ImGuiKey.Delete,
        Key.Backspace => ImGuiKey.Backspace,
        Key.Space => ImGuiKey.Space,
        Key.Enter => ImGuiKey.Enter,
        Key.Escape => ImGuiKey.Escape,
        Key.Apostrophe => ImGuiKey.Apostrophe,
        Key.Comma => ImGuiKey.Comma,
        Key.Minus => ImGuiKey.Minus,
        Key.Period => ImGuiKey.Period,
        Key.Slash => ImGuiKey.Slash,
        Key.Semicolon => ImGuiKey.Semicolon,
        Key.Equal => ImGuiKey.Equal,
        Key.LeftBracket => ImGuiKey.LeftBracket,
        Key.BackSlash => ImGuiKey.Backslash,
        Key.RightBracket => ImGuiKey.RightBracket,
        Key.GraveAccent => ImGuiKey.GraveAccent,
        Key.Number0 => ImGuiKey.Key0,
        Key.Number1 => ImGuiKey.Key1,
        Key.Number2 => ImGuiKey.Key2,
        Key.Number3 => ImGuiKey.Key3,
        Key.Number4 => ImGuiKey.Key4,
        Key.Number5 => ImGuiKey.Key5,
        Key.Number6 => ImGuiKey.Key6,
        Key.Number7 => ImGuiKey.Key7,
        Key.Number8 => ImGuiKey.Key8,
        Key.Number9 => ImGuiKey.Key9,
        Key.A => ImGuiKey.A,
        Key.B => ImGuiKey.B,
        Key.C => ImGuiKey.C,
        Key.D => ImGuiKey.D,
        Key.E => ImGuiKey.E,
        Key.F => ImGuiKey.F,
        Key.G => ImGuiKey.G,
        Key.H => ImGuiKey.H,
        Key.I => ImGuiKey.I,
        Key.J => ImGuiKey.J,
        Key.K => ImGuiKey.K,
        Key.L => ImGuiKey.L,
        Key.M => ImGuiKey.M,
        Key.N => ImGuiKey.N,
        Key.O => ImGuiKey.O,
        Key.P => ImGuiKey.P,
        Key.Q => ImGuiKey.Q,
        Key.R => ImGuiKey.R,
        Key.S => ImGuiKey.S,
        Key.T => ImGuiKey.T,
        Key.U => ImGuiKey.U,
        Key.V => ImGuiKey.V,
        Key.W => ImGuiKey.W,
        Key.X => ImGuiKey.X,
        Key.Y => ImGuiKey.Y,
        Key.Z => ImGuiKey.Z,
        Key.F1 => ImGuiKey.F1,
        Key.F2 => ImGuiKey.F2,
        Key.F3 => ImGuiKey.F3,
        Key.F4 => ImGuiKey.F4,
        Key.F5 => ImGuiKey.F5,
        Key.F6 => ImGuiKey.F6,
        Key.F7 => ImGuiKey.F7,
        Key.F8 => ImGuiKey.F8,
        Key.F9 => ImGuiKey.F9,
        Key.F10 => ImGuiKey.F10,
        Key.F11 => ImGuiKey.F11,
        Key.F12 => ImGuiKey.F12,
        Key.KeypadEnter => ImGuiKey.KeypadEnter,
        _ => ImGuiKey.None
    };

    private void CreateDeviceObjects()
    {
        uint vs = _gl.CreateShader(ShaderType.VertexShader);
        _gl.ShaderSource(vs, VertexShader);
        _gl.CompileShader(vs);

        uint fs = _gl.CreateShader(ShaderType.FragmentShader);
        _gl.ShaderSource(fs, FragmentShader);
        _gl.CompileShader(fs);

        _shaderProgram = _gl.CreateProgram();
        _gl.AttachShader(_shaderProgram, vs);
        _gl.AttachShader(_shaderProgram, fs);
        _gl.LinkProgram(_shaderProgram);
        _gl.DeleteShader(vs);
        _gl.DeleteShader(fs);

        _attribTex = _gl.GetUniformLocation(_shaderProgram, "Texture");
        _attribProjMtx = _gl.GetUniformLocation(_shaderProgram, "ProjMtx");

        _vao = _gl.GenVertexArray();
        _vbo = _gl.GenBuffer();
        _ebo = _gl.GenBuffer();

        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)_vboSize, null, BufferUsageARB.StreamDraw);
        _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _ebo);
        _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)_eboSize, null, BufferUsageARB.StreamDraw);

        uint stride = (uint)Unsafe.SizeOf<ImDrawVert>();
        _gl.EnableVertexAttribArray(0);
        _gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, stride, (void*)0);
        _gl.EnableVertexAttribArray(1);
        _gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, stride, (void*)8);
        _gl.EnableVertexAttribArray(2);
        _gl.VertexAttribPointer(2, 4, VertexAttribPointerType.UnsignedByte, true, stride, (void*)16);
        _gl.BindVertexArray(0);
    }

    private void ProcessTextureUpdates(ImDrawDataPtr drawData)
    {
        var textures = drawData.Textures;
        if (textures.Data == null) return;

        for (int i = 0; i < textures.Size; i++)
        {
            ImTextureDataPtr tex = textures.Data[i];
            if (tex.Status == ImTextureStatus.Ok) continue;

            if (tex.Status == ImTextureStatus.WantCreate)
            {
                uint glTex = _gl.GenTexture();
                _gl.BindTexture(TextureTarget.Texture2D, glTex);
                _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
                _gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
                _gl.PixelStore(PixelStoreParameter.UnpackRowLength, 0);
                _gl.TexImage2D(
                    TextureTarget.Texture2D,
                    0,
                    InternalFormat.Rgba8,
                    (uint)tex.Width,
                    (uint)tex.Height,
                    0,
                    PixelFormat.Rgba,
                    PixelType.UnsignedByte,
                    tex.GetPixels());

                tex.SetTexID(new ImTextureID((nint)glTex));
                tex.SetStatus(ImTextureStatus.Ok);
                _fontTexture = glTex;
            }
            else if (tex.Status == ImTextureStatus.WantUpdates)
            {
                uint glTex = (uint)(nint)tex.GetTexID();
                _gl.BindTexture(TextureTarget.Texture2D, glTex);
                _gl.PixelStore(PixelStoreParameter.UnpackRowLength, 0);
                _gl.TexImage2D(
                    TextureTarget.Texture2D,
                    0,
                    InternalFormat.Rgba8,
                    (uint)tex.Width,
                    (uint)tex.Height,
                    0,
                    PixelFormat.Rgba,
                    PixelType.UnsignedByte,
                    tex.GetPixels());

                tex.SetStatus(ImTextureStatus.Ok);
            }
            else if (tex.Status == ImTextureStatus.WantDestroy)
            {
                uint glTex = (uint)(nint)tex.GetTexID();
                if (glTex != 0) _gl.DeleteTexture(glTex);
                if (glTex == _fontTexture) _fontTexture = 0;
                tex.SetTexID(ImTextureID.Null);
                tex.SetStatus(ImTextureStatus.Destroyed);
            }
        }
    }

    public void NewFrame(float deltaSeconds)
    {
        var io = ImGui.GetIO();
        var winSize = _window.Size;
        var fbSize = _window.FramebufferSize;

        io.DisplaySize = new Vector2(Math.Max(1, winSize.X), Math.Max(1, winSize.Y));
        io.DisplayFramebufferScale = new Vector2(
            winSize.X > 0 ? (float)fbSize.X / winSize.X : 1f,
            winSize.Y > 0 ? (float)fbSize.Y / winSize.Y : 1f);
        io.DeltaTime = deltaSeconds > 0f ? deltaSeconds : (1f / 60f);

        ImGui.NewFrame();
        ImGuizmo.BeginFrame();
    }

    public void Render()
    {
        ImGui.Render();
        var drawData = ImGui.GetDrawData();
        if (drawData.Handle == null || drawData.CmdListsCount == 0) return;

        ProcessTextureUpdates(drawData);

        int fbWidth = (int)(drawData.DisplaySize.X * drawData.FramebufferScale.X);
        int fbHeight = (int)(drawData.DisplaySize.Y * drawData.FramebufferScale.Y);
        if (fbWidth <= 0 || fbHeight <= 0) return;

        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _gl.Viewport(0, 0, (uint)fbWidth, (uint)fbHeight);

        _gl.Enable(EnableCap.Blend);
        _gl.BlendEquation(BlendEquationModeEXT.FuncAdd);
        _gl.BlendFuncSeparate(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha, BlendingFactor.One, BlendingFactor.OneMinusSrcAlpha);
        _gl.Disable(EnableCap.CullFace);
        _gl.Disable(EnableCap.DepthTest);
        _gl.Enable(EnableCap.ScissorTest);

        float L = drawData.DisplayPos.X;
        float R = drawData.DisplayPos.X + drawData.DisplaySize.X;
        float T = drawData.DisplayPos.Y;
        float B = drawData.DisplayPos.Y + drawData.DisplaySize.Y;

        Span<float> ortho =
        [
            2f / (R - L), 0f, 0f, 0f,
            0f, 2f / (T - B), 0f, 0f,
            0f, 0f, -1f, 0f,
            (R + L) / (L - R), (T + B) / (B - T), 0f, 1f
        ];

        _gl.UseProgram(_shaderProgram);
        _gl.Uniform1(_attribTex, 0);
        fixed (float* ptr = ortho)
            _gl.UniformMatrix4(_attribProjMtx, 1, false, ptr);

        _gl.BindVertexArray(_vao);

        var clipOff = drawData.DisplayPos;
        var clipScale = drawData.FramebufferScale;

        for (int n = 0; n < drawData.CmdListsCount; n++)
        {
            var cmdList = drawData.CmdLists[n];

            int vtxBytes = cmdList.VtxBuffer.Size * Unsafe.SizeOf<ImDrawVert>();
            int idxBytes = cmdList.IdxBuffer.Size * sizeof(ushort);

            _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
            if (vtxBytes > _vboSize)
            {
                _vboSize = vtxBytes + 16384;
                _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)_vboSize, null, BufferUsageARB.StreamDraw);
            }
            _gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, (nuint)vtxBytes, cmdList.VtxBuffer.Data);

            _gl.BindBuffer(BufferTargetARB.ElementArrayBuffer, _ebo);
            if (idxBytes > _eboSize)
            {
                _eboSize = idxBytes + 8192;
                _gl.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)_eboSize, null, BufferUsageARB.StreamDraw);
            }
            _gl.BufferSubData(BufferTargetARB.ElementArrayBuffer, 0, (nuint)idxBytes, cmdList.IdxBuffer.Data);

            for (int cmdIdx = 0; cmdIdx < cmdList.CmdBuffer.Size; cmdIdx++)
            {
                var pcmd = cmdList.CmdBuffer.Data[cmdIdx];
                if (pcmd.UserCallback != null) continue;

                float clipMinX = (pcmd.ClipRect.X - clipOff.X) * clipScale.X;
                float clipMinY = (pcmd.ClipRect.Y - clipOff.Y) * clipScale.Y;
                float clipMaxX = (pcmd.ClipRect.Z - clipOff.X) * clipScale.X;
                float clipMaxY = (pcmd.ClipRect.W - clipOff.Y) * clipScale.Y;
                if (clipMaxX <= clipMinX || clipMaxY <= clipMinY) continue;

                _gl.Scissor((int)clipMinX, (int)(fbHeight - clipMaxY), (uint)(clipMaxX - clipMinX), (uint)(clipMaxY - clipMinY));

                _gl.ActiveTexture(TextureUnit.Texture0);
                _gl.BindTexture(TextureTarget.Texture2D, (uint)(nint)pcmd.GetTexID());

                _gl.DrawElementsBaseVertex(
                    PrimitiveType.Triangles,
                    pcmd.ElemCount,
                    DrawElementsType.UnsignedShort,
                    (void*)(pcmd.IdxOffset * sizeof(ushort)),
                    (int)pcmd.VtxOffset);
            }
        }

        _gl.BindVertexArray(0);
        _gl.Disable(EnableCap.ScissorTest);
        _gl.Enable(EnableCap.DepthTest);
    }

    public void Dispose()
    {
        _gl.DeleteTexture(_fontTexture);
        _gl.DeleteBuffer(_vbo);
        _gl.DeleteBuffer(_ebo);
        _gl.DeleteVertexArray(_vao);
        _gl.DeleteProgram(_shaderProgram);
        ImGui.DestroyContext(_context);
    }
}
