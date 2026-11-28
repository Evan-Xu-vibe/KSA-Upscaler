# KSA-Upscaler

[English](./README.md) | **简体中文**

《Kitten Space Agency》（KSA）的 Windows x64 超分辨率与帧生成 Mod，基于 [StarMap](https://github.com/StarMapLoader/StarMap) 加载，目前已接入 **NVIDIA DLSS 4.5 超分辨率（Super Resolution）** 与 **DLSS 2× 帧生成（Frame Generation）**。

## 核心特性

- **DLSS 超分辨率（NGX / Vulkan）**：默认使用 `Quality` 档位与模型预设 `M`（约 2/3 内部渲染分辨率，例如 2560×1440 输出对应 1707×960 场景渲染），输入包含 HDR 场景颜色、反向深度、低分辨率运动矢量与 32 相投影抖动，并将全分辨率输出送回游戏色调映射与 HUD 合成。
- **DLSS 2× 帧生成（Streamline）**：基于 NVIDIA Streamline 从主视口提取深度、运动矢量、相机参数与全分辨率无 HUD 场景颜色，在 SDR 透视场景中启用 2× 插帧；HDR、正交视图及游戏原生缩放自动回退原始帧呈现。
- **自研相机与船体运动矢量管线**：在主视口抗锯齿前读取场景深度生成 `RG16F` 相机运动矢量（天空仅计相机旋转），并自动修正飞行主视口内不透明船体的刚体运动；多船同屏时按部件实例范围重绘深度匹配并写入各自运动矢量（编辑器、缺少连续历史的船体及未覆盖透明材质沿用相机运动矢量）。
- **游戏内中英文设置界面**：通过顶部菜单栏 `Mods -> KSA DLSS` 打开设置窗口，支持实时开关 DLSS 超分辨率、切换质量档位（`Quality` / `Balanced` / `Performance`）、开关 2× 帧生成、查看实时分辨率与状态、切换中英文界面并持久化启动配置。

## 环境要求

- **操作系统**：Windows x64
- **构建工具**：PowerShell 7.4+、.NET 10 SDK、Visual Studio C++ x64 工具链、CMake 3.23+、Git
- **开发基线**：KSA `2026.11.25.5949`、StarMap `0.5.4`
- **显卡与驱动**：支持 DLSS / DLSS Frame Generation 的 NVIDIA RTX 显卡及对应驱动

## 构建与打包

### 1. 拉取依赖

首次构建需要联网运行 `setup.ps1`，脚本会从官方渠道下载依赖并校验 SHA-256 及 Git 提交哈希：

```powershell
.\setup.ps1
```

| 依赖 | 项目内路径 | 用途 |
| --- | --- | --- |
| StarMap 0.5.4 | `.deps/StarMap-0.5.4` | C# 编译引用（`StarMap.API.dll`、`0Harmony.dll`） |
| Vulkan SDK 1.4.363.1 | `.deps/VulkanSDK-1.4.363.1` | Vulkan 头文件、导入库与开发工具（LunarG 仅复制模式） |
| NVIDIA DLSS SDK 310.9.16 | `.deps/DLSS-310.9.16` | Windows x64 超分头文件、NGX 静态库及开发/发行版运行库 |
| NVIDIA Streamline SDK 2.14.16 | `.deps/Streamline-2.14.16` | 帧生成头文件、导入库及运行库 |

### 2. 编译打包

```powershell
.\build.ps1
```

`build.ps1` 默认从 `E:\Software\Kitten Space Agency` 读取游戏程序集；若游戏安装在其他路径，可通过参数指定：

```powershell
.\build.ps1 -KsaDirectory 'D:\Games\Kitten Space Agency'
```

构建产物位于 `artifacts\KsaDlss.zip`，压缩包顶层的 `KsaDlss` 文件夹包含 Mod 清单、托管与原生 DLL、运动矢量计算着色器以及 NVIDIA 运行库与许可证文件。

## 安装与使用

1. 解压 `artifacts\KsaDlss.zip`，将 `KsaDlss` 文件夹复制到 StarMap 实例的 `mods` 目录。
2. 在该实例的 `manifest.toml` 中启用 Mod：

```toml
[[mods]]
id = "KsaDlss"
enabled = true
```

3. 通过 StarMap 启动 KSA 后，打开顶部菜单栏 **`Mods -> KSA DLSS`**：
   - 设置保存在 `%LOCALAPPDATA%\KsaDlss\settings.json`。
   - 勾选 **启动时加载 DLSS (NGX)**（以及按需勾选 **启动时加载 2x 帧生成 (Streamline)**）并重启游戏即可启用。
   - 也支持在启动前通过环境变量（`KSA_DLSS_NGX=1`、`KSA_DLSS_FG_2X=1`）覆盖启动开关，或直接使用根目录的 `Play-DLSS.cmd` / `Play-DLSS-FG.cmd` 启动。

> 工程根目录的 `Play-DLSS.cmd` 与 `Play-DLSS-FG.cmd` 为本地启动脚本，若在其他机器使用需按需调整其中的 `STARMAP_INSTANCE_PATH` 与 StarMap 运行时路径。

## 项目结构

| 路径 | 说明 |
| --- | --- |
| `src/KsaDlss/` | StarMap 入口、设置界面、渲染管线 Hook、相机/船体运动矢量计算着色器（`.comp`）及 C# 到原生 DLL 互操作 |
| `native/` | C++ / CMake 原生桥接库（`KsaDlssNative` 与 `KsaFrameGen`），负责 NGX Vulkan 扩展发现、能力查询、超分求值与 Streamline 帧生成 |
| `mod.toml` | StarMap Mod 清单 |
| `setup.ps1` | 外部 SDK 自动下载与完整性校验脚本 |
| `build.ps1` | 托管/原生双端编译与 `KsaDlss.zip` 打包脚本 |

## 相关资源

- [StarMap 0.5.4](https://github.com/StarMapLoader/StarMap/releases/tag/0.5.4)
- [LunarG Vulkan SDK](https://vulkan.lunarg.com/sdk/home)
- [NVIDIA DLSS SDK 310.9.16](https://github.com/NVIDIA/DLSS/releases/tag/v310.9.16)
- [NVIDIA Streamline SDK 2.14.16](https://github.com/NVIDIA-RTX/Streamline/releases/tag/v2.14.16)
- [NVIDIA Streamline Vulkan 示例](https://github.com/nvpro-samples/vk_streamline)
