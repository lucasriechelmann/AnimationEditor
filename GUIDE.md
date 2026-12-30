# Beginner's Complete Guide to 3D Game Animation (with Animation Editor + Unity)

Welcome! If you are new to 3D animation, this guide teaches you both **how 3D animation works** and **how to create, polish, and export game-ready animations for Unity** using this editor.

---

## Table of Contents

1. [Core 3D Animation Concepts (Plain English)](#1-core-3d-animation-concepts-plain-english)
2. [How Game Animations Feel Good (5 Golden Rules)](#2-how-game-animations-feel-good-5-golden-rules)
3. [Tour of Your Animation Editor](#3-tour-of-your-animation-editor)
4. [Walkthrough 1: Inspecting & Previewing Animations](#4-walkthrough-1-inspecting--previewing-animations)
5. [Walkthrough 2: Polishing an Existing FBX Animation](#5-walkthrough-2-polishing-an-existing-fbx-animation)
6. [Walkthrough 3: Creating Your First Animations from Scratch](#6-walkthrough-3-creating-your-first-animations-from-scratch)
7. [Walkthrough 4: Exporting & Using Animations in Unity](#7-walkthrough-4-exporting--using-animations-in-unity)
8. [Common Beginner Mistakes & Instant Fixes](#8-common-beginner-mistakes--instant-fixes)
9. [Quick Reference: Controls & Shortcuts](#9-quick-reference-controls--shortcuts)

---

## 1. Core 3D Animation Concepts (Plain English)

Before touching a single slider, here are the 8 words every 3D animator uses:

| Term | What It Means |
| :--- | :--- |
| **Rig / Skeleton** | A tree of connected **Bones** (Hips → Spine → Chest → Arm → Hand). Moving a parent bone (like Hips) automatically moves all its children. |
| **Bind Pose (T-Pose / A-Pose)** | The neutral resting pose the character was modeled in. Every animation is measured as movement away from this pose. |
| **Keyframe** | A saved pose at a specific time (e.g., Frame 0: arm down, Frame 15: arm raised). The computer automatically calculates all the frames in between (**interpolation**). |
| **FPS (Sample Rate)** | Frames per second. Most game animations are authored at **30 FPS** (smooth, lightweight) or **60 FPS** (fast combat/action). At 30 FPS, 15 frames = `0.5` seconds. |
| **Curves & Easing (Tangents)** | Controls *how fast* a bone moves between two keyframes. **Linear** moves at constant robotic speed; **Auto / Flat (Ease-In / Ease-Out)** starts slow, accelerates, and slows down naturally. |
| **FK (Forward Kinematics)** | Rotating bones down the chain yourself: rotate UpperArm → rotate Forearm → rotate Hand. Best for swinging arms, spines, heads, and arcs. |
| **IK (Inverse Kinematics)** | Placing the **Hand or Foot** where you want it in 3D space, and letting the solver bend the Elbow/Knee automatically. Essential for keeping feet planted on the floor! |
| **Root Motion vs. In-Place** | **Root Motion:** The animation itself physically moves the character forward across the grid. **In-Place:** The character walks on a treadmill while Unity's movement script (`CharacterController` / `Rigidbody`) moves them forward. |

---

## 2. How Game Animations Feel Good (5 Golden Rules)

You do **not** need to be a Disney artist to make animations look great in a game. Follow these 5 rules and your clips will immediately look 10x better than typical programmer art:

1. **Always Work "Pose-to-Pose" (Never Frame-by-Frame):**
   - Never animate Frame 1, then Frame 2, then Frame 3.
   - Instead, create the **3–5 big story poses** first (Start, Anticipation, Impact/Peak, Follow-Through, Recovery), get the timing right on the **Dope Sheet**, and *only then* smooth curves or add small in-between details.
2. **The 3-Beat Combat Formula (Anticipation → Snap → Follow-Through):**
   - **Anticipation (Slow wind-up):** Pull the sword *back* before swinging forward (6–10 frames). This tells the player an attack is coming.
   - **Action / Strike (Super fast!):** Swing through in only **2–4 frames**. Fast strikes feel powerful!
   - **Follow-Through & Recovery (Slow settle):** Let the body carry past the target, pause briefly, then settle smoothly back to idle (8–14 frames).
3. **Never Leave Anything Completely Still ("Moving Holds"):**
   - Even in an Idle pose, the chest rises slightly when breathing, hips shift a couple centimeters, and arms sway subtly. Still bones look like a frozen statue.
4. **Check Your Silhouette & Arcs:**
   - Orbit the camera around your character (`Alt + Left-Drag`). Can you immediately tell what the character is doing from the outline alone?
   - Turn on **3D Motion Trails (`Trail`)** on the hand or sword—real human limbs travel in smooth **curves (arcs)**, never rigid straight lines.
5. **Feet Stay Glued to the Floor:**
   - The #1 giveaway of amateur animation is feet floating or sliding on ice while standing. Use **2-Bone IK Pins** or the **Foot-Slide Detector** to keep planted feet locked solidly at `Y = 0`.

---

## 3. Tour of Your Animation Editor

```mermaid
flowchart TB
    MENU["Top Menu: File (Open/Export/Recent) · Edit (Undo/New Clip) · Camera · Playback · Help (F1)"]
    subgraph MAIN["Workspace (All Panels Are Dockable)"]
        LEFT["Left: Clips & Hierarchy\n• Switch/Create/Append clips\n• Searchable bone tree"]
        CENTER["Center: 3D Viewport\n• Unity camera controls\n• Q/W/E/R 3D Gizmos\n• Body / Bones / Trail / Ghost HUD"]
        RIGHT["Right Tabs:\n• Inspector (Numbers & Bind Reset)\n• Pose & IK (2-Bone/FABRIK/Mirror/Library)\n• Tools & FX (Simplify/Loop/Props/Hitboxes)\n• Transitions & Retarget"]
    end
    BOTTOM["Bottom Tabs:\n• Dope Sheet (Timing, Marquee, Copy/Paste, Scale)\n• Curve Editor (Euler deg / Bezier handles)\n• Events (Unity m_Events)"]
    MENU --> MAIN --> BOTTOM
```

### Launching the App
- **Windows:**
  ```powershell
  dotnet run --project src/AnimationEditor.App/AnimationEditor.App.csproj
  ```
- **Ubuntu Linux:**
  ```bash
  sudo apt update && sudo apt install -y libglfw3 libgl1 zenity
  dotnet run --project src/AnimationEditor.App/AnimationEditor.App.csproj
  ```
- Press **`F1`** anytime inside the app to pop up the full Keyboard Shortcuts cheat sheet.

---

## 4. Walkthrough 1: Inspecting & Previewing Animations

This is the fastest way to get comfortable with the camera and tools using existing `.fbx` or `.glb` clips.

1. **Load a Rig & Clips:**
   - Drag and drop an `.fbx` or `.glb` file directly onto the window (or use `File → Open Rig / Project...`).
   - To compare multiple animations on the same character, drag-and-drop extra `.fbx`, `.glb`, or Unity `.anim` files onto the window—they automatically appear in **Clips & Hierarchy** so you can switch clips in one click!
2. **Navigate Like Unity Scene View:**
   - `Alt + Left-Drag` → Orbit around the character.
   - `Right-Drag` (+ `W/A/S/D` & `Q/E`, hold `Shift` for boost) → Free-look & fly.
   - `Middle-Drag` → Pan · `Scroll Wheel` → Zoom · `F` → Frame selected bone or full character.
3. **Turn On Visual Helpers (Top-Left Viewport HUD):**
   - **`Body`:** Shows a shaded articulated mannequin over skeleton-only FBXs so silhouettes are easy to read.
   - **`Bones`:** Color-coded 3D skeleton (**Blue** = Left, **Coral** = Right, **Silver** = Center, **Gold** = Selected).
   - **`Trail`:** Click a hand or foot bone and turn on `Trail` to inspect its 3D motion arc (cyan = early frames, amber = late frames).
   - **`Ghost`:** Turns on Onion Skinning (cyan = previous frames, amber = next frames) to check spacing and speed.
   - **`Root XZ`:** Locks horizontal root movement so walking/attacking clips stay centered on the grid.
4. **Test Transitions (No Unity Play Mode Needed!):**
   - Open the **`Transitions & Retarget`** tab on the right.
   - Click **`Auto-Queue All Loaded Clips`** → **`Play Crossfade Sequence`** to see how your Idle, Walk, and Attack clips blend smoothly into one another.

---

## 5. Walkthrough 2: Polishing an Existing FBX Animation

Often you buy or download an animation (from Mixamo, Unity Asset Store, etc.) that is *almost* right, but needs cleanup before going into your game. Here is the exact pro workflow:

### A. Make Baked FBX Curves Editable
Downloaded FBXs usually have a keyframe on *every single frame*, making them hard to tweak.
1. Open **`Tools & FX → Motion Polish & Retiming`**.
2. Click **`Simplify Keys`** (start with tolerance `0.006`). Watch hundreds of noisy baked keys compress into clean, sparse Bezier keys—hit `Ctrl+Z` if you want a tighter tolerance.

### B. Fix a Hitchy Loop
If an Idle or Walk clip snaps awkwardly when repeating:
1. In **`Tools & FX → Motion Polish & Retiming`**, set **Loop Blend** to `6–10` frames.
2. Check **Preserve Root Forward XZ** if it's a Root-Motion walk; uncheck if it's In-Place.
3. Click **`Make Clip Seamlessly Loopable`**.

### C. Fix Sliding Feet
1. Click a foot bone in the 3D viewport (or select `L Foot` / `LeftFoot` in Hierarchy).
2. In **`Tools & FX → Root Motion & Foot Sliding`**, click **`Analyze Selected Foot`**.
3. Red rings appear on the floor wherever the foot slides while planted. Click **`Lock Sliding via IK`** to pin those frames cleanly via 2-Bone IK!

### D. Preview with a Weapon & Author Gameplay Data
1. Select the character's right hand bone (`RightHand` / `humanoid_ R Hand`).
2. In **`Tools & FX → Mannequin Proxy & Weapon Props`**, pick **`Two-Hand Sword`** (or `Sword` / `Shield` / `Staff`) and click **`+ Attach to Bone`**. Adjust `Offset` / `Rot (deg)` so the hilt sits naturally in the palm.
3. Under **`3D Hitboxes & Active Windows`**, click **`+ Add Hitbox on Selected Bone`** and scrub to set `Start` and `End` times to match the exact frames where the blade swings through the strike zone.
4. Under **`Unity Gameplay Float Curves`**, add a curve like `AttackWindow` (key `0` at start, `1` during hit frames, `0` after) — this exports straight to Unity `m_FloatCurves`!
5. Switch to the bottom **`Events`** tab to drop Unity `AnimationEvents` (e.g., `OnFootstep`, `PlaySwingSFX`, `EnableHitbox`) at exact timestamps.

---

## 6. Walkthrough 3: Creating Your First Animations from Scratch

The best way to learn animation is to build two real game clips in order: first a simple **Idle Loop**, then a **Melee Attack**.

### Project A: Your First Idle Breathing Loop (5 Minutes)

1. **Create an Empty Clip:**
   - In **Clips & Hierarchy**, click **`+ New`** (creates a clean 2.0s @ 30 FPS clip).
   - In **Inspector → Active Clip**, rename it to `My_Idle`.
   - Turn **`Auto-Key ON`** in the bottom **Dope Sheet** toolbar (button turns red so every bone move saves a keyframe automatically!).
   - Press **`Space`** to make sure playback is **Paused** at **Frame 0 (`0.00s`)**.

2. **Block Frame 0 (Relaxed Stance):**
   - Click `Hips` / `Pelvis`, press **`W`** (Move), and lower it slightly (`~2–3 cm`) so knees have a natural slight bend.
   - Select `LeftFoot` and `RightFoot` one at a time, go to **`Pose & IK`**, and click **`+ 2-Bone IK Pin`** on each foot! Now both feet stay glued to the floor even when you move the Hips!
   - Select `LeftUpperArm`, press **`E`** (Rotate), and rotate it down toward the character's side.
   - In **`Pose & IK`**, click **`Mirror L → R`** to mirror your left arm onto the right arm instantly!
   - Click **`Key All Bones`** in **`Pose & IK`** to lock in Frame 0.

3. **Copy Frame 0 to the End (`2.00s`) for a Perfect Loop:**
   - Click **`Copy Pose`** in **`Pose & IK`**.
   - Drag the red playhead in the **Dope Sheet** to `2.00s` (Frame 60).
   - Click **`Paste Pose`** (and **`Key All Bones`** if Auto-Key isn't on). Now Start == End!

4. **Create the Midpoint Breath (`1.00s` / Frame 30):**
   - Scrub the playhead to `1.00s`.
   - Select `Spine` / `Chest`, press **`E`** (Rotate), and tilt slightly back/up (`~3–5°`) like taking a breath in.
   - Select `Hips`, press **`W`**, and shift slightly right (`~2 cm`) and up (`~1.5 cm`)—watch the IK-pinned feet stay planted!
   - Open **`Pose & IK`** and click **`Bake Active IK → FK Keys`** so the knee/leg bends are saved cleanly as FK keyframes.

5. **Preview & Polish:**
   - Press **`Space`** to play your loop!
   - Open the **`Curve Editor`** tab (set to `Rotation → Euler (deg)` or `Position`) to soften any sharp peaks by clicking keys and choosing **`Flat`** or **`Auto`** tangents.
   - Save your work anytime with **`Ctrl+S`** (`.animproj`).

---

### Project B: Your First 1-Second Melee Slash (10 Minutes)

Follow the **3-Beat Formula** on a new `1.0s` (30 FPS) clip:

| Time / Frame | Beat | Pose Goal |
| :--- | :--- | :--- |
| **`0.00s` (F0)** | Ready Stance | Feet planted (pin with 2-Bone IK), sword held ready in front. `Key All Bones`. |
| **`0.27s` (F8)** | **Anticipation** | Twist `Spine` & `Chest` back to the right, raise `RightUpperArm` up & back behind shoulder, lean `Hips` slightly back. |
| **`0.37s` (F11)** | **Impact / Strike** *(only 3 frames!)* | Whip `Chest` & `RightUpperArm` forward across the body! Turn on **`Trail`** on `RightHand` to confirm a clean wide curved arc. |
| **`0.53s` (F16)** | **Follow-Through** | Carry arm slightly further down-left past the target; let `Head` stay focused forward. |
| **`1.00s` (F30)** | **Recovery** | Paste your Frame 0 Ready Stance pose so it returns cleanly to idle. |

**Pro Finishing Touches:**
- Drag the **Strike** key (`F11`) slightly earlier or later in the **Dope Sheet** (or use **Scale...**) until the timing feels *snappy*.
- Add a **`Hitbox`** active from `0.27s` to `0.43s` and an **`Event`** named `PlaySlashSFX` at `0.27s`.
- Open **`Curve Editor`** and pull the Bezier handles on the swing to make Anticipation slow and Impact explosive!

---

## 7. Walkthrough 4: Exporting & Using Animations in Unity

### Which Export Format Should You Pick?

| Your Unity Setup | Best Format | Why |
| :--- | :--- | :--- |
| **Unity Humanoid Rig** *(most character packs, Mixamo, Synty, etc.)* | **`.fbx`** (`File → Export → FBX Animation`) or **`.glb`** (with Unity's `glTFast` package) | Unity's Humanoid Avatar importer automatically retargets `.fbx`/`.glb` skeletal animations onto *any* Humanoid character prefab! |
| **Unity Generic Rig** *(exact same bone hierarchy, props, monsters, quadrupeds)* | **`.anim`** (`File → Export → Unity AnimationClip`) | Zero re-import step—drops straight into `Assets/` with exact weighted Hermite curves, `m_LoopTime`, `m_Events`, and `m_FloatCurves`! |
| **Godot / Unreal / Blender** | **`.glb`** or **`.fbx`** | Open universal standards supported natively out of the box. |
| **Work-in-Progress Backup** | **`.animproj`** (`Ctrl+S`) | Lossless project save keeping all clips, events, hitboxes, float curves, and tangents. |

### Fast Unity Iteration Loop (`Ctrl+E`)
1. The first time you export, use `File → Export Active Clip → ...` and save directly inside your Unity project's `Assets/Animations/` folder.
2. Make tweaks in Animation Editor (adjust timing, fix a curve, tweak a pose).
3. Press **`Ctrl+E` (Quick Re-Export)**—it overwrites that exact file in one keystroke, and Unity auto-reimports it immediately!

### Quick Unity Inspector Checklist After Importing `.fbx`
1. Click the imported `.fbx` in Unity's Project window → **Rig** tab:
   - Set **Animation Type** to `Humanoid` (or `Generic` to match your character) and set **Avatar Definition** to `Copy From Other Avatar` pointing to your character's Avatar. Click **Apply**.
2. Switch to the **Animation** tab:
   - Check **Loop Time** for Idle/Walk/Run clips.
   - If you baked the clip **In-Place**, check **Bake Into Pose** on Root Transform Position (XZ). If using **Root Motion**, leave it unchecked.
   - Drag the clip straight into your **Animator Controller** state machine!

---

## 8. Common Beginner Mistakes & Instant Fixes

| Problem | Cause | Fix in Animation Editor |
| :--- | :--- | :--- |
| **"My animation looks robotic."** | All keyframes are Linear or evenly spaced in time. | Switch keys to **Auto** or **Flat** tangents in **Curve Editor**, and vary timing (slow wind-up, fast strike, slow settle). |
| **"Feet slide around on the floor."** | Moving `Hips`/`Pelvis` moves child legs along with it. | Add **2-Bone IK Pins** to both feet before moving Hips, then **Bake Active IK → FK Keys**—or use **Foot-Slide Detector → Lock Sliding via IK**. |
| **"My walk/idle jerks when it loops."** | Last frame pose doesn't match Frame 0. | Use **`Tools & FX → Make Clip Seamlessly Loopable`**, or Copy Pose at Frame 0 and Paste at the final frame. |
| **"I edited a pose while paused, hit Play, and lost it!"** | `Auto-Key` was OFF and you didn't press `K` to save a keyframe. | Turn **`Auto-Key ON`** while posing, or press **`K`** (`Key Bone`) / **`Key All Bones`** after posing each frame. |
| **"The attack feels weak/floaty."** | Too many frames during the strike (e.g., 12 frames instead of 3). | Box-select the impact/follow-through keys in the **Dope Sheet** and drag them closer to anticipation, or use **Scale... → 0.5x**. |
| **"I ruined a track and want to go back."** | Experimented too far. | Press **`Ctrl+Z`** (up to 100 steps of batched Undo) or duplicate the clip first (**`Dup`** in Clips list) to keep a safe backup! |

---

## 9. Quick Reference: Controls & Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Alt + Left-Drag` | Orbit camera (Unity style) |
| `Right-Drag` (+ `WASD / QE`, `Shift` fast) | Free-look & fly camera |
| `Middle-Drag` / `Scroll` | Pan / Zoom camera |
| `F` | Frame selected bone, character, or curves |
| `Q` / `W` / `E` / `R` | Select / Move / Rotate / Scale 3D Gizmo |
| `X` | Toggle `Local` / `World` gizmo space |
| `Space` | Play / Pause |
| `,` / `.` | Step backward / forward 1 frame |
| `K` | Insert keyframe for selected bone |
| `Ctrl+Z` / `Ctrl+Y` | Undo / Redo |
| `Ctrl+C` / `Ctrl+V` / `Ctrl+D` | Copy / Paste / Duplicate Dope Sheet keys |
| `Delete` | Delete selected Dope Sheet keys |
| `Ctrl+Scroll` (Timeline) | Zoom timeline horizontally |
| `Ctrl+O` / `Ctrl+S` | Open Asset / Save `.animproj` |
| `Ctrl+E` | Quick Re-Export to last Unity/engine target |
| `F1` | Open in-app Shortcuts Cheat Sheet |

---

Happy animating! Start small with a 2-second **Idle** and a 1-second **Slash**, drop them into Unity with `Ctrl+E`, and iterate—animation clicks surprisingly fast once you see your own character moving in-game.
