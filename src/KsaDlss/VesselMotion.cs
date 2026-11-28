using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using KSA;
using KSA.Rendering;

namespace KsaDlss;

internal static class VesselMotion
{
    private static readonly VkClearValue[] clearColors = new VkClearValue[2];
    private static PrePassData? mask;
    private static ShaderReference? shader;
    private static ComputePipelineWrapper? pipeline;
    private static readonly List<Vehicle> visible = new();
    private static Dictionary<Vehicle, double4x4> history = new(), next = new();
    private static ulong lastFrame;
    private static bool reported;

    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters { public float4x4 PreviousClip; }

    internal static void Record(CommandBuffer command, RenderImage depth, RenderImage output, Camera camera,
        int slot, bool cameraValid, float4x4 inverseVP, float4x4 previousVP)
    {
        if (!Ngx.Requested) return;
        visible.Clear();
        if (!Program.EditorFlag)
            foreach (var ship in Program.VehiclesInFrame)
                if (ship is not KittenEva && ship.IsLargeEnoughToRender(camera)) visible.Add(ship);
        bool multi = visible.Count > 1;
        if (multi) VesselBatches.Prepare(visible, Program.MainViewport);
        next.Clear();
        foreach (var owner in visible)
        {
            if (!VesselBatches.TryGetPose(owner, out var current)) continue;
            next[owner] = current;
            if (!cameraValid || lastFrame + 1 != Program.FrameNumber ||
                !history.TryGetValue(owner, out var previous) || (multi && !VesselBatches.HasDraws(owner)) ||
                !double4x4.Invert(current, out var inverse)) continue;
            RecordOwner(command, depth, output, slot, inverseVP, previousVP, owner, previous, inverse, multi);
        }
        (history, next) = (next, history);
        lastFrame = Program.FrameNumber;
    }

    private static void RecordOwner(CommandBuffer command, RenderImage depth, RenderImage output,
        int slot, float4x4 inverseVP, float4x4 previousVP, Vehicle owner,
        double4x4 previous, double4x4 inverse, bool multi)
    {
        if (mask == null)
        {
            mask = new PrePassData("KsaDlss.VesselDepth");
            mask.Build();
            var renderer = Program.GetRenderer();
            shader = new ShaderReference { Id = "KsaDlssVesselMotion", LocalPath = "VesselMotion.comp" };
            shader.OnDataLoad(new Mod { DirectoryPath = Path.GetDirectoryName(typeof(VesselMotion).Assembly.Location)! });
            CameraMotion.CompileShader(shader);
            var range = new VkPushConstantRange { StageFlags = VkShaderStageFlags.ComputeBit, Size = ByteSize.Of<Parameters>() };
            pipeline = new ComputePipelineWrapper([output], [depth, mask.DepthTextureForSampling], default, default,
                shader, default, [range], renderer.MaxFramesInFlight, renderer, "KsaDlss.VesselMotion",
                Program.PointClampedSampler, Program.LinearClampedSampler);
            if (!pipeline.IsValid) throw new InvalidOperationException("Vessel motion pipeline creation failed");
        }
        if (mask.DepthTextureForSampling.Width != depth.Width || mask.DepthTextureForSampling.Height != depth.Height) return;
        mask.Target.BeginRendering(command, clearColors, default);
        if (multi) VesselBatches.Draw(command, owner, Program.MainViewport, Program.Instance.ResourceFrameIndex);
        else PartModelRenderer.PrePassData.WriteCommands(command, Program.MainViewport, Program.Instance.ResourceFrameIndex);
        mask.Target.EndRendering(command, ImageBarrierInfo.Presets.ColorAttachmentWrite, ImageBarrierInfo.Presets.DepthSampledReadC);
        var sampled = new ImageBarrierInfo(VkImageLayout.DepthReadOnlyOptimal, VkAccessFlags2.ShaderReadBit, VkPipelineStageFlags2.ComputeShaderBit);
        command.PipelineBarrier2(mask.DepthTextureForSampling, sampled);
        command.PipelineBarrier2(output, ImageBarrierInfo.Presets.StorageReadWriteC);
        var clip = inverseVP * float4x4.Pack(inverse * previous) * previousVP;
        pipeline!.BindPipeline(command, slot, default, default, new Parameters { PreviousClip = clip });
        command.Dispatch((depth.Width + 7) / 8, (depth.Height + 7) / 8, 1);
        if (!reported)
        {
            Console.WriteLine($"[KsaDlss] Vessel motion dispatch {owner.Id} {depth.Width}x{depth.Height}, consecutive poses.");
            reported = true;
        }
    }

    internal static void Release()
    {
        var device = Program.GetRenderer().Device;
        pipeline?.Destroy(device);
        if (shader?.Shader is { } module) device.DestroyShaderModule(module, null);
        mask?.Dispose();
        VesselBatches.Release();
        history.Clear();
        next.Clear();
        visible.Clear();
        pipeline = null;
        shader = null;
        mask = null;
        reported = false;
    }
}
