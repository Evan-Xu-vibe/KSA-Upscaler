using System;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using KSA;
using KSA.Rendering;

namespace KsaDlss;

// Opt-in GPU readback of the center pixel for deterministic camera poses.
internal static class MotionCheck
{
    private static readonly bool enabled = Environment.GetEnvironmentVariable("KSA_DLSS_MOTION_CHECK") == "1";
    private static BufferEx staging;
    private static readonly string[] cases = ["stationary", "yaw +1deg", "translation near", "translation far", "translation sky"];
    private static BufferEx upload;
    private static RenderImage? testDepth;
    private static ComputePipelineWrapper? testPipeline;
    private static bool allocated;
    private static int completed;
    private static bool pending;
    private static float2 expected;

    internal static bool Enabled => enabled;
    internal static bool Active => enabled && completed < cases.Length;

    internal static ComputePipelineWrapper? Prepare(CommandBuffer command, RenderImage output, Camera camera, ref CameraMotion.History history)
    {
        if (!enabled || completed >= cases.Length || pending) return null;
        var renderer = Program.GetRenderer();
        if (!allocated)
        {
            staging = renderer.Allocator.CreateBuffer(new BufferEx.CreateInfo {
                Name = "KsaDlss motion check", BufferSize = ByteSize.Of(4), BufferUsage = VkBufferUsageFlags.TransferDstBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostCoherentBit | VkMemoryPropertyFlags.HostVisibleBit });
            allocated = true;
        }
        var projection = camera.MVP.projection;
        float4x4.Invert(projection, out var inv);
        var rotation = completed == 1 ? float4x4.CreateRotationY(MathF.PI / 180) : float4x4.Identity;
        var transform = rotation;
        float depth = 0.5f;
        if (completed >= 2)
        {
            // Project known view-space distances into this camera's reverse-Z depth convention.
            float distance = completed == 2 ? 10f : 100f;
            var point = float4.Transform(new float4(0, 0, -distance, 1), projection);
            depth = completed == 4 ? 0 : point.Z / point.W;
            if (!(depth >= 0 && depth <= 1)) throw new InvalidOperationException($"Invalid fixture depth {depth}");
            if (testDepth == null)
            {
                testDepth = new RenderImage(new RenderImageCreateInfo {
                    Name = "KsaDlss.MotionCheckDepth", Allocator = renderer.Allocator, Device = renderer.Device,
                    Width = output.Width, Height = output.Height, Format = VkFormat.D32SFloat,
                    Usage = VkImageUsageFlags.SampledBit | VkImageUsageFlags.TransferDstBit | VkImageUsageFlags.DepthStencilAttachmentBit });
                upload = renderer.Allocator.CreateBuffer(new BufferEx.CreateInfo {
                    Name = "KsaDlss motion depth upload", BufferSize = ByteSize.Of(4), BufferUsage = VkBufferUsageFlags.TransferSrcBit,
                    AllocRequiredProperties = VkMemoryPropertyFlags.HostCoherentBit | VkMemoryPropertyFlags.HostVisibleBit });
                testPipeline = CameraMotion.CreatePipeline(testDepth);
            }
            var mapped = upload.Map();
            mapped.AsSpan<float>()[0] = depth;
            mapped.Unmap();
            command.PipelineBarrier2(testDepth, ImageBarrierInfo.Presets.TransferDst);
            command.CopyBufferToImage(upload.VkBuffer, testDepth.Image, VkImageLayout.TransferDstOptimal, [Center(output, VkImageAspectFlags.DepthBit)]);
            command.PipelineBarrier2(testDepth, new ImageBarrierInfo(VkImageLayout.DepthReadOnlyOptimal, VkAccessFlags2.ShaderReadBit, VkPipelineStageFlags2.ComputeShaderBit));
            transform = float4x4.CreateTranslation(new float3(0.1f, 0, 0));
        }
        history.Surface = inv * transform * projection;
        history.Sky = inv * rotation * projection;
        // Reference projects the pixel's view-space ray with separate transforms on the CPU.
        var u = 2f * ((output.Width / 2) + 0.5f) / output.Width - 1f;
        var v = 2f * ((output.Height / 2) + 0.5f) / output.Height - 1f;
        var ray = float4.Transform(new float4(u, v, depth, 1), inv);
        var projected = float4.Transform(float4.Transform(ray, completed == 4 ? rotation : transform), projection);
        expected = new float2((projected.X / projected.W - u) * output.Width / 2, (projected.Y / projected.W - v) * output.Height / 2);
        return testPipeline;
    }

    internal static void CopySample(CommandBuffer command, RenderImage output)
    {
        if (!enabled || completed >= cases.Length || pending) return;
        command.PipelineBarrier2(output, ImageBarrierInfo.Presets.TransferSrc);
        command.CopyImageToBuffer(output.Image, VkImageLayout.TransferSrcOptimal, staging.VkBuffer, [Center(output, VkImageAspectFlags.ColorBit)]);
        pending = true;
    }

    private static VkBufferImageCopy Center(RenderImage output, VkImageAspectFlags aspect) => new() {
            ImageSubresource = new VkImageSubresourceLayers { AspectMask = aspect, LayerCount = 1 },
            ImageOffset = new VkOffset3D { X = output.Width / 2, Y = output.Height / 2 }, ImageExtent = new VkExtent3D(1, 1, 1) };

    // PostRender submits this fence before invoking the readback callbacks.
    internal static void WaitForSubmission()
    {
        var renderer = Program.GetRenderer();
        var sync = HarmonyLib.AccessTools.Property(typeof(Core.Renderer), "SyncObjects").GetValue(renderer)!;
        var fence = (VkFence)HarmonyLib.AccessTools.Field(sync.GetType(), "Fence").GetValue(sync)!;
        renderer.Device.WaitForFences([fence], true, -1);
    }

    internal static void ReadAfterSubmit()
    {
        VesselMotion.ReadAfterSubmit();
        if (!pending) return;
        // PostRender has submitted the frame and its semaphore dependencies.
        WaitForSubmission();
        var memory = staging.Map();
        var bytes = memory.AsSpan<byte>();
        float x = (float)BitConverter.ToHalf(bytes), y = (float)BitConverter.ToHalf(bytes[2..]);
        memory.Unmap();
        var name = cases[completed];
        bool pass = Math.Abs(x - expected.X) < 0.03f && Math.Abs(y - expected.Y) < 0.03f;
        Console.WriteLine($"[KsaDlss] GPU motion check {name}: measured=({x:F4},{y:F4}) expected=({expected.X:F4},{expected.Y:F4}) px pass={pass}");
        completed++;
        pending = false;
    }

    internal static void Release()
    {
        testPipeline?.Destroy(Program.GetRenderer().Device);
        testPipeline = null;
        if (testDepth != null) { upload.Dispose(); testDepth.Dispose(); testDepth = null; }
        if (allocated) staging.Dispose();
        allocated = false;
        completed = 0;
        pending = false;
    }
}
