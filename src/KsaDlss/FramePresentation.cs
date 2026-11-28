using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.InteropServices;
using Brutal.VulkanApi;
using HarmonyLib;
using Core;
using Brutal.GlfwApi;

namespace KsaDlss;

// The renderer resolves Vulkan commands once, when it constructs each dispatch table.
internal static unsafe class FramePresentation
{
    private static nint interposer;
    private static VkGetInstanceProcAddr instanceLoader;
    private static VkGetDeviceProcAddr deviceLoader;

    internal static bool Active { get; private set; }

    [DllImport("KsaFrameGen.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int KsaFg_Start(string directory);
    [DllImport("KsaFrameGen.dll")] private static extern int KsaFg_Stop();
    [DllImport("KsaFrameGen.dll")] private static extern int KsaFg_Report(int reportMode, out uint status);
    [DllImport("sl.interposer.dll", ExactSpelling = true)]
    private static extern VkResult vkCreateInstance(VkInstanceCreateInfo* info, VkAllocationCallbacks* allocator, VkInstance* result);

    internal static void Install()
    {
        var patches = new Harmony("KsaDlss.Streamline.Dispatch");
        try
        {
            string directory = Path.Combine(Path.GetDirectoryName(typeof(FramePresentation).Assembly.Location)!, "framegen");
            interposer = NativeLibrary.Load(Path.Combine(directory, "sl.interposer.dll"));
            instanceLoader = new((delegate* unmanaged[Cdecl]<VkInstance, byte*, PfnVkVoidFunction>)NativeLibrary.GetExport(interposer, "vkGetInstanceProcAddr"));
            deviceLoader = new((delegate* unmanaged[Cdecl]<VkDevice, byte*, PfnVkVoidFunction>)NativeLibrary.GetExport(interposer, "vkGetDeviceProcAddr"));
            var patch = new HarmonyMethod(typeof(FramePresentation), nameof(ReplaceDispatch));
            patches.Patch(AccessTools.Method(typeof(Instance), "CreateHandle"), transpiler: patch);
            foreach (var type in new[]{typeof(Instance), typeof(Device)})
                patches.Patch(AccessTools.GetDeclaredConstructors(type).Single(c => c.IsPrivate && c.GetParameters().Length == 5), transpiler: patch);
            patches.Patch(AccessTools.GetDeclaredConstructors(typeof(Renderer)).Single(c => c.GetParameters().Length == 4), transpiler: patch);
            patches.Patch(AccessTools.Method(typeof(Renderer), "WaitForPreviousPresent"), transpiler: patch);
            patches.Patch(AccessTools.Method(typeof(Renderer), "PresentFrame"), transpiler: patch, postfix: new HarmonyMethod(typeof(FramePresentation), nameof(AfterPresent)));
            patches.Patch(AccessTools.Method(typeof(Device), "Dispose"), prefix: new HarmonyMethod(typeof(FramePresentation), nameof(Stop)));
            if (FrameInterpolation.Requested)
                patches.Patch(AccessTools.Method(typeof(Renderer), "CreateSwapchain"), prefix: new HarmonyMethod(typeof(FramePresentation), nameof(SelectPresentMode)));
            foreach (var method in new[] { "OnFramebufferSize", "Rebuild" })
                patches.Patch(AccessTools.Method(typeof(Renderer), method), prefix: new HarmonyMethod(typeof(FrameInterpolation), nameof(FrameInterpolation.Disable)));
            FrameTiming.Install(patches);
            int result = KsaFg_Start(directory);
            if (result != 0) throw new InvalidOperationException($"slInit returned {result}");
            Active = true;
            Console.WriteLine("[KsaDlss] Streamline Vulkan dispatch installed");
        }
        catch (Exception error)
        {
            patches.UnpatchAll(patches.Id);
            if (interposer != 0) NativeLibrary.Free(interposer);
            Console.Error.WriteLine($"[KsaDlss] Streamline unavailable: {error.GetBaseException().Message}");
        }
    }

    private static IEnumerable<CodeInstruction> ReplaceDispatch(IEnumerable<CodeInstruction> instructions)
    {
        int count = 0;
        foreach (var instruction in instructions)
        {
            if ((instruction.opcode == OpCodes.Call || instruction.opcode == OpCodes.Callvirt) && instruction.operand is MethodInfo method)
            {
                string? replacement = method.Name switch {
                    "get_PresentWaitSupported" when method.DeclaringType == typeof(KSADeviceContextEx) => nameof(UseGamePresentIds),
                    "CreateWindowSurface" when method.DeclaringType == typeof(Glfw) => nameof(CreateSurface),
                    "CreateInstanceInternal" when method.DeclaringType == typeof(Vulkan) => nameof(CreateInstance),
                    "RequireLoader" when method.DeclaringType == typeof(Vulkan) => nameof(GetInstanceLoader),
                    "op_Explicit" when method.ReturnType == typeof(VkGetDeviceProcAddr) => nameof(GetDeviceLoader),
                    _ => null
                };
                if (replacement != null)
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(FramePresentation), replacement);
                    count++;
                }
            }
            yield return instruction;
        }
        if (count != 1) throw new InvalidOperationException($"Unexpected Vulkan dispatch call count {count}");
    }

    [DllImport("KsaFrameGen.dll")] private static extern VkResult KsaFg_CreateSurface(nint instance, nint hwnd, out ulong surface);

    private static int CreateSurface(nint instance, GlfwWindow window, out ulong surface)
    {
        var result = KsaFg_CreateSurface(instance, Glfw.PInvoke.GetWin32Window(window), out surface);
        if (result != VkResult.Success) throw new InvalidOperationException($"Streamline surface: {result}");
        return (int)result;
    }

    private static VkInstance CreateInstance(in VkInstanceCreateInfo info, VkAllocator? allocator)
    {
        VkInstance instance = default;
        fixed (VkInstanceCreateInfo* p = &info)
        {
            var result = vkCreateInstance(p, allocator, &instance);
            if (result != VkResult.Success) throw new InvalidOperationException($"Streamline vkCreateInstance: {result}");
        }
        return instance;
    }

    // KSA checks the available modes and falls back to FIFO when immediate presentation is unavailable.
    private static void SelectPresentMode(ref VkPresentModeKHR requestedPresentMode) => requestedPresentMode = VkPresentModeKHR.ImmediateKHR;

    // Streamline manages actual presents. The game cannot wait on its own IDs on the proxy swapchain.
    private static bool UseGamePresentIds(KSADeviceContextEx _) => false;
    private static VkGetInstanceProcAddr GetInstanceLoader() => instanceLoader;
    private static VkGetDeviceProcAddr GetDeviceLoader(PfnVkVoidFunction _) => deviceLoader;
    private static void AfterPresent(VkResult __result)
    {
        if (Active && __result == VkResult.Success)
        {
            int presented = KsaFg_Report(FrameInterpolation.ReportMode, out uint status);
            FrameInterpolation.RecordFrame(presented, status);
        }
    }
    private static void Stop()
    {
        if (!Active) return;
        Active = false;
        Console.WriteLine($"[KsaDlss] Streamline shutdown={KsaFg_Stop()}");
    }
}
