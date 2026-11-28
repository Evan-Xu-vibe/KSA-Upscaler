using System;
using System.IO;
using System.Collections.Generic;
using Brutal;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using System.Runtime.InteropServices;
using KSA;
using KSA.Rendering;

namespace KsaDlss;

internal static class VesselMotion
{
    private static readonly VkClearValue[] clearColors = new VkClearValue[2];
    private static readonly bool enabled = Environment.GetEnvironmentVariable("KSA_DLSS_VESSEL_PROBE") == "1";
    private static PrePassData? mask;
    private static ShaderReference? shader;
    private static ComputePipelineWrapper? pipeline;
    private static readonly List<Vehicle> visible = new();
    private static Dictionary<Vehicle, double4x4> history = new(), next = new();
    private static ulong lastFrame;
    [StructLayout(LayoutKind.Sequential)]
    private struct Parameters { public float4x4 PreviousClip; public int CountPixels; }
    private static BufferEx counters;
    private static bool countersAllocated, pendingRead;
    private static bool reported;
    private static int test;
    private static bool pairPending, pairDone;
    private static float4x4 pairInvProjection;
    private static float pairFocal;
    private static BufferEx readback;
    private static int width, height;
    private static double4x4 clipToLocal, localToPrevious, projection;


    internal static void Record(CommandBuffer command, RenderImage depth, RenderImage output, Camera camera,
        int slot, bool cameraValid, float4x4 inverseVP, float4x4 previousVP, bool checkingCamera)
    {
        if (!enabled && !Ngx.Requested) return;
        visible.Clear();
        if (!Program.EditorFlag)
            foreach (var ship in Program.VehiclesInFrame)
                if (ship is not KittenEva && ship.IsLargeEnoughToRender(camera)) visible.Add(ship);
        bool multi = visible.Count > 1;
        if (multi) VesselBatches.Prepare(visible, Program.MainViewport);
        next.Clear();
        int pairPass = 0;
        bool pair = VesselPairCheck.Enabled && !pairDone && visible.Count == 2 && cameraValid && !checkingCamera
            && lastFrame + 1 == Program.FrameNumber && visible.TrueForAll(ship => history.ContainsKey(ship) && VesselBatches.HasDraws(ship));
        foreach (var owner in visible)
        {
            if (!VesselBatches.TryGetPose(owner, out var current)) continue;
            next[owner] = current;
            if (!cameraValid || checkingCamera || lastFrame + 1 != Program.FrameNumber ||
                !history.TryGetValue(owner, out var previous) || (multi && !VesselBatches.HasDraws(owner)) ||
                !double4x4.Invert(current, out var inverse)) continue;
            RecordOwner(command, depth, output, camera, slot, inverseVP, previousVP, owner, current, previous, inverse, multi, pair ? ++pairPass : 0);
        }
        (history, next) = (next, history);
        lastFrame = Program.FrameNumber;
    }

    private static void RecordOwner(CommandBuffer command, RenderImage depth, RenderImage output, Camera camera,
        int slot, float4x4 inverseVP, float4x4 previousVP, Vehicle owner, double4x4 current,
        double4x4 previous, double4x4 inverse, bool multi, int pairPass)
    {
        if (mask == null)
        {
            mask = new PrePassData("KsaDlss.VesselDepth");
            mask.Build();
            var renderer = Program.GetRenderer();
            shader = new ShaderReference { Id = "KsaDlssVesselMotion", LocalPath = "VesselMotion.comp" };
            shader.OnDataLoad(new Mod { DirectoryPath = Path.GetDirectoryName(typeof(VesselMotion).Assembly.Location)! });
            CameraMotion.CompileShader(shader);
            width = output.Width;
            height = output.Height;
            int samples = ((width + 15) / 16) * ((height + 15) / 16);
            if (MotionCheck.Enabled)
                readback = renderer.Allocator.CreateBuffer(new BufferEx.CreateInfo {
                    Name = "KsaDlss vessel test readback", BufferSize = ByteSize.Of(width * height * 4),
                    BufferUsage = VkBufferUsageFlags.TransferDstBit, AllocRequiredProperties = VkMemoryPropertyFlags.HostCoherentBit | VkMemoryPropertyFlags.HostVisibleBit });
            counters = renderer.Allocator.CreateBuffer(new BufferEx.CreateInfo {
                Name = "KsaDlss vessel diagnostics", BufferSize = ByteSize.Of(MotionCheck.Enabled ? 16 + (VesselPairCheck.Enabled ? 48 : 16) * samples : 16), BufferUsage = VkBufferUsageFlags.StorageBufferBit,
                AllocRequiredProperties = VkMemoryPropertyFlags.HostCoherentBit | VkMemoryPropertyFlags.HostVisibleBit });
            countersAllocated = true;
            var memory = counters.Map();
            memory.AsSpan<uint>().Clear();
            memory.Unmap();
            var range = new VkPushConstantRange { StageFlags = VkShaderStageFlags.ComputeBit, Size = ByteSize.Of<Parameters>() };
            pipeline = new ComputePipelineWrapper([output], [depth, mask.DepthTextureForSampling], default, default,
                shader, default, [range], renderer.MaxFramesInFlight, renderer, "KsaDlss.VesselMotion",
                Program.PointClampedSampler, Program.LinearClampedSampler, storageBuffers: [counters.VkBuffer]);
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
        bool count = !multi && MotionCheck.Enabled && test < 3;
        if ((count && test > 0) || pairPass == 2)
        {
            previousVP = camera.MVP.viewProjection;
            previous = (test == 1 ? double4x4.CreateTranslation(new double3(0.1, 0, 0))
                                  : double4x4.CreateRotationY(Math.PI / 180)) * current;
            projection = double4x4.Unpack(previousVP);
            double4x4.Invert(projection, out var unproject);
            clipToLocal = unproject * inverse;
            localToPrevious = previous;
        }
        if (pairPass > 0)
        {
            previousVP = camera.MVP.viewProjection;
            float4x4.Invert(camera.MVP.view, out var eyeToWorld);
            double distance = pairPass == 1 ? 0.1 : -0.1;
            var right = new double3(eyeToWorld.M11, eyeToWorld.M12, eyeToWorld.M13);
            previous = current * double4x4.CreateTranslation(right * distance);
            float4x4.Invert(camera.MVP.projection, out pairInvProjection);
            pairFocal = camera.MVP.projection.M11;
            Console.WriteLine($"[KsaDlss] Pair test {pairPass}: {owner.Id}");
        }
        var clip = inverseVP * float4x4.Pack(inverse * previous) * previousVP;

        pipeline!.BindPipeline(command, slot, default, default, new Parameters { PreviousClip = clip, CountPixels = pairPass > 0 ? 3 + pairPass : count ? test + 1 : 0 });
        pendingRead |= count;
        command.Dispatch((depth.Width + 7) / 8, (depth.Height + 7) / 8, 1);
        if ((count && test > 0) || pairPass == 2)
        {
            command.PipelineBarrier2(output, ImageBarrierInfo.Presets.TransferSrc);
            pairPending |= pairPass == 2;
            command.CopyImageToBuffer(output.Image, VkImageLayout.TransferSrcOptimal, readback.VkBuffer,
                [new VkBufferImageCopy { ImageSubresource = new VkImageSubresourceLayers { AspectMask = VkImageAspectFlags.ColorBit, LayerCount = 1 },
                    ImageExtent = new VkExtent3D(width, height, 1) }]);
        }
        if (!reported)
        {
            Console.WriteLine($"[KsaDlss] Vessel motion dispatch {owner.Id} {depth.Width}x{depth.Height}, consecutive poses.");
            reported = true;
        }
    }

    internal static void ReadAfterSubmit()
    {
        if (pairPending)
        {
            MotionCheck.WaitForSubmission();
            var stats = counters.Map();
            var result = readback.Map();
            var samples = stats.AsSpan<float>()[4..];
            var actual = result.AsSpan<Half>();
            int aCoverage = 0, bCoverage = 0, first = 0, second = 0, overlap = 0, background = 0, errors = 0;
            double maxError = 0;
            int stride = ((width + 15) / 16) * ((height + 15) / 16) * 4;
            for (int y=0; y<height; y+=16)
            for (int x=0; x<width; x+=16)
            {
                int i = 4 * ((y/16)*((width+15)/16) + x/16);
                float a=samples[i+2], b=samples[stride+i+2], scene=samples[2*stride+i];
                if (a>0) aCoverage++; if (b>0) bCoverage++;
                bool frontA=a>0 && a==scene, frontB=b>0 && b==scene;
                double dx=samples[i], dy=samples[i+1];
                if (frontA || frontB)
                {
                    if(frontA) first++; else second++;
                    if(a>0 && b>0 && a!=b) {
                        overlap++;
                        if (Math.Max(a,b)!=scene) errors++;
                    }
                    var ray=float4.Transform(new float4(2*(x+0.5f)/width-1,2*(y+0.5f)/height-1,scene,1),pairInvProjection);
                    dx=(frontB ? -0.1 : 0.1)*pairFocal*ray.W*width/2; dy=0;
                }
                else background++;
                int k=2*(y*width+x);
                double error=Math.Max(Math.Abs((double)actual[k]-dx),Math.Abs((double)actual[k+1]-dy));
                maxError=Math.Max(maxError,error);
                if(!(error <= (frontA || frontB ? 0.03 : 0))) errors++;
            }
            result.Unmap(); stats.Unmap();
            Console.WriteLine($"[KsaDlss] Pair GPU masks={aCoverage}/{bCoverage} first={first} second={second} overlap={overlap} background={background} errors={errors} maxError={maxError:F5}px pass={first>0 && second>0 && overlap>0 && background>0 && errors==0}");
            pairPending=false;pairDone=true;
        }
        if (!pendingRead) return;
        MotionCheck.WaitForSubmission();
        var memory = counters.Map();
        var values = memory.AsSpan<uint>();
        if (test == 0) Console.WriteLine($"[KsaDlss] Vessel mask GPU readback: visible opaque pixels={values[0]}, correction over 0.01 render pixels={values[1]}");
        if (test > 0)
        {
            var samples = memory.AsSpan<float>()[4..]; // std430 vec4 array starts at byte 16
            var pixels = readback.Map();
            var actual = pixels.AsSpan<Half>();
            int hull = 0, background = 0, errors = 0;
            double maxError = 0;
            for (int y = 0; y < height; y += 16)
            for (int x = 0; x < width; x += 16)
            {
                int i = 4 * ((y / 16) * ((width + 15) / 16) + x / 16);
                double dx = samples[i], dy = samples[i + 1];
                if (samples[i + 3] != 0)
                {
                    hull++;
                    double u = (x + 0.5) * 2 / width - 1, v = (y + 0.5) * 2 / height - 1;
                    var local = double4.Transform(new double4(u, v, samples[i + 2], 1), clipToLocal);
                    var prev = double4.Transform(double4.Transform(local, localToPrevious), projection);
                    dx = (prev.X / prev.W - u) * width / 2;
                    dy = (prev.Y / prev.W - v) * height / 2;
                }
                else background++;
                int k = 2 * (y * width + x);
                double error = Math.Max(Math.Abs((double)actual[k] - dx), Math.Abs((double)actual[k + 1] - dy));
                maxError = Math.Max(maxError, error);
                if (!(error <= (samples[i + 3] == 0 ? 0 : 0.03))) errors++;
            }
            pixels.Unmap();
            Console.WriteLine($"[KsaDlss] Vessel {(test == 1 ? "translation" : "rotation")} hull={hull} background={background} maxError={maxError:F6}px errors={errors} pass={errors == 0 && hull > 0 && background > 0}");
        }
        memory.Unmap();
        test++;
        pendingRead = false;
    }

    internal static void Release()
    {
        var device = Program.GetRenderer().Device;
        pipeline?.Destroy(device);
        if (shader?.Shader is { } module) device.DestroyShaderModule(module, null);
        if (countersAllocated) { counters.Dispose(); if (MotionCheck.Enabled) readback.Dispose(); }
        test = 0; pairDone = pairPending = false;
        countersAllocated = false; pendingRead = false;
        mask?.Dispose();
        VesselBatches.Release(); history.Clear(); next.Clear(); visible.Clear();
        pipeline = null; shader = null; mask = null; reported = false;
    }
}
