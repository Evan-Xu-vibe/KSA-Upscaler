using System;
using Brutal.VulkanApi;
using Brutal.Numerics;
using KSA;
using KSA.Rendering;

namespace KsaDlss;

internal static class SceneInputProbe
{
    private static RenderImage? lastColor;
    private static RenderImage? lastDepth;
    private static (int Color, int Depth) generations;

    internal static void Inspect(CommandBuffer commandBuffer, bool toSwapchain, int shaderSlot)
    {
        var viewport = Program.MainViewport;
        if (!toSwapchain || viewport.ShaderSlot != shaderSlot) return;

        var target = viewport.OffscreenTarget;
        var color = target.ColorImage;
        var depth = target.DepthImage;
        if (color is null || depth is null) return;
        if (!Ngx.ByPass) CameraMotion.Record(commandBuffer, viewport.GetCamera(), depth, shaderSlot);
        if (color == lastColor && depth == lastDepth && generations == (color.Generation, depth.Generation)) return;

        lastColor = color;
        lastDepth = depth;
        generations = (color.Generation, depth.Generation);
        var camera = viewport.GetCamera();
        var (width, height) = camera.FramebufferSize;
        bool invertible = float4x4.Invert(camera.MVP.viewProjection, out _);
        Console.WriteLine($"[KsaDlss] Before main AA slot={shaderSlot}: {Describe(color)}; {Describe(depth)}; camera={width}x{height}, invertibleViewProjection={invertible}");
    }

    private static string Describe(RenderImage image) =>
        $"{image.Name}={image.Width}x{image.Height} {image.Format} samples={image.Samples} imageAndViewValid={!image.Image.Equals(default(Brutal.VulkanApi.VkImage)) && !image.ImageView.Equals(default(Brutal.VulkanApi.VkImageView))}";
}
