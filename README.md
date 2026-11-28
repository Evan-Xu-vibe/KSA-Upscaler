# KSA-Upscaler

**English** | [简体中文](./README.zh-CN.md)

A Windows x64 upscaling and frame generation mod for *Kitten Space Agency* (KSA), loaded via [StarMap](https://github.com/StarMapLoader/StarMap). It currently integrates **NVIDIA DLSS 4.5 Super Resolution** and **DLSS 2× Frame Generation**.

## Key Features

- **DLSS Super Resolution (NGX / Vulkan)**: Uses `Quality` mode and model preset `M` by default (~2/3 internal render resolution, e.g. 1707×960 scene rendering for 2560×1440 output). Feeds HDR scene color, reverse-Z depth, low-resolution motion vectors, and 32-phase projection jitter into NGX, then returns the full-resolution output to the game's tonemapping and HUD compositing pass.
- **DLSS 2× Frame Generation (Streamline)**: Uses NVIDIA Streamline to extract depth, motion vectors, camera parameters, and full-resolution HUD-less scene color from the main viewport, enabling 2× frame interpolation in SDR perspective views. HDR, orthographic views, and native game scaling automatically fall back to original frame presentation.
- **Custom Camera & Vessel Motion Vector Pipeline**: Reads scene depth before main-viewport anti-aliasing to generate `RG16F` camera motion vectors (sky uses camera rotation only) and automatically corrects rigid-body motion for opaque vessels in the main flight viewport. When multiple vessels are on screen, depth is redrawn per part instance range to match and write per-vessel motion vectors (editor views, vessels without continuous history, and uncovered transparent materials fall back to camera motion vectors).
- **Live Hotkey Toggling & A/B Comparison**: Switch DLSS presets, compare DLSS against native game scaling at the same internal render resolution, and toggle Frame Generation independently in-game.

## In-Game Hotkeys

The following hotkeys are active while the game window is focused:

| Key | Action |
| --- | --- |
| `F8` | Toggle between DLSS (at the current preset) and native game scaling at the same internal render size |
| `F9` | Cycle DLSS presets: `Quality` → `Balanced` → `Performance` → `Quality` (rebuilds scene targets to NGX-recommended dimensions and resets history) |
| `F10` | Independently toggle DLSS 2× Frame Generation while Frame Generation mode is enabled (active in SDR perspective views only) |

## Requirements

- **OS**: Windows x64
- **Build Tools**: PowerShell 7.4+, .NET 10 SDK, Visual Studio C++ x64 toolchain, CMake 3.23+, Git
- **Development Baseline**: KSA `2026.11.25.5949`, StarMap `0.5.4`
- **GPU & Driver**: NVIDIA RTX GPU and driver with DLSS / DLSS Frame Generation support

## Build & Package

### 1. Fetch Dependencies

For the first build, run `setup.ps1` with internet access to download dependencies from official sources and verify SHA-256 checksums and Git commit hashes:

```powershell
.\setup.ps1
```

| Dependency | Local Path | Purpose |
| --- | --- | --- |
| StarMap 0.5.4 | `.deps/StarMap-0.5.4` | C# compile references (`StarMap.API.dll`, `0Harmony.dll`) |
| Vulkan SDK 1.4.363.1 | `.deps/VulkanSDK-1.4.363.1` | Vulkan headers, import libraries, and dev tools (LunarG copy-only mode) |
| NVIDIA DLSS SDK 310.9.16 | `.deps/DLSS-310.9.16` | Windows x64 Super Resolution headers, NGX static lib, and dev/release runtimes |
| NVIDIA Streamline SDK 2.14.16 | `.deps/Streamline-2.14.16` | Frame Generation headers, import libraries, and runtimes |

### 2. Compile & Package

```powershell
.\build.ps1
```

By default, `build.ps1` reads game assemblies from `E:\Software\Kitten Space Agency`. If the game is installed elsewhere, pass `-KsaDirectory`:

```powershell
.\build.ps1 -KsaDirectory 'D:\Games\Kitten Space Agency'
```

The build output is written to `artifacts\KsaDlss.zip`. Its top-level `KsaDlss` folder contains the mod manifest, managed and native DLLs, motion-vector compute shaders, and NVIDIA runtime libraries and license files.

## Installation & Usage

1. Extract `artifacts\KsaDlss.zip` and copy the `KsaDlss` folder into the `mods` directory of your StarMap test profile.
2. Enable the mod in that profile's `manifest.toml`:

```toml
[[mods]]
id = "KsaDlss"
enabled = true
```

3. Set environment variables in PowerShell as needed before launching KSA via StarMap:
   - **Default mode** (no flags set): Loads the mod entry point and prints diagnostic logs; `[KsaDlss] Scaffold loaded. Native bridge ABI 3.` appears in the startup console.
   - **Enable DLSS Super Resolution**: `$env:KSA_DLSS_NGX = '1'` (defaults to `Quality` mode on restart).
   - **Enable DLSS Super Resolution + 2× Frame Generation**: Set both `$env:KSA_DLSS_NGX = '1'` and `$env:KSA_DLSS_FG_2X = '1'` (the driver may pause frame interpolation when the game loses focus; the `FG window` log reports the Streamline frame count every 120 successful presents).

> `Play-DLSS.cmd`, `Play-DLSS-FG.cmd`, and `Play-DLSS-Pair.cmd` in the repository root are local test launch scripts. Adjust `STARMAP_INSTANCE_PATH` and the StarMap runtime path inside them if running on another machine.

## Development & Diagnostic Flags

The following environment variables are used for visual comparison, render-size probing, and motion-vector numerical regression:

| Environment Variable | Description |
| --- | --- |
| `KSA_DLSS_NGX=1` | Enables the DLSS Super Resolution pipeline |
| `KSA_DLSS_FG_2X=1` | Enables DLSS 2× Frame Generation (requires `KSA_DLSS_NGX=1`) |
| `KSA_DLSS_SCALE_PROBE=1` | Renders the scene at half width and height while keeping HUD compositing at swapchain size (temporarily skips UI pixel culling to prevent misaligned occlusion); uses the game's native compositing path when enabled alone |
| `KSA_DLSS_COMPARE=1` | Automated A/B comparison: compares static camera and horizontal pan in flight view, records GPU frame times, and saves 4 HUD-included screenshots to `exports/screenshots` under the test instance (keep motion diagnostic flags off during comparison) |
| `KSA_DLSS_SEQUENCE_DIR=<dir>` | Captures frame-by-frame motion quality sequences when NGX is enabled: saves three raw frame sets (game scaling, DLSS, and DLSS with camera-cut history reset) in a timestamped subdirectory (32 warmup frames + 112 captured frames, camera jump at frame 64, 1/4 swapchain crop, synchronous GPU readback) |
| `KSA_DLSS_MOTION_CHECK=1` | Runs camera motion-vector GPU regression tests with the scale probe (static, 1° horizontal rotation, 0.1 scene-unit horizontal translation; compares against CPU reference values and logs `GPU motion check` with a tolerance of 0.03 render pixels per axis) |
| `KSA_DLSS_PAIR_CHECK=1` | Runs dual-vessel motion-vector numerical regression alongside NGX and `KSA_DLSS_MOTION_CHECK=1` (`Pair GPU` logs visible samples, overlap samples, background, and errors); `Play-DLSS-Pair.cmd` previews Gemini7 passing laterally across the default Rocket scene |

## Project Structure

| Path | Description |
| --- | --- |
| `src/KsaDlss/` | StarMap entry point, render pipeline hooks, camera/vessel motion-vector compute shaders (`.comp`), and C#-to-native DLL interop |
| `native/` | C++ / CMake native bridge libraries (`KsaDlssNative` and `KsaFrameGen`) handling NGX Vulkan extension discovery, capability queries, Super Resolution evaluation, and Streamline Frame Generation |
| `mod.toml` | StarMap mod manifest |
| `setup.ps1` | External SDK download and integrity verification script |
| `build.ps1` | Managed/native build and `KsaDlss.zip` packaging script |

## Resources

- [StarMap 0.5.4](https://github.com/StarMapLoader/StarMap/releases/tag/0.5.4)
- [LunarG Vulkan SDK](https://vulkan.lunarg.com/sdk/home)
- [NVIDIA DLSS SDK 310.9.16](https://github.com/NVIDIA/DLSS/releases/tag/v310.9.16)
- [NVIDIA Streamline SDK 2.14.16](https://github.com/NVIDIA-RTX/Streamline/releases/tag/v2.14.16)
- [NVIDIA Streamline Vulkan Sample](https://github.com/nvpro-samples/vk_streamline)
