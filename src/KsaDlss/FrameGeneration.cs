using System;
using System.IO;
using System.Runtime.InteropServices;

namespace KsaDlss;

internal static class FrameGeneration
{
    private static bool probed;

    [DllImport("KsaFrameGen.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern void KsaFg_Probe(nint instance, nint device, string directory);

    internal static void Probe(nint instance, nint device)
    {
        if (FramePresentation.Active || probed || Environment.GetEnvironmentVariable("KSA_DLSS_FG_PROBE") != "1") return;
        probed = true;
        string directory = Path.Combine(Path.GetDirectoryName(typeof(FrameGeneration).Assembly.Location)!, "framegen");
        try
        {
            nint module = NativeLibrary.Load(Path.Combine(directory, "sl.interposer.dll"));
            try { KsaFg_Probe(instance, device, directory); }
            finally { NativeLibrary.Free(module); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Console.Error.WriteLine($"[KsaDlss] FG probe unavailable: {ex.Message}");
        }
    }
}
