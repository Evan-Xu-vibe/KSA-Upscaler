using System;
using HarmonyLib;
using KSA;
using Brutal.Numerics;

namespace KsaDlss;

// Opt-in fixture: move only the rendered Gemini7 assembly alongside the active Rocket.
internal static class VesselPairCheck
{
    internal static readonly bool Enabled = MotionCheck.Enabled && Environment.GetEnvironmentVariable("KSA_DLSS_PAIR_CHECK") == "1";
    private static readonly bool preview = Environment.GetEnvironmentVariable("KSA_DLSS_PAIR_PREVIEW") == "1";
    private static readonly System.Diagnostics.Stopwatch elapsed = new();
    internal static void Install(Harmony patches)
    {
        if (!Enabled && !preview) return;
        patches.Patch(AccessTools.Method(typeof(Vehicle), nameof(Vehicle.IsLargeEnoughToRender)),
            postfix: new HarmonyMethod(typeof(VesselPairCheck), nameof(Visible)));
        patches.Patch(AccessTools.Method(typeof(PartTree), nameof(PartTree.UpdateRenderData)),
            prefix: new HarmonyMethod(typeof(VesselPairCheck), nameof(PositionParts)));
    }

    private static bool IsSecond(Vehicle ship, Camera camera) =>
        ship.Id == "Gemini7" && Program.ControlledVehicle is { Id: "Rocket" } && camera == Program.MainViewport.GetCamera();

    private static void Visible(Vehicle __instance, Camera inCamera, ref bool __result)
    {
        if (IsSecond(__instance, inCamera)) __result = true;
    }
    private static void PositionParts(PartTree __instance, IViewport viewport, ref double4x4 matrixAsmb2Ego)
    {
        if (viewport == Program.MainViewport && __instance.OwningVehicle is { } owner)
            Position(owner, viewport.GetCamera(), ref matrixAsmb2Ego);
    }

    private static void Position(Vehicle __instance, Camera camera, ref double4x4 __result)
    {
        if (!IsSecond(__instance, camera)) return;
        var rocket = Program.ControlledVehicle!.GetMatrixAsmb2Ego(camera);
        float4x4.Invert(camera.MVP.view, out var eyeToWorld);
        float x = 1.5f;
        if (preview)
        {
            elapsed.Start();
            x += 5f * MathF.Sin((float)(elapsed.Elapsed.TotalSeconds * Math.PI / 3));
        }
        var offset = float4.Transform(new float4(x, 0.8f, 1.5f, 0), eyeToWorld);
        __result = rocket * double4x4.CreateTranslation(new double3(offset.X, offset.Y, offset.Z));
    }
}
