using System;
using System.Collections.Generic;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Core;
using HarmonyLib;
using KSA;

namespace KsaDlss;

internal static class ScaleProbe
{
    private static (int, int, int, int) lastReported;
    private static VkExtent2D? appliedExtent;

    internal static void Install()
    {
        var patches = new Harmony("KsaDlss.ScaleProbe");
        try
        {
            VesselBatches.Install(patches);
            VesselPairCheck.Install(patches);
            patches.Patch(AccessTools.Method(typeof(Loading), nameof(Loading.OnFrame)),
                transpiler: new HarmonyMethod(typeof(ScaleProbe), nameof(UseLoadingBackbuffer)));
            patches.Patch(AccessTools.Method(typeof(Renderer), "CreateSwapchain"),
                postfix: new HarmonyMethod(typeof(ScaleProbe), nameof(UpdateRenderExtent)));
            patches.Patch(AccessTools.Method(typeof(Program), "RebuildRenderer"),
                prefix: new HarmonyMethod(typeof(ScaleProbe), nameof(OnRebuild)));
            patches.Patch(AccessTools.Method(typeof(GameSettings), nameof(GameSettings.UiPixelCulling)),
                postfix: new HarmonyMethod(typeof(ScaleProbe), nameof(CheckMaskExtent)));
            patches.Patch(AccessTools.Method(typeof(Program), nameof(Program.Dispose), Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(Ngx), nameof(Ngx.Shutdown)));
            if (Environment.GetEnvironmentVariable("KSA_DLSS_MOTION_CHECK") == "1")
                patches.Patch(AccessTools.Method(typeof(Program), "PostRender"),
                    postfix: new HarmonyMethod(typeof(MotionCheck), nameof(MotionCheck.ReadAfterSubmit)));
            patches.Patch(AccessTools.Method(typeof(Program), "RenderAaPreparePasses"),
                prefix: new HarmonyMethod(typeof(SceneInputProbe), nameof(SceneInputProbe.Inspect)));
            patches.Patch(AccessTools.Method(typeof(Program), "RenderFinalComposite"),
                prefix: new HarmonyMethod(typeof(ScaleProbe), nameof(BeforeComposite)),
                postfix: new HarmonyMethod(typeof(ScaleProbe), nameof(OnComposite)),
                finalizer: new HarmonyMethod(typeof(ScaleProbe), nameof(RestoreViewport)));
            Console.WriteLine($"[KsaDlss] Scene scale enabled: {(Ngx.Requested ? "DLSS Quality" : "50% probe")}");
        }
        catch (Exception error)
        {
            patches.UnpatchAll(patches.Id);
            Console.Error.WriteLine($"[KsaDlss] Could not install scale probe: {error}");
        }
    }

    // Loading draws directly to the backbuffer; it never uses the reduced scene target.
    private static IEnumerable<CodeInstruction> UseLoadingBackbuffer(IEnumerable<CodeInstruction> instructions)
    {
        var sceneExtent = AccessTools.PropertyGetter(typeof(Renderer), nameof(Renderer.Extent));
        var swapchainExtent = AccessTools.PropertyGetter(typeof(Renderer), nameof(Renderer.SwapchainExtent));
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(sceneExtent)) instruction.operand = swapchainExtent;
            yield return instruction;
        }
    }

    private static void UpdateRenderExtent(Renderer __instance)
    {
        if (__instance.ExtentOverride is { } current && !current.Equals(appliedExtent))
            return;
        var size = __instance.SwapchainExtent;
        if (size.Width <= 0 || size.Height <= 0) return;
        appliedExtent = Ngx.Requested ? Ngx.SceneSize(size) : new VkExtent2D(Math.Max(1, size.Width / 2), Math.Max(1, size.Height / 2));
        __instance.ExtentOverride = appliedExtent;
    }

    private static void CheckMaskExtent(ref bool __result)
    {
        if (!__result || appliedExtent is null) return;
        var renderer = Program.GetRenderer();
        // The UI mask uses swapchain pixels. Scene passes index it with scene pixels.
        if (renderer?.ExtentOverride is { } extent && !extent.Equals(renderer.SwapchainExtent))
            __result = false;
    }

    private static void OnRebuild()
    {
        UpdateRenderExtent(Program.GetRenderer());
        CameraMotion.Release();
    }

    private static void BeforeComposite(bool toSwapchain, out int2? __state)
    {
        __state = Program.CompositeViewportSizeOverride;
        if (!toSwapchain || __state.HasValue) return;
        var output = Program.GetRenderer().SwapchainExtent;
        Program.CompositeViewportSizeOverride = new int2(output.Width, output.Height);
    }

    private static void RestoreViewport(int2? __state) => Program.CompositeViewportSizeOverride = __state;

    private static void OnComposite(bool toSwapchain)
    {
        if (!toSwapchain) return;
        var scene = Program.MainViewport.OffscreenTarget.Extent;
        var output = Program.GetRenderer().SwapchainExtent;
        var sizes = ((int)scene.Width, (int)scene.Height, (int)output.Width, (int)output.Height);
        if (sizes == lastReported) return;
        lastReported = sizes;
        Console.WriteLine($"[KsaDlss] Final composite: scene={scene.Width}x{scene.Height}, swapchain={output.Width}x{output.Height}");
    }
}
