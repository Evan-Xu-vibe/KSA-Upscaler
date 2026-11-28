# KSA-Upscaler

**English** | [简体中文](./README.zh-CN.md)

A Windows x64 upscaling and frame generation mod for *Kitten Space Agency* (KSA), loaded via [StarMap](https://github.com/StarMapLoader/StarMap). It integrates **NVIDIA DLSS 4.5 Super Resolution** and **DLSS 2× Frame Generation**.

## Key Features

- **DLSS Super Resolution (NGX / Vulkan)**: Uses `Quality` mode and model preset `M` by default (~2/3 internal render resolution, e.g. 1707×960 scene rendering for 2560×1440 output). Feeds HDR scene color, reverse-Z depth, low-resolution motion vectors, and 32-phase projection jitter into NGX, then returns the full-resolution output to the game's tonemapping and HUD compositing pass.
- **DLSS 2× Frame Generation (Streamline)**: Uses NVIDIA Streamline to extract depth, motion vectors, camera parameters, and full-resolution HUD-less scene color from the main viewport, enabling 2× frame interpolation in SDR perspective views. HDR, orthographic views, and native game scaling automatically fall back to original frame presentation.
- **Custom Camera & Vessel Motion Vector Pipeline**: Reads scene depth before main-viewport anti-aliasing to generate `RG16F` camera motion vectors (sky uses camera rotation only) and automatically corrects rigid-body motion for opaque vessels in the main flight viewport. When multiple vessels are on screen, depth is redrawn per part instance range to match and write per-vessel motion vectors (editor views, vessels without continuous history, and uncovered transparent materials fall back to camera motion vectors).
- **In-Game Settings Window (English / 简体中文)**: Open `Mods -> KSA DLSS` from the top menu bar to toggle DLSS Super Resolution, switch quality presets (`Quality` / `Balanced` / `Performance`), toggle 2× Frame Generation, inspect live resolution and status, switch UI language, and persist startup options.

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

1. Extract `artifacts\KsaDlss.zip` and copy the `KsaDlss` folder into the `mods` directory of your StarMap instance.
2. Enable the mod in that instance's `manifest.toml`:

```toml
[[mods]]
id = "KsaDlss"
enabled = true
```

3. Launch KSA via StarMap and open **`Mods -> KSA DLSS`** in the top menu bar:
   - Settings are saved to `%LOCALAPPDATA%\KsaDlss\settings.json`.
   - Enable **Load DLSS (NGX) on startup** (and optionally **Load 2x Frame Gen (Streamline) on startup**) and restart the game to initialize the upscaler and frame generator.
   - You can also override startup flags via environment variables (`KSA_DLSS_NGX=1` and `KSA_DLSS_FG_2X=1`) or launch with `Play-DLSS.cmd` / `Play-DLSS-FG.cmd`.

> `Play-DLSS.cmd` and `Play-DLSS-FG.cmd` in the repository root are local launch scripts. Adjust `STARMAP_INSTANCE_PATH` and the StarMap runtime path inside them if running on another machine.

## Project Structure

| Path | Description |
| --- | --- |
| `src/KsaDlss/` | StarMap entry point, settings UI, render pipeline hooks, camera/vessel motion-vector compute shaders (`.comp`), and C#-to-native DLL interop |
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
