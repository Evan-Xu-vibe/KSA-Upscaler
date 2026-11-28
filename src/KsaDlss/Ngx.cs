using System;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Brutal;
using Brutal.GlfwApi;
using Brutal.Numerics;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Core;
using HarmonyLib;
using KSA;
using KSA.Rendering;
using Render;
using RenderCore;

namespace KsaDlss;

internal static class Ngx
{
    internal static readonly bool Requested = Environment.GetEnvironmentVariable("KSA_DLSS_NGX") == "1";
    private const string Lib = "KsaDlssNative.dll";
    private static readonly string directory = Path.GetDirectoryName(typeof(Ngx).Assembly.Location)!;
    private static readonly string cache = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KsaDlss", "NGX");
    // Values match NVSDK_NGX_PerfQuality_Value.
    internal enum QualityMode { Performance = 0, Balanced = 1, Quality = 2 }
    internal static QualityMode Mode { get; private set; } = QualityMode.Quality;
    private static bool changeMode;
    private static (int Width, int Height, VkExtent2D Input)? recommended;

    internal static VkExtent2D SceneSize(VkExtent2D outputSize)
    {
        if (recommended is { } cached && cached.Width == outputSize.Width && cached.Height == outputSize.Height)
            return cached.Input;
        if (opened && KsaDlss_Recommend(Mode, outputSize.Width, outputSize.Height, out int w, out int h) == 1)
            return new VkExtent2D(w, h);
        double ratio = Mode switch { QualityMode.Quality => 2.0 / 3, QualityMode.Balanced => 0.58, _ => 0.5 };
        return new VkExtent2D(Math.Max(1, (int)Math.Round(outputSize.Width * ratio)), Math.Max(1, (int)Math.Round(outputSize.Height * ratio)));
    }

    private static bool failed, opened, ready;
    private static RenderImage? output;
    private static ScreenspaceRenderer? composite;
    private static float2 jitter;
    private static Camera? jitterCamera;
    private static ViewProjection original, originalInv;
    private static readonly AccessTools.FieldRef<Camera,ViewProjection> vp = AccessTools.FieldRefAccess<Camera,ViewProjection>("_vp");
    private static readonly AccessTools.FieldRef<Camera,ViewProjection> inv = AccessTools.FieldRefAccess<Camera,ViewProjection>("_vpInv");
    private static readonly Func<Program,IViewport,IRenderPassInfo> target = AccessTools.MethodDelegate<Func<Program,IViewport,IRenderPassInfo>>(AccessTools.Method(typeof(Program),"GetCompositeTarget"));
    private static readonly Func<Program,bool,CompositeOutput,CompositeData> data = AccessTools.MethodDelegate<Func<Program,bool,CompositeOutput,CompositeData>>(AccessTools.Method(typeof(Program),"GetCompositeData"));

    [StructLayout(LayoutKind.Sequential)]
    private struct Image(RenderImage image)
    {
        public nint Handle = image.Image.VkHandle, View = image.ImageView.VkHandle;
        public VkFormat Format = image.Format;
        public int Width = image.Width, Height = image.Height;
    }
    [DllImport(Lib, ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern uint KsaDlss_Extensions(nint instance,nint gpu,string path,string cache,out uint count,out nint properties);
    [DllImport(Lib, ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern uint KsaDlss_Open(nint instance,nint gpu,nint device,string path,string cache,int width,int height,QualityMode mode,out uint rw,out uint rh);
    [DllImport(Lib, ExactSpelling=true)] private static extern uint KsaDlss_Recommend(QualityMode mode,int width,int height,out int rw,out int rh);
    [DllImport(Lib, ExactSpelling=true)] private static extern uint KsaDlss_Evaluate(nint command,[In] Image[] images,int reset,float jitterX,float jitterY);
    [DllImport(Lib, ExactSpelling=true)] private static extern void KsaDlss_Close();
    [DllImport(Lib, ExactSpelling=true)] private static extern void KsaDlss_ResetFeature();
    internal static void Shutdown()
    {
        CameraMotion.Release();
        if (Requested) KsaDlss_Close();
    }

    internal static bool ByPass { get; private set; }
    private static bool resetHistory, keyDown;
    private static readonly bool benchmark = Environment.GetEnvironmentVariable("KSA_DLSS_COMPARE") == "1";
    private static int benchmarkPhase, frameInPhase, lastGpuSlot = -1;
    private static readonly List<double> gpuTimes = new();
    private static bool profilerWasActive;
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window,out uint process);
    internal static void Switch(bool bypass)
    {
        ByPass=bypass; resetHistory=true; jitter=default;
        Console.WriteLine($"[KsaDlss] Display mode: {(ByPass ? "game scaling" : $"DLSS {Mode} M")}");
    }
    private static bool QualityKey(GlfwKey key, GlfwKeyAction action)
    {
        if (ready && FrameInterpolation.Requested && key == GlfwKey.F10)
        {
            if (action == GlfwKeyAction.Press) FrameInterpolation.Toggle();
            return false;
        }
        if (!ready || key != GlfwKey.F9) return true;
        if (action == GlfwKeyAction.Press) changeMode = true;
        return false;
    }

    private static void CycleQuality()
    {
        changeMode = false;
        var next = Mode switch { QualityMode.Quality => QualityMode.Balanced, QualityMode.Balanced => QualityMode.Performance, _ => QualityMode.Quality };
        var size = Program.GetRenderer().SwapchainExtent;
        uint result = KsaDlss_Recommend(next, size.Width, size.Height, out int w, out int h);
        if (result != 1 || w <= 0 || h <= 0)
        {
            Console.Error.WriteLine($"[KsaDlss] Cannot switch to {next}: NGX recommendation 0x{result:X8}, {w}x{h}");
            return;
        }
        recommended = (size.Width, size.Height, new VkExtent2D(w, h));
        Mode = next;
        Switch(false);
        Program.Instance.RebuildRenderer(skipSwapchain: true);
    }

    private static void AfterFrame()
    {
        RestoreCamera();
        if (!ready) return;
        if (changeMode) { CycleQuality(); return; }
        if (MotionSequence.Advance()) return;
        if (!benchmark || benchmarkPhase >= 5)
        {
            GetWindowThreadProcessId(GetForegroundWindow(),out var process);
            bool down=process==Environment.ProcessId && GetAsyncKeyState(0x77)<0;
            if(down && !keyDown) Switch(!ByPass);
            keyDown=down;
            return;
        }
        if (benchmarkPhase==0) {
            profilerWasActive=Profiler.Gpu.IsActive;
            Profiler.Gpu.IsActive=true; Switch(true); benchmarkPhase=1; return;
        }
        frameInPhase++;
        var gpu=Profiler.Gpu;
        gpu.Resolve();
        int slot=gpu.LastCompleteFrameIndex;
        if(frameInPhase>40 && slot>=0 && slot!=lastGpuSlot) {
            var frame=gpu.Frames[slot];
            if(frame.IsValid && frame.AsSpan().Length!=0)
                gpuTimes.Add(frame.AsSpan()[0].Ticks * 1000.0 / Stopwatch.Frequency);
        }
        lastGpuSlot=slot;
        if(frameInPhase==160)
        {
            gpuTimes.Sort();
            double median=gpuTimes.Count==0 ? double.NaN : gpuTimes[gpuTimes.Count/2];
            Console.WriteLine($"[KsaDlss] A/B {(benchmarkPhase>=3?"pan":"static")} {(ByPass?"game":"DLSS")} median GPU frame={median:F3} ms n={gpuTimes.Count}");
            AccessTools.Method(typeof(Program),"Screenshot").Invoke(null,[1,"ui"]);
        }
        if(frameInPhase<165) return;
        if(benchmarkPhase<4) Switch(benchmarkPhase==2);
        else { gpu.IsActive=profilerWasActive; Console.WriteLine("[KsaDlss] A/B complete."); }
        benchmarkPhase++;frameInPhase=0;gpuTimes.Clear();
    }

    internal static void Install()
    {
        var h = new Harmony("KsaDlss.NGX");
        try
        {
            Directory.CreateDirectory(cache);
            MotionSequence.Install(h);
            void Patch(Type type,string method,string patch,bool prefix=false) {
                var m = new HarmonyMethod(typeof(Ngx), patch);
                h.Patch(AccessTools.Method(type,method),prefix:prefix ? m : null,postfix:prefix ? null : m);
            }
            Patch(typeof(KSADeviceContextEx),"AddGlfwRequiredExtensions",nameof(InstanceExtensions));
            Patch(typeof(HdrOutput),"AddDeviceExtensions",nameof(DeviceExtensions));
            Patch(typeof(Program),"UpdateShaderData",nameof(Jitter),true);
            Patch(typeof(Program),"OnKey",nameof(QualityKey),true);
            Patch(typeof(Program),"PostRender",nameof(AfterFrame));
            Patch(typeof(Program),"RenderFinalComposite",nameof(Present),true);
        }
        catch(Exception e) { failed=true; h.UnpatchAll(h.Id); Console.Error.WriteLine($"[KsaDlss] NGX setup: {e}"); }
    }
    private static void InstanceExtensions(HashSet<string> __0) => Extensions(null,__0);
    private static void DeviceExtensions(PhysicalDevice __0, HashSet<string> __1)
    {
        FrameGeneration.Probe(__0.Instance.VkHandle, __0.VkHandle);
        Extensions(__0,__1);
    }
    private static void Extensions(PhysicalDevice? gpu,HashSet<string> names)
    {
        if (failed) return;
        uint r=KsaDlss_Extensions(gpu?.Instance.VkHandle ?? 0,gpu?.VkHandle ?? 0,directory,cache,out var count,out var ptr);
        var add=new List<string>();
        for(int i=0;r==1 && i<count;i++) {
            string name=Marshal.PtrToStringAnsi(ptr+i*260)!;
            if(gpu!=null && !gpu.SupportsExtension(name)) { failed=true; Console.Error.WriteLine($"[KsaDlss] Missing {name}");return; }
            add.Add(name);
        }
        if(r!=1) { Fail("extensions",r);return; }
        names.UnionWith(add);
        Console.WriteLine($"[KsaDlss] NGX {(gpu==null?"instance":"device")} extensions: {string.Join(", ",add)}");
    }
    private static void Fail(string stage,uint result) { failed=true; ready=false; Console.Error.WriteLine($"[KsaDlss] NGX {stage} failed 0x{result:X8}"); }
    private static float Halton(ulong n, uint b) { float v=0,f=1; while(n!=0){f/=b; v+=f*(n%b); n/=b;}return v; }
    private static void Jitter(IViewport viewport)
    {
        bool pan = MotionSequence.Running || (benchmark && benchmarkPhase is 3 or 4);
        if(!ready || (ByPass && !pan) || viewport!=Program.MainViewport || jitterCamera!=null) return;
        var camera=viewport.GetCamera();
        var (w,h)=camera.FramebufferSize;
        jitterCamera=camera; original=vp(camera); originalInv=inv(camera);
        ulong n=MotionSequence.Running ? MotionSequence.JitterPhase : Program.FrameNumber%32+1;
        jitter=ByPass ? default : new float2(Halton(n,2)-0.5f,Halton(n,3)-0.5f);
        ref var m=ref vp(camera); ref var mi=ref inv(camera);
        if (pan)
        {
            // Both comparison phases follow the same camera-only yaw in rendered frames.
            float angle = 2f * MathF.PI / 180f * MathF.Sin(2 * MathF.PI * frameInPhase / 80);
            m.view *= float4x4.CreateRotationY(MotionSequence.Running ? MotionSequence.Yaw : angle);
            if (MotionSequence.Running) m.view *= float4x4.CreateRotationX(MotionSequence.Pitch);
            float4x4.Invert(m.view, out mi.view);
        }
        var shift=float4x4.CreateTranslation(new float3(2*jitter.X/w,2*jitter.Y/h,0));
        m.projection*=shift; m.viewProjection=m.view*m.projection;
        float4x4.Invert(m.projection,out mi.projection); float4x4.Invert(m.viewProjection,out mi.viewProjection);
    }
    private static void RestoreCamera()
    {
        if(jitterCamera==null)return;
        vp(jitterCamera)=original; inv(jitterCamera)=originalInv; jitterCamera=null;
    }
    internal static void Record(CommandBuffer cmd,RenderImage depth,RenderImage motion,bool reset)
    {
        if(!Requested || failed || MotionCheck.Active) return;
        var r=Program.GetRenderer();
        var size=r.SwapchainExtent;
        if(!opened) {
            uint result=KsaDlss_Open(r.Instance.VkHandle,r.PhysicalDevice.VkHandle,r.Device.VkHandle,directory,cache,size.Width,size.Height,Mode,out var w,out var h);
            opened=true;
            if(result!=1){Fail("initialize/capabilities",result);return;}
            Console.WriteLine($"[KsaDlss] NGX {Mode} recommended {w}x{h} -> {size.Width}x{size.Height}");
            output=new RenderImage(new RenderImageCreateInfo {Name="KsaDlss.NGX",Device=r.Device,Allocator=r.Allocator,
                Width=size.Width,Height=size.Height,Format=VkFormat.R16G16B16A16SFloat,Usage=VkImageUsageFlags.StorageBit|VkImageUsageFlags.SampledBit|VkImageUsageFlags.TransferSrcBit});
            var range=new VkPushConstantRange {StageFlags=VkShaderStageFlags.FragmentBit,Size=ByteSize.Of<CompositeData>()};
            composite=new ScreenspaceRenderer(r,target(Program.Instance,Program.MainViewport),
                [ModLibrary.Get<ShaderReference>("ScreenspaceVert"),ModLibrary.Get<ShaderReference>("CompositeFrag")],1,0,r.MaxFramesInFlight,
                Program.PointClampedSampler,Presets.BlendState.BlendColorAlpha,[range]);
            composite.AddImage(output.ImageView,VkImageLayout.ShaderReadOnlyOptimal); composite.Build();
        }
        var color=Program.MainViewport.OffscreenTarget.ColorImage!;
        var c=color.GetState(); var d=depth.GetState();
        var read=ImageBarrierInfo.Presets.SampledReadC;
        cmd.PipelineBarrier2(color,read);cmd.PipelineBarrier2(depth,read);cmd.PipelineBarrier2(motion,read);
        cmd.PipelineBarrier2(output!,ImageBarrierInfo.Presets.StorageWriteC);
        uint eval=KsaDlss_Evaluate(cmd.VkHandle,[new(color),new(depth),new(motion),new(output!)],(reset || resetHistory || MotionSequence.CutReset)?1:0,jitter.X,jitter.Y);
        cmd.PipelineBarrier2(output!,ImageBarrierInfo.Presets.SampledReadF);
        if (eval == 1 && FramePresentation.Active) FrameInputs.Capture(cmd, depth, motion, reset || resetHistory);
        cmd.PipelineBarrier2(color,c);cmd.PipelineBarrier2(depth,d);cmd.PipelineBarrier2(motion,ImageBarrierInfo.Presets.StorageReadC);
        if(eval!=1){Fail("evaluate",eval);return;}
        if(!ready)Console.WriteLine("[KsaDlss] NGX evaluated, routing full-resolution scene into game tonemapper.");
        ready=true; resetHistory=false;
    }
    private static bool Present(CommandBuffer commandBuffer,int shaderSlot,int frameIndex,bool toSwapchain)
    {
        if(!ready || ByPass || !toSwapchain || shaderSlot!=Program.MainViewport.ShaderSlot)return true;
        RenderComposite(commandBuffer,frameIndex);
        return false;
    }
    internal static bool PrepareInterpolation(bool reset)
    {
        var camera = Program.MainViewport.GetCamera();
        return FrameInterpolation.Prepare(camera, camera == jitterCamera ? original : camera.MVP,
            camera == jitterCamera ? originalInv : camera.VPInv, jitter, reset);
    }
    internal static void RenderComposite(CommandBuffer commandBuffer, int frameIndex)
    {
        var old=Program.CompositeViewportSizeOverride; var size=Program.GetRenderer().SwapchainExtent;
        try {
            Program.CompositeViewportSizeOverride=new int2(size.Width,size.Height);
            composite!.Render(commandBuffer,frameIndex,data(Program.Instance,true,CompositeOutput.HdrLinear));
        } finally { Program.CompositeViewportSizeOverride=old; }
    }
    internal static void Release() {
        FrameInputs.Release();
        MotionSequence.Release();
        RestoreCamera();ready=false;jitter=default;
        if(opened) KsaDlss_ResetFeature();
        opened=false;composite?.Dispose();output?.Dispose();composite=null;output=null;
    }
}
