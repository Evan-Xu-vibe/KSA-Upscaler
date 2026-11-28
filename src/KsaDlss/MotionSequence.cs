using System;
using System.IO;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using HarmonyLib;
using KSA;

namespace KsaDlss;

// Optional frame-locked comparison. Only rendered poses are changed.
internal static class MotionSequence
{
    private static readonly string? directory = Environment.GetEnvironmentVariable("KSA_DLSS_SEQUENCE_DIR");
    private const int Warmup = 32, Frames = 112;
    private static int pass, frame;
    private static string? runDirectory;
    private static int index => frame - Warmup;
    internal static bool Running => pass is 1 or 2 or 3;
    internal static bool CutReset => pass == 3 && index == 64;
    internal static ulong JitterPhase => (ulong)(frame % 32 + 1);
    internal static float Pitch => index >= 64 ? 3f * MathF.PI / 180 : 0;
    internal static float Yaw => MathF.PI / 180 * (index < 64 ?
        -1.5f * MathF.Sin(MathF.PI * Math.Clamp(index, 0, 40) / 40) : -6f);
    private static BufferEx staging;
    private static bool allocated, pending;
    private static int bytes, width, height;
    private static FileStream? file;

    internal static void Install(Harmony harmony)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;
        runDirectory = Path.Combine(directory, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        Directory.CreateDirectory(runDirectory);
        Console.WriteLine($"[KsaDlss] Sequence directory {runDirectory}");
        harmony.Patch(AccessTools.Method(typeof(ScreenshotCapture),"OnRenderGameSwapchainGrab"),
            postfix:new HarmonyMethod(typeof(MotionSequence),nameof(Copy)));
        harmony.Patch(AccessTools.Method(typeof(Vehicle),"GetMatrixAsmb2Ego",[typeof(Camera)]),
            postfix:new HarmonyMethod(typeof(MotionSequence),nameof(TranslateShip)));
    }

    private static void TranslateShip(Vehicle __instance, Camera camera, ref double4x4 __result)
    {
        if (!Running || __instance != Program.ControlledVehicle || camera != Program.MainViewport.GetCamera()) return;
        double displacement = 0.8 * Math.Sin(Math.PI * Math.Clamp(index - 20, 0, 40) / 40);
        if (displacement == 0) return;
        float4x4.Invert(camera.MVP.view, out var viewToWorld);
        var offset = new double3(viewToWorld.M11, viewToWorld.M12, viewToWorld.M13) * displacement;
        __result *= double4x4.CreateTranslation(offset);
    }

    private static void Copy(CommandBuffer commandBuffer,VkImage swapchainImage)
    {
        if (!Running || index < 0) return;
        var renderer = Program.GetRenderer();
        if (!allocated)
        {
            var size = renderer.SwapchainExtent;
            width = size.Width / 4; height = size.Height / 4;
            bytes = checked(width * height * 4);
            var format = renderer.SwapchainFormat;
            if (format != VkFormat.B8G8R8A8SRGB && format != VkFormat.B8G8R8A8UNorm &&
                format != VkFormat.R8G8B8A8SRGB && format != VkFormat.R8G8B8A8UNorm)
            {
                Console.Error.WriteLine($"[KsaDlss] Sequence needs SDR RGBA8 or BGRA8; got {format}.");
                Finish(); return;
            }
            staging = renderer.Allocator.CreateBuffer(new BufferEx.CreateInfo {
                Name="KsaDlss sequence readback", BufferSize=ByteSize.Of(bytes), BufferUsage=VkBufferUsageFlags.TransferDstBit,
                AllocRequiredProperties=VkMemoryPropertyFlags.HostVisibleBit|VkMemoryPropertyFlags.HostCoherentBit });
            allocated=true;
            Console.WriteLine($"[KsaDlss] Sequence crop {width}x{height} {format} in {size.Width}x{size.Height}, cut=64");
        }
        var barrier = new VkImageMemoryBarrier {
            Image=swapchainImage, SubresourceRange=new VkImageSubresourceRange { AspectMask=VkImageAspectFlags.ColorBit, LevelCount=1,LayerCount=1 },
            SrcQueueFamilyIndex=-1,DstQueueFamilyIndex=-1,
            OldLayout=VkImageLayout.PresentSrcKHR, NewLayout=VkImageLayout.TransferSrcOptimal,
            SrcAccessMask=VkAccessFlags.ColorAttachmentWriteBit,DstAccessMask=VkAccessFlags.TransferReadBit };
        commandBuffer.PipelineBarrier(VkPipelineStageFlags.AllCommandsBit,VkPipelineStageFlags.TransferBit,0,default,default,[barrier]);
        commandBuffer.CopyImageToBuffer(swapchainImage,VkImageLayout.TransferSrcOptimal,staging.VkBuffer,[new VkBufferImageCopy {
            ImageOffset=new VkOffset3D { X=renderer.SwapchainExtent.Width*61/100,Y=renderer.SwapchainExtent.Height*39/100 },
            ImageExtent=new VkExtent3D(width,height,1),ImageSubresource=new VkImageSubresourceLayers { AspectMask=VkImageAspectFlags.ColorBit,LayerCount=1 } }]);
        barrier.OldLayout=VkImageLayout.TransferSrcOptimal;barrier.NewLayout=VkImageLayout.PresentSrcKHR;
        barrier.SrcAccessMask=VkAccessFlags.TransferReadBit;barrier.DstAccessMask=0;
        commandBuffer.PipelineBarrier(VkPipelineStageFlags.TransferBit,VkPipelineStageFlags.BottomOfPipeBit,0,default,default,[barrier]);
        pending=true;
    }

    internal static bool Advance()
    {
        if (string.IsNullOrWhiteSpace(directory) || pass==4) return false;
        if (pass==0) { Start(1);return true; }
        if (pending)
        {
            Program.GetRenderer().Device.WaitIdle();
            var mapped=staging.Map();
            try { file!.Write(mapped.AsSpan<byte>()[..bytes]); }
            finally { mapped.Unmap(); }
            pending=false;
        }
        if (++frame == Warmup+Frames) {
            file!.Dispose();file=null;
            Console.WriteLine($"[KsaDlss] Sequence pass {pass} complete: {Frames} frames");
            if(pass<3) Start(pass+1);
            else Finish();
        }
        return true;
    }

    private static void Start(int next)
    {
        pass=next; frame=0;
        Ngx.Switch(pass==1);
        file=new FileStream(Path.Combine(runDirectory!,pass switch {1 => "game.raw", 2 => "dlss.raw", _ => "reset.raw"}),FileMode.CreateNew,FileAccess.Write);
    }

    private static void Finish()
    {
        Release();
        pass=4;
        Ngx.Switch(false);
    }

    internal static void Release()
    {
        file?.Dispose();file=null;
        if(allocated) staging.Dispose();
        allocated=false; pending=false;
        if(Running) pass=4;
    }
}
