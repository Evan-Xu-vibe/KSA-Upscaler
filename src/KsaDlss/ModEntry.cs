using System;
using System.Runtime.InteropServices;
using StarMap.API;
using StarMap.API.Services;

namespace KsaDlss;

[StarMapMod]
public sealed class ModEntry(IModMenuService modMenu)
{
    private const uint ExpectedNativeAbiVersion = 5;
    private IDisposable? menuItem;

    [StarMapBeforeMain]
    public void OnBeforeMain()
    {
        ModSettings.Load();
        menuItem ??= modMenu.AddModMenuItem("KSA DLSS", SettingsWindow.Toggle);
        SettingsWindow.Install();

        try
        {
            uint nativeAbiVersion = GetNativeAbiVersion();
            if (nativeAbiVersion != ExpectedNativeAbiVersion)
            {
                Console.Error.WriteLine(
                    $"[KsaDlss] Native bridge ABI {nativeAbiVersion} does not match {ExpectedNativeAbiVersion}.");
                return;
            }

            Console.WriteLine($"[KsaDlss] Scaffold loaded. Native bridge ABI {nativeAbiVersion}.");
            if (FrameInterpolation.Requested) FramePresentation.Install();
            if (Ngx.Requested)
            {
                Ngx.Install();
                ScaleProbe.Install();
            }


        }
        catch (Exception error) when (
            error is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Console.Error.WriteLine($"[KsaDlss] Native bridge unavailable: {error.Message}");
        }
    }

    [StarMapAfterGui]
    public void OnAfterGui(double dt)
    {
        if (!FramePresentation.Active)
            FrameInterpolation.RecordFrame(1, 0);
        SettingsWindow.Draw();
    }

    [StarMapUnload]
    public void OnUnload()
    {
        menuItem?.Dispose();
        menuItem = null;
    }

    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory)]
    [DllImport("KsaDlssNative.dll", EntryPoint = "KsaDlss_GetAbiVersion",
        ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    private static extern uint GetNativeAbiVersion();
}
