using System;
using System.Runtime.InteropServices;
using Brutal.Numerics;
using KSA;

namespace KsaDlss;

internal static class FrameInterpolation
{
    internal static readonly bool Requested = Environment.GetEnvironmentVariable("KSA_DLSS_FG_2X") == "1";
    private static bool wanted = Requested;
    private static bool enabled, prepared, failed;
    private static Camera? previousCamera;
    private static double3 origin, previousPosition;
    private static float4x4 previousVP;
    internal static bool Enabled => enabled;
    internal static void Toggle()
    {
        wanted = !wanted;
        Console.WriteLine($"[KsaDlss] 2x frame generation requested: {wanted}");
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
    [DllImport("KsaFrameGen.dll")] private static extern int KsaFg_Enable(int enable);

    internal static bool Prepare(Camera camera, ViewProjection vp, ViewProjection inverse, float2 jitter, bool reset)
    {
        if (!Requested) return true;
        if (!wanted || failed || camera.Orthographic) return false;
        reset |= previousCamera != camera || !enabled;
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
        if (!enabled && !Check(KsaFg_Enable(1), "enable 2x")) return false;
        enabled = true;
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
        if (enabled && Check(KsaFg_Enable(0), "disable 2x")) enabled = false;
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
