# KSA-Upscaler

[English](./README.md) | **简体中文**

《Kitten Space Agency》（KSA）的 Windows x64 超分辨率与帧生成 Mod，基于 [StarMap](https://github.com/StarMapLoader/StarMap) 加载，目前已接入 **NVIDIA DLSS 4.5 超分辨率（Super Resolution）** 与 **DLSS 2× 帧生成（Frame Generation）**。

## 核心特性

- **DLSS 超分辨率（NGX / Vulkan）**：默认使用 `Quality` 档位与模型预设 `M`（约 2/3 内部渲染分辨率，例如 2560×1440 输出对应 1707×960 场景渲染），输入包含 HDR 场景颜色、反向深度、低分辨率运动矢量与 32 相投影抖动，并将全分辨率输出送回游戏色调映射与 HUD 合成。
- **DLSS 2× 帧生成（Streamline）**：基于 NVIDIA Streamline 从主视口提取深度、运动矢量、相机参数与全分辨率无 HUD 场景颜色，在 SDR 透视场景中启用 2× 插帧；HDR、正交视图及游戏原生缩放自动回退原始帧呈现。
- **自研相机与船体运动矢量管线**：在主视口抗锯齿前读取场景深度生成 `RG16F` 相机运动矢量（天空仅计相机旋转），并自动修正飞行主视口内不透明船体的刚体运动；多船同屏时按部件实例范围重绘深度匹配并写入各自运动矢量（编辑器、缺少连续历史的船体及未覆盖透明材质沿用相机运动矢量）。
- **实时快捷键切换与 A/B 对照**：支持游戏内一键切换档位、对比 DLSS 与同分辨率游戏缩放，以及独立开关帧生成。

## 游戏内快捷键

游戏窗口处于焦点状态时可使用以下快捷键：

| 按键 | 功能 |
| --- | --- |
| `F8` | 在当前档位的 DLSS 与同内部渲染尺寸的游戏原生缩放之间切换 |
| `F9` | 循环切换 DLSS 档位：`Quality` → `Balanced` → `Performance` → `Quality`（按 NGX 推荐尺寸重建场景并重置历史） |
| `F10` | 在帧生成模式下单独开关 DLSS 2× 帧生成（仅 SDR 透视场景生效） |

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

1. 解压 `artifacts\KsaDlss.zip`，将 `KsaDlss` 文件夹复制到 StarMap 测试配置的 `mods` 目录。
2. 在该配置的 `manifest.toml` 中启用 Mod：

```toml
[[mods]]
id = "KsaDlss"
enabled = true
```

3. 启动前在 PowerShell 中按需设置环境变量，再通过 StarMap 启动 KSA：
   - **默认模式**（未设置开关）：仅加载入口并输出诊断日志，启动控制台可见 `[KsaDlss] Scaffold loaded. Native bridge ABI 3.`。
   - **启用 DLSS 超分**：`$env:KSA_DLSS_NGX = '1'`（重启默认使用 `Quality` 模式）。
   - **启用 DLSS 超分 + 2× 帧生成**：同时设置 `$env:KSA_DLSS_NGX = '1'` 与 `$env:KSA_DLSS_FG_2X = '1'`（游戏失焦时驱动可能暂停插帧；日志 `FG window` 按每 120 次成功呈现汇总 Streamline 报告帧数）。

> 工程根目录的 `Play-DLSS.cmd`、`Play-DLSS-FG.cmd` 与 `Play-DLSS-Pair.cmd` 为本地测试启动脚本，若在其他机器使用需按需调整其中的 `STARMAP_INSTANCE_PATH` 与 StarMap 运行时路径。

## 开发与诊断开关

以下环境变量用于画质对比、渲染尺寸探测与运动矢量数值回归：

| 环境变量 | 作用 |
| --- | --- |
| `KSA_DLSS_NGX=1` | 启用 DLSS 超分辨率管线 |
| `KSA_DLSS_FG_2X=1` | 启用 DLSS 2× 帧生成（需配合 `KSA_DLSS_NGX=1`） |
| `KSA_DLSS_SCALE_PROBE=1` | 将场景宽高减半渲染、HUD 仍按交换链尺寸合成（临时跳过 UI 像素剔除以避免错位遮挡），单独开启时走游戏原合成路径 |
| `KSA_DLSS_COMPARE=1` | 自动 A/B 对比：在飞行场景依次比较静止镜头与水平转镜，记录 GPU 帧时间并保存 4 张含 HUD 截图至测试实例 `exports/screenshots`（对比时应关闭运动诊断开关） |
| `KSA_DLSS_SEQUENCE_DIR=<目录>` | 启用 NGX 后逐帧录制动态画质序列：在时间戳子目录保存游戏缩放、DLSS、切镜重置历史 DLSS 三组原始帧（预热 32 帧 + 录制 112 帧，第 64 帧视角跳变，1/4 交换链裁切区域，GPU 同步读回） |
| `KSA_DLSS_MOTION_CHECK=1` | 配合尺寸探针运行相机运动矢量 GPU 回归测试（静止、水平旋转 1°、水平平移 0.1 场景单位，与 CPU 参考值比对，日志 `GPU motion check`，允许误差每轴 0.03 渲染像素） |
| `KSA_DLSS_PAIR_CHECK=1` | 配合 NGX 与 `KSA_DLSS_MOTION_CHECK=1` 运行双船运动矢量数值回归（日志 `Pair GPU` 报告可见采样、交叠采样、背景及误差）；`Play-DLSS-Pair.cmd` 可在默认 Rocket 场景预览 Gemini7 横移经过效果 |

## 项目结构

| 路径 | 说明 |
| --- | --- |
| `src/KsaDlss/` | StarMap 入口、渲染管线 Hook、相机/船体运动矢量计算着色器（`.comp`）及 C# 到原生 DLL 互操作 |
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
