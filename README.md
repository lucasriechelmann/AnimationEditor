# Animation Editor

A native **C# (.NET 11)** desktop 3D skeletal animation studio built on an **engine-agnostic core** with first-class **Unity**, **glTF/GLB**, and **FBX** workflows.

> **New to 3D animation?** Read the complete step-by-step **[Beginner's Animation & Unity Workflow Guide (GUIDE.md)](GUIDE.md)**.

## Features

- **Fast 3D Previewer (OpenGL 3.3 / Silk.NET):**
  - Unity-style camera navigation (`Alt + LMB` orbit, `RMB` look + `WASD/QE` fly, `MMB` pan, `Scroll` zoom, `F` frame selection).
  - GPU linear-blend skinning for character meshes plus lit 3D octahedral skeleton rendering (color-coded Left/Right/Center) for skeleton-only rigs.
  - **Root Motion XZ Lock**, **Onion Skinning / Ghosting** (cyan previous / amber next frames), playback speed (`0.1x–2.0x`), and loop/ping-pong modes.
- **Timeline, Dope Sheet & Bezier Curve Editor:**
  - GPU-drawn **Dope Sheet** with zoom/pan, marquee selection, drag-to-retime, frame snapping, Auto-Key, and batched Undo/Redo (`Ctrl+Z` / `Ctrl+Y`).
  - GPU-drawn **Bezier Curve / Graph Editor** with draggable In/Out tangent handles and tangent presets (`Auto`, `Linear`, `Flat`, `Free`, `Broken`, `Stepped`).
  - **Animation Events** editor exporting natively to Unity `.anim` `m_Events`.
- **3D Posing, Inverse Kinematics & Pose Tools:**
  - Interactive **ImGuizmo** 3D bone manipulators (`Q` Select, `W` Move, `E` Rotate, `R` Scale, `X` Local/World).
  - **2-Bone Analytical IK** (with Knee/Elbow pole vectors), multi-bone **FABRIK** chain solver, and **Bake IK → FK** keyframes.
  - Bind-pose-relative **Pose Mirroring & Flipping** (`L → R`, `R → L`, `L ↔ R`), Copy/Paste Pose, and **Pose Library** with blend slider.
- **Multi-Format Import & Export:**
  - **Import:** FBX (Binary v7500 & ASCII via Assimp), glTF/GLB (`SharpGLTF`), Unity `.anim` YAML, and `.animproj`.
  - **Export:** Native Unity `.anim` YAML (Left-Handed coordinate & weighted Hermite conversion), universal `.glb`/`.gltf`, `.fbx` (7400 ASCII), `.animproj`, plus one-keystroke **Quick Re-Export (`Ctrl+E`)**.

## Requirements & Running

- [.NET 11 SDK](https://dotnet.microsoft.com/)
- OpenGL 3.3+ compatible GPU

### Windows
```bash
dotnet build AnimationEditor.sln
dotnet test AnimationEditor.sln
dotnet run --project src/AnimationEditor.App/AnimationEditor.App.csproj
```

### Ubuntu / Linux
Install the OpenGL, GLFW, and GTK file dialog (`zenity`) runtime libraries if not already present:
```bash
sudo apt update
sudo apt install -y libglfw3 libgl1 zenity
```
Then build and run:
```bash
dotnet build AnimationEditor.sln
dotnet test AnimationEditor.sln
dotnet run --project src/AnimationEditor.App/AnimationEditor.App.csproj
```

> **Tip (Wayland):** If you run Ubuntu on Wayland and want XWayland fallback for GLFW windowing, launch with `SDL_VIDEODRIVER=x11` or standard X11 session if needed. Open/Save dialogs use `zenity` (GNOME default) with automatic `kdialog` fallback on KDE, and preferences save to `~/.local/share/AnimationEditor/settings.json`.

## License

Licensed under the [MIT License](LICENSE).
