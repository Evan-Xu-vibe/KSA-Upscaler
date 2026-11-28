using System;
using System.IO;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using KSA;

namespace KsaDlss;

internal static class SettingsWindow
{
    private static bool visible;
    private static bool fontInstalled;
    private static ImFontPtr cjkFont;

    private static readonly string[] CjkFontFiles =
    [
        "msyh.ttc",
        "simhei.ttf",
        "Deng.ttf",
        "simsun.ttc"
    ];

    private static readonly Ngx.QualityMode[] QualityModes =
    [
        Ngx.QualityMode.Dlaa,
        Ngx.QualityMode.Quality,
        Ngx.QualityMode.Balanced,
        Ngx.QualityMode.Performance,
        Ngx.QualityMode.UltraPerformance
    ];

    private static readonly Ngx.ModelPreset[] ModelPresets =
    [
        Ngx.ModelPreset.Default,
        Ngx.ModelPreset.M,
        Ngx.ModelPreset.K,
        Ngx.ModelPreset.L,
        Ngx.ModelPreset.J
    ];

    private static readonly int[] DynamicFpsOptions = [0, 60, 90, 120, 144, 165, 240, 360];

    internal static void Install()
    {
        if (fontInstalled) return;
        fontInstalled = true;
        var harmony = new Harmony("KsaDlss.UiFont");
        try
        {
            var regenerate = AccessTools.Method(typeof(FontManager), nameof(FontManager.RegenerateFonts));
            if (regenerate != null)
            {
                harmony.Patch(regenerate,
                    prefix: new HarmonyMethod(typeof(SettingsWindow), nameof(ClearFont)),
                    postfix: new HarmonyMethod(typeof(SettingsWindow), nameof(LoadCjkFont)));
            }

            var initialize = AccessTools.Method(typeof(FontManager), nameof(FontManager.Initialize));
            if (initialize != null)
            {
                harmony.Patch(initialize,
                    postfix: new HarmonyMethod(typeof(SettingsWindow), nameof(LoadCjkFont)));
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[KsaDlss] Could not hook UI font atlas: {error.Message}");
        }
    }

    private static void ClearFont() => cjkFont = default;

    private static void LoadCjkFont()
    {
        if (!cjkFont.IsNull()) return;
        try
        {
            string fontsDir = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            foreach (string file in CjkFontFiles)
            {
                string path = Path.Combine(fontsDir, file);
                if (!File.Exists(path)) continue;
                cjkFont = ImGui.GetIO().Fonts.AddFontFromFileTTF(path);
                break;
            }
        }
        catch (Exception error)
        {
            cjkFont = default;
            Console.Error.WriteLine($"[KsaDlss] Failed to load CJK font: {error.Message}");
        }
    }

    internal static void Toggle() => visible = !visible;

    internal static void Draw()
    {
        if (!visible) return;

        bool zh = ModSettings.Current.Language == UiLanguage.Chinese;
        bool pushedFont = zh && !cjkFont.IsNull();
        if (pushedFont) ImGui.PushFont(cjkFont, ImGui.GetFontSize());

        string title = zh ? "KSA DLSS 设置###KsaDlssSettings" : "KSA DLSS Settings###KsaDlssSettings";
        ImGui.SetNextWindowSize(new float2(360f, 0f), ImGuiCond.FirstUseEver);
        if (ImGui.Begin(title, ref visible, ImGuiWindowFlags.AlwaysAutoResize))
        {
            DrawLanguageSelector(zh);
            DrawStatusSection(zh);
            DrawRuntimeSection(zh);
            DrawStartupSection(zh);
        }
        ImGui.End();

        if (pushedFont) ImGui.PopFont();
    }

    private static void DrawLanguageSelector(bool zh)
    {
        string label = zh ? "语言 / Language###Lang" : "Language / 语言###Lang";
        string preview = zh ? "简体中文" : "English";
        if (ImGui.BeginCombo(label, preview))
        {
            if (ImGui.Selectable("English", !zh))
            {
                ModSettings.Current.Language = UiLanguage.English;
                ModSettings.Save();
            }
            if (ImGui.Selectable("简体中文", zh))
            {
                ModSettings.Current.Language = UiLanguage.Chinese;
                ModSettings.Save();
            }
            ImGui.EndCombo();
        }
    }

    private static void DrawStatusSection(bool zh)
    {
        ImGui.SeparatorText(zh ? "状态" : "Status");
        string dlssStatus = !Ngx.Requested
            ? (zh ? "DLSS：未启用（请在下方勾选后重启）" : "DLSS: Disabled (enable below and restart)")
            : Ngx.Failed
                ? (zh ? "DLSS：初始化失败（请查看控制台日志）" : "DLSS: Failed (check console log)")
                : !Ngx.Ready
                    ? (zh ? "DLSS：初始化中..." : "DLSS: Initializing...")
                    : Ngx.ByPass
                        ? (zh ? "DLSS：已旁路（游戏原生缩放）" : "DLSS: Bypassed (Game Scaling)")
                        : (zh ? $"DLSS：已启用（{QualityLabel(Ngx.Mode, true)} / {PresetShortLabel(Ngx.Preset, true)}）" : $"DLSS: Active ({QualityLabel(Ngx.Mode, false)} / {PresetShortLabel(Ngx.Preset, false)})");
        ImGui.Text(dlssStatus);

        try
        {
            var renderer = Program.GetRenderer();
            var sceneTarget = Program.MainViewport?.OffscreenTarget;
            if (renderer != null && sceneTarget != null)
            {
                var scene = sceneTarget.Extent;
                var output = renderer.SwapchainExtent;
                if (scene.Width > 0 && scene.Height > 0 && output.Width > 0 && output.Height > 0)
                {
                    string prefix = zh ? "分辨率：" : "Resolution: ";
                    ImGui.Text($"{prefix}{scene.Width}x{scene.Height} -> {output.Width}x{output.Height}");
                }
            }
        }
        catch
        {
            // Renderer or main viewport is not ready during early startup frames.
        }

        ImGui.Text($"{(zh ? "帧生成：" : "Frame Gen: ")}{FrameGenStatusLabel(FrameInterpolation.GetStatus(), zh)}");
        if (FrameInterpolation.CapabilitiesQueried)
        {
            string hwText = zh
                ? $"帧生成支持：最高 {FrameInterpolation.MaxMultiplier}x" + (FrameInterpolation.DynamicSupported ? "，支持动态" : "")
                : $"FG Hardware: up to {FrameInterpolation.MaxMultiplier}x" + (FrameInterpolation.DynamicSupported ? ", Dynamic supported" : "");
            ImGui.TextDisabled(hwText);
        }

        if (FrameInterpolation.HasMeasuredFps)
        {
            if (FramePresentation.Active)
            {
                string fpsText = zh
                    ? $"帧率：渲染 {FrameInterpolation.MeasuredRenderFps:F1} FPS -> 输出 {FrameInterpolation.MeasuredOutputFps:F1} FPS（实测 {FrameInterpolation.MeasuredMultiplier:F2}x）"
                    : $"FPS: Render {FrameInterpolation.MeasuredRenderFps:F1} -> Output {FrameInterpolation.MeasuredOutputFps:F1} ({FrameInterpolation.MeasuredMultiplier:F2}x)";
                ImGui.Text(fpsText);

                if (FrameInterpolation.LastStatusBits != 0)
                {
                    ImGui.TextColored(new float4(1f, 0.8f, 0.2f, 1f), zh
                        ? $"FG 驱动状态码：0x{FrameInterpolation.LastStatusBits:X}"
                        : $"FG Driver Status: 0x{FrameInterpolation.LastStatusBits:X}");
                }
            }
            else
            {
                ImGui.Text(zh
                    ? $"帧率：渲染 {FrameInterpolation.MeasuredRenderFps:F1} FPS"
                    : $"FPS: Render {FrameInterpolation.MeasuredRenderFps:F1}");
            }
        }
    }

    private static void DrawRuntimeSection(bool zh)
    {
        ImGui.SeparatorText(zh ? "实时设置" : "Runtime");

        ImGui.BeginDisabled(!Ngx.Ready);
        bool dlssActive = !Ngx.ByPass;
        if (ImGui.Checkbox(zh ? "启用 DLSS 超分辨率" : "Enable DLSS Super Resolution", ref dlssActive))
            Ngx.Switch(!dlssActive);

        string qualityLabel = zh ? "质量档位###Quality" : "Quality Mode###Quality";
        if (ImGui.BeginCombo(qualityLabel, QualityLabel(Ngx.Mode, zh)))
        {
            foreach (var mode in QualityModes)
            {
                if (ImGui.Selectable(QualityLabel(mode, zh), mode == Ngx.Mode))
                    Ngx.RequestQuality(mode);
            }
            ImGui.EndCombo();
        }

        string presetLabel = zh ? "模型预设###Preset" : "Model Preset###Preset";
        if (ImGui.BeginCombo(presetLabel, PresetLabel(Ngx.Preset, zh)))
        {
            foreach (var preset in ModelPresets)
            {
                if (ImGui.Selectable(PresetLabel(preset, zh), preset == Ngx.Preset))
                    Ngx.RequestPreset(preset);
            }
            ImGui.EndCombo();
        }
        ImGui.EndDisabled();

        bool fgAvailable = Ngx.Ready && FrameInterpolation.Requested && FramePresentation.Active && !FrameInterpolation.Failed;
        ImGui.BeginDisabled(!fgAvailable);
        int selectedFg = FrameInterpolation.SelectedMultiplier;
        string fgLabel = zh ? "帧生成倍率###FG" : "Frame Generation###FG";
        if (ImGui.BeginCombo(fgLabel, FrameGenMultiplierLabel(selectedFg, zh)))
        {
            if (ImGui.Selectable(FrameGenMultiplierLabel(0, zh), selectedFg == 0))
                FrameInterpolation.SetMultiplier(0);

            int maxMult = Math.Max(2, FrameInterpolation.MaxMultiplier);
            for (int m = 2; m <= maxMult; m++)
            {
                if (ImGui.Selectable(FrameGenMultiplierLabel(m, zh), selectedFg == m))
                    FrameInterpolation.SetMultiplier(m);
            }

            if (FrameInterpolation.DynamicSupported)
            {
                if (ImGui.Selectable(FrameGenMultiplierLabel(-1, zh), selectedFg == -1))
                    FrameInterpolation.SetMultiplier(-1);
            }
            ImGui.EndCombo();
        }

        if (fgAvailable && selectedFg == -1 && FrameInterpolation.DynamicSupported)
        {
            int targetFps = ModSettings.Current.DynamicTargetFps;
            string fpsLabel = zh ? "动态目标帧率###DynFps" : "Dynamic Target FPS###DynFps";
            if (ImGui.BeginCombo(fpsLabel, DynamicFpsLabel(targetFps, zh)))
            {
                foreach (int fps in DynamicFpsOptions)
                {
                    if (ImGui.Selectable(DynamicFpsLabel(fps, zh), targetFps == fps))
                        FrameInterpolation.SetDynamicTargetFps(fps);
                }
                ImGui.EndCombo();
            }
        }
        ImGui.EndDisabled();
    }

    private static void DrawStartupSection(bool zh)
    {
        ImGui.SeparatorText(zh ? "启动设置（需重启）" : "Startup (Restart Required)");

        bool startDlss = ModSettings.Current.EnableDlss;
        if (ImGui.Checkbox(zh ? "启动时加载 DLSS (NGX)" : "Load DLSS (NGX) on startup", ref startDlss))
        {
            ModSettings.Current.EnableDlss = startDlss;
            if (!startDlss) ModSettings.Current.EnableFrameGen = false;
            ModSettings.Save();
        }
        if (ModSettings.DlssEnvOverride)
            ImGui.TextDisabled(zh ? "当前受环境变量 KSA_DLSS_NGX 覆盖。" : "Overridden by KSA_DLSS_NGX environment variable.");

        bool startFg = ModSettings.Current.EnableFrameGen;
        if (ImGui.Checkbox(zh ? "启动时加载帧生成 (Streamline)" : "Load Frame Gen (Streamline) on startup", ref startFg))
        {
            ModSettings.Current.EnableFrameGen = startFg;
            if (startFg) ModSettings.Current.EnableDlss = true;
            ModSettings.Save();
        }
        if (ModSettings.FrameGenEnvOverride)
            ImGui.TextDisabled(zh ? "当前受环境变量 KSA_DLSS_FG_2X 覆盖。" : "Overridden by KSA_DLSS_FG_2X environment variable.");

        if (ModSettings.RestartRequired)
            ImGui.TextColored(new float4(1f, 0.8f, 0.2f, 1f), zh ? "请重启游戏以应用启动设置。" : "Restart KSA to apply startup changes.");
    }

    private static string QualityLabel(Ngx.QualityMode mode, bool zh) => (mode, zh) switch
    {
        (Ngx.QualityMode.Dlaa, true) => "DLAA (原生分辨率)",
        (Ngx.QualityMode.Dlaa, false) => "DLAA (Native)",
        (Ngx.QualityMode.Quality, true) => "质量 (Quality)",
        (Ngx.QualityMode.Quality, false) => "Quality",
        (Ngx.QualityMode.Balanced, true) => "平衡 (Balanced)",
        (Ngx.QualityMode.Balanced, false) => "Balanced",
        (Ngx.QualityMode.Performance, true) => "性能 (Performance)",
        (Ngx.QualityMode.Performance, false) => "Performance",
        (Ngx.QualityMode.UltraPerformance, true) => "超高性能 (Ultra Perf)",
        (Ngx.QualityMode.UltraPerformance, false) => "Ultra Performance",
        _ => mode.ToString()
    };

    private static string PresetShortLabel(Ngx.ModelPreset preset, bool zh) => preset switch
    {
        Ngx.ModelPreset.Default => zh ? "默认" : "Default",
        Ngx.ModelPreset.J => zh ? "预设 J" : "Preset J",
        Ngx.ModelPreset.K => zh ? "预设 K" : "Preset K",
        Ngx.ModelPreset.L => zh ? "预设 L" : "Preset L",
        Ngx.ModelPreset.M => zh ? "预设 M" : "Preset M",
        _ => preset.ToString()
    };

    private static string PresetLabel(Ngx.ModelPreset preset, bool zh) => (preset, zh) switch
    {
        (Ngx.ModelPreset.Default, true) => "默认 (驱动自动)",
        (Ngx.ModelPreset.Default, false) => "Default (Auto)",
        (Ngx.ModelPreset.M, true) => "预设 M (DLSS 4.5 性能)",
        (Ngx.ModelPreset.M, false) => "Preset M (DLSS 4.5 Perf)",
        (Ngx.ModelPreset.K, true) => "预设 K (Transformer 画质)",
        (Ngx.ModelPreset.K, false) => "Preset K (Transformer HQ)",
        (Ngx.ModelPreset.L, true) => "预设 L (DLSS 4.5 超性能)",
        (Ngx.ModelPreset.L, false) => "Preset L (DLSS 4.5 Ultra Perf)",
        (Ngx.ModelPreset.J, true) => "预设 J (Transformer 低拖影)",
        (Ngx.ModelPreset.J, false) => "Preset J (Transformer)",
        _ => preset.ToString()
    };

    private static string FrameGenMultiplierLabel(int multiplier, bool zh) => multiplier switch
    {
        0 => zh ? "关闭" : "Off",
        -1 => zh ? "动态 (Dynamic)" : "Dynamic",
        _ => $"{multiplier}x"
    };

    private static string DynamicFpsLabel(int fps, bool zh) => fps <= 0
        ? (zh ? "自动（显示器刷新率）" : "Auto (Display Refresh)")
        : $"{fps} FPS";

    private static string FrameGenStatusLabel(FrameInterpolation.Status status, bool zh)
    {
        if (status == FrameInterpolation.Status.Active)
        {
            int eff = FrameInterpolation.EffectiveMultiplier;
            if (eff == -1) return zh ? "运行中 (动态)" : "Active (Dynamic)";
            return zh ? $"运行中 ({eff}x)" : $"Active ({eff}x)";
        }

        return (status, zh) switch
        {
            (FrameInterpolation.Status.DisabledStartup, true) => "未启用（需开启启动加载）",
            (FrameInterpolation.Status.DisabledStartup, false) => "Disabled (startup)",
            (FrameInterpolation.Status.Unavailable, true) => "不可用",
            (FrameInterpolation.Status.Unavailable, false) => "Unavailable",
            (FrameInterpolation.Status.Off, true) => "已关闭",
            (FrameInterpolation.Status.Off, false) => "Off",
            (FrameInterpolation.Status.BypassedDlssOff, true) => "已旁路（DLSS 未开启）",
            (FrameInterpolation.Status.BypassedDlssOff, false) => "Bypassed (DLSS Off)",
            (FrameInterpolation.Status.PausedHdr, true) => "已暂停（HDR 模式）",
            (FrameInterpolation.Status.PausedHdr, false) => "Paused (HDR)",
            (FrameInterpolation.Status.PausedOrthographic, true) => "已暂停（正交视图）",
            (FrameInterpolation.Status.PausedOrthographic, false) => "Paused (Orthographic)",
            (FrameInterpolation.Status.Standby, true) => "待机中",
            _ => "Standby"
        };
    }
}
