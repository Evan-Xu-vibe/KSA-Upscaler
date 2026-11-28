# KSA DLSS Mod

《Kitten Space Agency》的 Windows x64 开发工程，目标是接入 DLSS 4.5 超分辨率和 DLSS 帧生成。当前版本包含 StarMap 启动入口、C# 到 C++ 的 ABI 检查和打包脚本，默认启动时只输出诊断信息。需要测试渲染尺寸时，可在启动 StarMap 的 PowerShell 窗口执行 `$env:KSA_DLSS_SCALE_PROBE = '1'`。此模式将场景宽高各减半，HUD 仍按交换链尺寸合成。两种尺寸不同时会临时跳过 UI 像素剔除，以避免错位遮挡。单独开启尺寸探针时使用游戏原有的合成路径。

## 在测试实例中启用超分

在启动 StarMap 的 PowerShell 窗口中设置 `$env:KSA_DLSS_NGX = '1'`。Mod 默认使用 Quality 模式与模型预设 M，按输出宽高的约三分之二渲染场景（2560×1440 时为 1707×960），并查询 NGX 推荐尺寸，并将全分辨率输出送入游戏的色调映射和 HUD 合成。游戏窗口有焦点时，按 F9 循环切换 Quality、Balanced、Performance，再回到 Quality。切换会按 NGX 推荐尺寸重建场景并重新开始累积历史。F8 用于在当前档位的 DLSS 和同输入尺寸的游戏缩放之间切换。重新启动默认使用 Quality。

同时设置 `$env:KSA_DLSS_COMPARE = '1'` 可执行自动 A/B。它在同一飞行场景依次比较静止镜头与水平转镜，记录 GPU 帧时间并保存四张含 HUD 的截图。性能与画质对比时应关闭会注入合成矩阵的运动诊断开关。截图保存在测试实例的 exports/screenshots 目录。

如需逐帧检查动态画质，启用 NGX，并将 `KSA_DLSS_SEQUENCE_DIR` 设为可写的输出目录，关闭其他比较与运动检查开关。测试会在独立的时间戳子目录保存游戏缩放、DLSS、切镜重置历史的 DLSS 三组原始帧。每组先预热 32 帧，再录制 112 帧。轨迹包含转镜、船体渲染姿态横移，以及第 64 帧的视角跳变（帧号从 0 起）。两组 DLSS 使用相同抖动序列。裁切区域宽高均为交换链的四分之一，像素格式记在日志中。录制使用 GPU 同步读回，适用于画质检查。

## 构建

准备 PowerShell 7.4+、.NET 10 SDK、Visual Studio 的 C++ x64 工具链、CMake 和 Git。工程以 KSA `2026.11.25.5949` 和 StarMap `0.5.4` 为开发基线。

```powershell
.\setup.ps1
.\build.ps1
```

`setup.ps1` 从官方来源准备项目内的依赖，会校验下载包的 SHA-256 和 DLSS SDK 的 Git 提交。

| 版本 | 项目内路径 | 用途 |
| --- | --- | --- |
| StarMap 0.5.4 | `.deps/StarMap-0.5.4` | C# 编译引用 |
| Vulkan SDK 1.4.363.1 | `.deps/VulkanSDK-1.4.363.1` | 头文件、导入库和 Vulkan 开发工具 |
| NVIDIA DLSS SDK 310.9.16 | `.deps/DLSS-310.9.16` | Windows x64 超分头文件、NGX 链接库及开发和发行版运行库 |
| NVIDIA Streamline SDK 2.14.16 | `.deps/Streamline-2.14.16` | 帧生成头文件、导入库和运行库 |

Vulkan SDK 使用 LunarG 的仅复制模式，CMake 直接使用项目里的头文件。首次准备依赖需要联网。`build.ps1` 默认使用本机的 `E:\Software\Kitten Space Agency`，其他路径可用 `.\build.ps1 -KsaDirectory 'D:\Games\Kitten Space Agency'` 指定。

构建产物是 `artifacts\KsaDlss.zip`。压缩包顶层的 `KsaDlss` 文件夹包含清单、Mod DLL、NVIDIA 超分运行库、运动矢量计算着色器和 .NET 依赖清单。

## 测试入口

要在游戏内测试，把压缩包里的 `KsaDlss` 文件夹放入一个 StarMap 测试配置的 `mods` 目录，并在同一配置的 `manifest.toml` 启用它。

```toml
[[mods]]
id = "KsaDlss"
enabled = true
```

通过 StarMap 启动 KSA。在启动控制台中检查 `[KsaDlss] Scaffold loaded. Native bridge ABI 3.`

开启尺寸探针后，Mod 在主视口抗锯齿之前读取场景深度，生成 RG16F 相机运动矢量。每个向量表示同一点从当前帧回到上一帧的位移，单位是场景渲染像素。天空仅使用相机旋转。

如需验证，在同一 PowerShell 窗口再设置 `$env:KSA_DLSS_MOTION_CHECK = '1'` 后启动测试实例。诊断依次测试静止、水平旋转 1°，以及水平平移 0.1 个场景单位时的近景、远景和天空。平移测试使用独立 D32 深度纹理，中心样本分别对应 10 和 100 个场景单位以及天空清屏深度。每次提交后读取中心像素，并将结果与 CPU 参考值写入 `GPU motion check` 日志。允许误差为每轴 0.03 个渲染像素。

NGX 模式自动修正飞行主视口内不透明船体的刚体运动。多船同屏时，Mod 根据各船提交的部件实例范围单独重绘深度，与场景深度匹配后写入该船的运动矢量。编辑器、缺少连续历史的船体及未覆盖的透明材质沿用相机运动矢量。

从工程目录启动 `Play-DLSS-Pair.cmd` 可在默认 Rocket 场景预览 Gemini7 横移经过 Rocket 的效果。这个入口仅修改测试进程中的渲染姿态，正常游玩使用 `Play-DLSS.cmd`。若要做数值回归，同时启用 NGX、`KSA_DLSS_MOTION_CHECK=1` 和 `KSA_DLSS_PAIR_CHECK=1`；日志中的 `Pair GPU` 报告两船的可见采样、交叠采样、背景及误差。

## 接入位置

| 路径 | 作用 |
| --- | --- |
| `src/KsaDlss` | StarMap 生命周期入口和 C# 到原生 DLL 的调用 |
| `native` | NGX Vulkan 扩展发现、能力查询、超分创建与逐帧求值 |
| `mod.toml` | StarMap 使用的 Mod 清单 |

超分输入包含 HDR 场景颜色、反向深度、低分辨率运动矢量与 32 相投影抖动。

使用 `Play-DLSS-FG.cmd` 启动 DLSS Quality + 2× 帧生成测试版。进入 SDR 透视场景后，游戏窗口有焦点时按 F10 可单独切换帧生成。F8 仍用于比较超分与游戏缩放。HDR、正交视图和游戏缩放走原始帧呈现。使用 `Play-DLSS.cmd` 可按原方式玩超分版。

帧生成从主视口获取深度、运动矢量、相机参数和全分辨率无 HUD 场景颜色。日志 `FG window` 按 120 次成功呈现汇总 Streamline 报告的帧数。游戏失去焦点时，驱动可能暂停插帧。

[StarMap 0.5.4](https://github.com/StarMapLoader/StarMap/releases/tag/0.5.4) · [LunarG Vulkan SDK](https://vulkan.lunarg.com/sdk/home) · [NVIDIA DLSS SDK 310.9.16](https://github.com/NVIDIA/DLSS/releases/tag/v310.9.16) · [NVIDIA Streamline SDK 2.14.16](https://github.com/NVIDIA-RTX/Streamline/releases/tag/v2.14.16) · [Streamline Vulkan 示例](https://github.com/nvpro-samples/vk_streamline)
