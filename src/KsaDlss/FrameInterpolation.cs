using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using KSA;
using Render;

namespace KsaDlss;

internal static class FrameInterpolation
{
    internal static bool Requested => ModSettings.StartupFrameGen;
    private static bool initialized;
    private static int selectedMultiplier = 2;
    private static int appliedMode, appliedFrames;
    private static float appliedTargetFps;
    private static bool enabled, prepared, failed;
    private static long statsWindowStart;
    private static int statsRenders, statsPresented;
    private static uint statsStatusBits;
    private static Camera? previousCamera;
    private static double3 origin, previousPosition;
    private static float4x4 previousVP;

    internal enum Status
    {
        DisabledStartup,
        Unavailable,
        Off,
        BypassedDlssOff,
        PausedHdr,
        PausedOrthographic,
        Active,
        Standby
    }

    internal static bool Enabled => enabled;
    internal static bool Failed => failed;
    internal static int MaxMultiplier { get; private set; } = 2;
    internal static bool DynamicSupported { get; private set; }
    internal static bool CapabilitiesQueried { get; private set; }
    internal static bool HasMeasuredFps { get; private set; }
    internal static double MeasuredRenderFps { get; private set; }
    internal static double MeasuredOutputFps { get; private set; }
    internal static double MeasuredMultiplier { get; private set; } = 1.0;
    internal static uint LastStatusBits { get; private set; }

    internal static int SelectedMultiplier
    {
        get
        {
            EnsureInitialized();
            return Requested ? selectedMultiplier : 0;
        }
    }

    internal static int EffectiveMultiplier
    {
        get
        {
            if (!Requested || SelectedMultiplier == 0) return 0;
            if (SelectedMultiplier == -1) return DynamicSupported ? -1 : MaxMultiplier;
            return Math.Clamp(SelectedMultiplier, 2, MaxMultiplier);
        }
    }

    internal static int ReportMode => enabled ? (appliedMode == 2 ? -1 : appliedFrames + 1) : 0;

    private static void EnsureInitialized()
    {
        if (initialized) return;
        initialized = true;
        selectedMultiplier = ModSettings.Current.FrameGenMultiplier;
        if (selectedMultiplier == 0 && ModSettings.FrameGenEnvOverride && Requested)
            selectedMultiplier = 2;
    }

    internal static void SetMultiplier(int multiplier)
    {
        EnsureInitialized();
        if (multiplier != 0 && multiplier != -1 && multiplier < 2) return;
        if (selectedMultiplier == multiplier) return;
        selectedMultiplier = multiplier;
        ModSettings.Current.FrameGenMultiplier = multiplier;
        ModSettings.Save();
        ResetStatsWindow();
        string desc = multiplier == 0 ? "off" : multiplier == -1 ? "dynamic" : $"{multiplier}x";
        Console.WriteLine($"[KsaDlss] Frame generation mode: {desc}");
    }

    internal static void RecordFrame(int presented, uint status)
    {
        long now = Stopwatch.GetTimestamp();
        if (statsWindowStart == 0)
        {
            statsWindowStart = now;
            statsRenders = 0;
            statsPresented = 0;
            statsStatusBits = 0;
        }
        statsRenders++;
        statsPresented += Math.Max(1, presented);
        statsStatusBits |= status;
        double elapsed = (now - statsWindowStart) / (double)Stopwatch.Frequency;
        if (elapsed >= 0.5)
        {
            MeasuredRenderFps = statsRenders / elapsed;
            MeasuredOutputFps = statsPresented / elapsed;
            MeasuredMultiplier = (double)statsPresented / statsRenders;
            LastStatusBits = statsStatusBits;
            HasMeasuredFps = true;
            ResetStatsWindow();
        }
    }

    private static void ResetStatsWindow()
    {
        statsWindowStart = 0;
        statsRenders = 0;
        statsPresented = 0;
        statsStatusBits = 0;
    }

    internal static void SetDynamicTargetFps(int fps)
    {
        int clamped = Math.Max(0, fps);
        if (ModSettings.Current.DynamicTargetFps == clamped) return;
        ModSettings.Current.DynamicTargetFps = clamped;
        ModSettings.Save();
    }

    internal static void QueryCapabilities()
    {
        int result = KsaFg_Capabilities(out int maxFrames, out int dyn);
        if (result == 0 && maxFrames >= 1)
        {
            MaxMultiplier = 1 + maxFrames;
            DynamicSupported = dyn != 0;
            CapabilitiesQueried = true;
            Console.WriteLine($"[KsaDlss] FG capabilities: max={MaxMultiplier}x, dynamic={DynamicSupported}");
        }
    }

    internal static Status GetStatus()
    {
        if (!Requested) return Status.DisabledStartup;
        if (!FramePresentation.Active || failed) return Status.Unavailable;
        if (SelectedMultiplier == 0) return Status.Off;
        if (Ngx.ByPass) return Status.BypassedDlssOff;
        if (HdrOutput.Active) return Status.PausedHdr;
        if (Program.MainViewport?.GetCamera()?.Orthographic == true) return Status.PausedOrthographic;
        return enabled ? Status.Active : Status.Standby;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Constants
    {
        public float4x4 Projection, InverseProjection, ClipToPrevious, PreviousToClip;
        public float3 Position, Right, Up, Forward;
        public float2 Jitter, MotionScale;
        public float Near, Far, Fov, Aspect;
        public int Reset;
    }

    [DllImport("KsaFrameGen.dll")] private static extern int KsaFg_Constants(in Constants constants);
    [DllImport("KsaFrameGen.dll")] private static extern int KsaFg_Capabilities(out int maxFramesToGenerate, out int dynamicSupported);
    [DllImport("KsaFrameGen.dll")] private static extern int KsaFg_Configure(int mode, int numFrames, float dynamicTargetFps);

    internal static bool Prepare(Camera camera, ViewProjection vp, ViewProjection inverse, float2 jitter, bool reset)
    {
        if (!Requested) return true;
        EnsureInitialized();
        if (!CapabilitiesQueried) QueryCapabilities();
        int eff = EffectiveMultiplier;
        if (eff == 0 || failed || camera.Orthographic) return false;
        (int mode, int frames, float targetFps) = eff == -1
            ? (2, 0, (float)ModSettings.Current.DynamicTargetFps)
            : (1, eff - 1, 0f);
        bool modeChanged = !enabled || appliedMode != mode || appliedFrames != frames || appliedTargetFps != targetFps;
        reset |= previousCamera != camera || modeChanged;
        var position = camera.PositionEcl;
        if (reset) origin = position;
        var toPrevious = reset ? float4x4.Identity : inverse.viewProjection *
            float4x4.CreateTranslation(float3.Pack(position - previousPosition)) * previousVP;
        if (!float4x4.Invert(toPrevious, out var fromPrevious)) return false;
        var view = inverse.view;
        var size = camera.FramebufferSize;
        var c = new Constants {
            Projection = vp.projection, InverseProjection = inverse.projection,
            ClipToPrevious = toPrevious, PreviousToClip = fromPrevious, Position = float3.Pack(position - origin),
            Right = new(view.M11, view.M12, view.M13), Up = new(view.M21, view.M22, view.M23),
            Forward = new(-view.M31, -view.M32, -view.M33), Jitter = jitter,
            MotionScale = new(1f / size.X, 1f / size.Y), Near = camera.NearPlane, Far = camera.FarPlane,
            Fov = 2 * MathF.Atan(1 / MathF.Abs(vp.projection.M22)), Aspect = camera.AspectRatio, Reset = reset ? 1 : 0
        };
        if (!Check(KsaFg_Constants(in c), "camera constants")) return false;
        if (modeChanged)
        {
            if (!Check(KsaFg_Configure(mode, frames, targetFps), "configure")) return false;
            appliedMode = mode;
            appliedFrames = frames;
            appliedTargetFps = targetFps;
            enabled = true;
        }
        previousCamera = camera;
        previousVP = vp.viewProjection;
        previousPosition = position;
        return true;
    }

    internal static void InputsComplete() => prepared = true;

    internal static void BeforePresent()
    {
        if (!prepared) Disable();
        prepared = false;
    }

    internal static void BeginFrame() => prepared = false;

    internal static void Disable()
    {
        if (enabled && Check(KsaFg_Configure(0, 1, 0f), "disable"))
        {
            enabled = false;
            appliedMode = 0;
            appliedFrames = 0;
            appliedTargetFps = 0f;
            ResetStatsWindow();
        }
        previousCamera = null;
        prepared = false;
    }

    private static bool Check(int result, string operation)
    {
        if (result == 0) return true;
        if (!failed) Console.Error.WriteLine($"[KsaDlss] FG {operation} failed: {result}");
        failed = true;
        return false;
    }
}
