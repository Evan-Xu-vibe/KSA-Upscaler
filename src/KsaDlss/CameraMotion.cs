using System;
using System.IO;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using KSA;
using KSA.Rendering;

namespace KsaDlss;

internal static class CameraMotion
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct History { public float4x4 Surface, Sky; }
    private static ComputePipelineWrapper? pipeline;
    private static RenderImage? output, source;
    private static ShaderReference? shader;
    internal static readonly Action<ShaderReference> CompileShader = HarmonyLib.AccessTools.MethodDelegate<Action<ShaderReference>>(
        HarmonyLib.AccessTools.DeclaredMethod(typeof(ShaderReference), "DoLoad", Type.EmptyTypes));
    private static int generation;
    private static bool failed;
    private static Camera? previousCamera;
    private static float4x4 previousVP;
    private static double3 previousPosition;

    internal static void Record(CommandBuffer command, Camera camera, RenderImage depth, int slot)
    {
        if (failed) return;
        try
        {
            if (source != depth || generation != depth.Generation) Build(depth);
            var vp = camera.MVP.viewProjection;
            var position = camera.PositionEcl;
            bool valid = float4x4.Invert(vp, out var inverse);
            History history = default;
            if (valid && previousCamera == camera)
            {
                // Render coordinates are camera-relative. Subtract origins before narrowing to float.
                var delta = float3.Pack(position - previousPosition);
                history.Surface = inverse * float4x4.CreateTranslation(delta) * previousVP;
                history.Sky = inverse * previousVP;
            }
            var lastVP = previousVP;
            bool consecutiveCamera = valid && previousCamera == camera;
            previousVP = vp;
            previousPosition = position;
            previousCamera = valid ? camera : null;
            var activePipeline = MotionCheck.Prepare(command, output!, camera, ref history) ?? pipeline!;
            var oldState = depth.GetState();
            command.PipelineBarrier2(depth, new ImageBarrierInfo(depth.HasStencil ? VkImageLayout.DepthStencilReadOnlyOptimal : VkImageLayout.DepthReadOnlyOptimal, VkAccessFlags2.ShaderReadBit, VkPipelineStageFlags2.ComputeShaderBit));
            command.PipelineBarrier2(output!, ImageBarrierInfo.Presets.StorageWriteC);
            activePipeline.BindPipeline(command, slot, default, default, history);
            command.Dispatch((depth.Width + 7) / 8, (depth.Height + 7) / 8, 1);
            VesselMotion.Record(command, depth, output!, camera, slot, consecutiveCamera, inverse, lastVP, MotionCheck.Active);
            MotionCheck.CopySample(command, output!);
            command.PipelineBarrier2(output!, ImageBarrierInfo.Presets.StorageReadC);
            command.PipelineBarrier2(depth, oldState);
            Ngx.Record(command, depth, output!, !consecutiveCamera || MotionCheck.Active);
        }
        catch (Exception e) { failed = true; Console.Error.WriteLine($"[KsaDlss] Camera motion disabled: {e}"); }
    }

    private static void Build(RenderImage depth)
    {
        Release();
        var renderer = Program.GetRenderer();
        shader = new ShaderReference { Id = "KsaDlssCameraMotion", LocalPath = "CameraMotion.comp" };
        shader.OnDataLoad(new Mod { DirectoryPath = Path.GetDirectoryName(typeof(CameraMotion).Assembly.Location)! });
        // FileReference.Load renders a loading screen, which would submit the active frame twice here.
        CompileShader(shader);
        output = new RenderImage(new RenderImageCreateInfo {
            Name = "KsaDlss.CameraMotion", Allocator = renderer.Allocator, Device = renderer.Device,
            Width = depth.Width, Height = depth.Height, Format = VkFormat.R16G16SFloat,
            Usage = VkImageUsageFlags.StorageBit | VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferSrcBit
        });
        pipeline = CreatePipeline(depth);
        source = depth;
        generation = depth.Generation;
        Console.WriteLine($"[KsaDlss] Camera motion target {depth.Width}x{depth.Height} RG16F, previous minus current in render pixels.");
    }

    internal static ComputePipelineWrapper CreatePipeline(RenderImage depth)
    {
        var renderer = Program.GetRenderer();
        var range = new VkPushConstantRange { StageFlags = VkShaderStageFlags.ComputeBit, Size = ByteSize.Of<History>() };
        var result = new ComputePipelineWrapper([output!], [depth], default, default, shader!, default, [range], renderer.MaxFramesInFlight, renderer, "KsaDlss.CameraMotion", Program.PointClampedSampler, Program.LinearClampedSampler);
        if (!result.IsValid) throw new InvalidOperationException("Motion compute pipeline creation failed");
        return result;
    }

    internal static void Release()
    {
        if (shader == null && output == null && pipeline == null) return;
        var device = Program.GetRenderer().Device;
        device.WaitIdle();
        Ngx.Release();
        VesselMotion.Release();
        MotionCheck.Release();
        pipeline?.Destroy(device);
        output?.Dispose();
        if (shader?.Shader is { } module) device.DestroyShaderModule(module, null);
        shader = null; output = null; pipeline = null; source = null; previousCamera = null;
    }
}
