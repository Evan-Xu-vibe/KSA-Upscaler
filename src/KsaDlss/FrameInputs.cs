using System;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using HarmonyLib;
using KSA;
using KSA.Rendering;
using Render;

namespace KsaDlss;

internal static unsafe class FrameInputs
{
    private enum Kind : uint { Depth, Motion, Hudless }
    private static readonly AccessTools.FieldRef<RenderImage, VkImageUsageFlags> usage =
        AccessTools.FieldRefAccess<RenderImage, VkImageUsageFlags>("_usage");
    private static readonly AccessTools.FieldRef<RenderImage, VkImageCreateFlags> flags =
        AccessTools.FieldRefAccess<RenderImage, VkImageCreateFlags>("_createFlags");
    private static RenderImage?[]? hudless;
    private static bool failed, reported;
    private static bool Enabled => FrameTiming.Recording && !failed && !Ngx.ByPass && !HdrOutput.Active;

    [StructLayout(LayoutKind.Sequential)]
    private struct Image(RenderImage image)
    {
        public nint Handle = image.Image.VkHandle, View = image.ImageView.VkHandle;
        public VkFormat Format = image.Format;
        public int Width = image.Width, Height = image.Height;
        public VkImageLayout Layout = image.GetState().Layout;
        public VkImageUsageFlags Usage = usage(image);
        public VkImageCreateFlags Flags = flags(image);
        public int Levels = image.MipLevels, Layers = image.ArrayLayers;
    }
    [DllImport("KsaFrameGen.dll")] private static extern int KsaFg_Tag(nint command, Kind kind, in Image image);

    private static bool Tag(CommandBuffer command, Kind kind, RenderImage image)
    {
        int result = KsaFg_Tag(command.VkHandle, kind, new Image(image));
        if (result == 0) return true;
        failed = true;
        Console.Error.WriteLine($"[KsaDlss] FG input {kind} failed: Streamline result {result}");
        return false;
    }

    internal static void Capture(CommandBuffer cmd, RenderImage depth, RenderImage motion, bool reset)
    {
        if (!Enabled || !Ngx.PrepareInterpolation(reset)) return;
        if (!Tag(cmd, Kind.Depth, depth) || !Tag(cmd, Kind.Motion, motion)) return;
        var r = Program.GetRenderer();
        var size = r.SwapchainExtent;
        int slot = Program.Instance.ResourceFrameIndex;
        hudless ??= new RenderImage?[r.MaxFramesInFlight];
        var scene = hudless[slot] ??= new RenderImage(new RenderImageCreateInfo {
            Name = $"KsaDlss.Hudless.{slot}", Device = r.Device, Allocator = r.Allocator,
            Width = size.Width, Height = size.Height, Format = r.SwapchainFormat,
            Usage = VkImageUsageFlags.ColorAttachmentBit | VkImageUsageFlags.SampledBit
        });
        cmd.PipelineBarrier2(scene, ImageBarrierInfo.Presets.ColorAttachmentReadWrite);
        var attachment = new VkRenderingAttachmentInfo {
            ImageView = scene.ImageView, ImageLayout = VkImageLayout.ColorAttachmentOptimal,
            LoadOp = VkAttachmentLoadOp.Clear, StoreOp = VkAttachmentStoreOp.Store
        };
        var rendering = new VkRenderingInfo {
            RenderArea = new VkRect2D(size), LayerCount = 1, ColorAttachmentCount = 1, ColorAttachments = &attachment
        };
        cmd.BeginRendering(in rendering);
        try { Ngx.RenderComposite(cmd, slot); }
        finally { cmd.EndRendering(); }
        cmd.PipelineBarrier2(scene, ImageBarrierInfo.Presets.SampledReadC);
        if (!Tag(cmd, Kind.Hudless, scene)) return;
        FrameInterpolation.InputsComplete();
        if (!reported)
        {
            reported = true;
            Console.WriteLine($"[KsaDlss] FG inputs tagged: depth and motion {depth.Width}x{depth.Height}, HUD-less scene {size.Width}x{size.Height} {scene.Format}");
        }
    }

    internal static void Release()
    {
        FrameInterpolation.Disable();
        if (hudless != null) foreach (var image in hudless) image?.Dispose();
        hudless = null;
        reported = false;
    }
}
