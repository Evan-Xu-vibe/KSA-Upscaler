using System;
using System.Runtime.InteropServices;
using Core;
using HarmonyLib;
using KSA;

namespace KsaDlss;

internal static class FrameTiming
{
    private enum Marker { SimulationStart, SimulationEnd, RenderSubmitStart, RenderSubmitEnd, PresentStart, PresentEnd }
    private static bool failed, tracking, submitting, presenting;
    private static int completeFrames;

    [DllImport("KsaFrameGen.dll")] private static extern int KsaFg_BeginFrame();
    [DllImport("KsaFrameGen.dll")] private static extern int KsaFg_Mark(Marker marker);

    internal static void Install(Harmony patches)
    {
        patches.Patch(AccessTools.Method(typeof(Program), "OnFrame"),
            prefix: new HarmonyMethod(typeof(FrameTiming), nameof(Begin)),
            postfix: new HarmonyMethod(typeof(FrameTiming), nameof(End)));
        patches.Patch(AccessTools.Method(typeof(Program), "OnPreRender"),
            prefix: new HarmonyMethod(typeof(FrameTiming), nameof(BeginRender)));
        patches.Patch(AccessTools.Method(typeof(Renderer), "PresentFrame"),
            prefix: new HarmonyMethod(typeof(FrameTiming), nameof(BeginPresent)),
            postfix: new HarmonyMethod(typeof(FrameTiming), nameof(EndPresent)));
    }

    internal static bool Recording => tracking && submitting && !presenting;

    private static void Begin()
    {
        FrameInterpolation.BeginFrame();
        tracking = FramePresentation.Active && !failed && Program.IsLoaded && Check(KsaFg_BeginFrame(), "begin frame");
        submitting = presenting = false;
    }
    private static void BeginRender()
    {
        if (tracking) submitting = Mark(Marker.SimulationEnd) && Mark(Marker.RenderSubmitStart);
    }
    private static void BeginPresent()
    {
        FrameInterpolation.BeforePresent();
        if (Recording) presenting = Mark(Marker.RenderSubmitEnd) && Mark(Marker.PresentStart);
    }
    private static void EndPresent()
    {
        if (!presenting) return;
        if (Mark(Marker.PresentEnd) && ++completeFrames == 120)
            Console.WriteLine("[KsaDlss] Reflex: 120 complete gameplay frames with sleep and all six markers.");
        tracking = submitting = presenting = false;
    }
    private static void End()
    {
        // A resize or a skipped frame may return without submitting or presenting.
        if (tracking && !presenting) Mark(submitting ? Marker.RenderSubmitEnd : Marker.SimulationEnd);
        tracking = submitting = presenting = false;
    }
    private static bool Mark(Marker marker) => Check(KsaFg_Mark(marker), marker.ToString());
    private static bool Check(int result, string stage)
    {
        if (result == 0) return true;
        failed = true;
        tracking = false;
        Console.Error.WriteLine($"[KsaDlss] Reflex disabled at {stage}: Streamline result {result}");
        return false;
    }
}
