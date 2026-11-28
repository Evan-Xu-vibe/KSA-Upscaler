using System;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KsaDlss;

internal enum UiLanguage
{
    English,
    Chinese
}

internal sealed class SettingsData
{
    public bool EnableDlss { get; set; } = false;
    public Ngx.QualityMode Quality { get; set; } = Ngx.QualityMode.Quality;
    public Ngx.ModelPreset ModelPreset { get; set; } = Ngx.ModelPreset.M;
    public bool EnableFrameGen { get; set; } = false;
    public int FrameGenMultiplier { get; set; } = 2;
    public int DynamicTargetFps { get; set; } = 0;
    public UiLanguage Language { get; set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase)
        ? UiLanguage.Chinese
        : UiLanguage.English;
}

internal static class ModSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KsaDlss",
        "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal static SettingsData Current { get; private set; } = new();
    internal static bool StartupDlss { get; private set; }
    internal static bool StartupFrameGen { get; private set; }
    internal static bool DlssEnvOverride { get; private set; }
    internal static bool FrameGenEnvOverride { get; private set; }

    internal static bool RestartRequired =>
        (!DlssEnvOverride && Current.EnableDlss != StartupDlss) ||
        (!FrameGenEnvOverride && Current.EnableFrameGen != StartupFrameGen);

    internal static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                string json = File.ReadAllText(FilePath);
                Current = JsonSerializer.Deserialize<SettingsData>(json, JsonOptions) ?? new();
            }
            else
            {
                Current = new();
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[KsaDlss] Failed to load settings: {error.Message}");
            Current = new();
        }

        string? ngxEnv = Environment.GetEnvironmentVariable("KSA_DLSS_NGX");
        if (ngxEnv is "1" or "0")
        {
            DlssEnvOverride = true;
            StartupDlss = ngxEnv == "1";
        }
        else
        {
            DlssEnvOverride = false;
            StartupDlss = Current.EnableDlss;
        }

        string? fgEnv = Environment.GetEnvironmentVariable("KSA_DLSS_FG_2X");
        if (fgEnv is "1" or "0")
        {
            FrameGenEnvOverride = true;
            StartupFrameGen = fgEnv == "1";
        }
        else
        {
            FrameGenEnvOverride = false;
            StartupFrameGen = Current.EnableFrameGen;
        }

        if (StartupFrameGen && !StartupDlss && !DlssEnvOverride)
            StartupDlss = true;
    }

    internal static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, JsonOptions));
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"[KsaDlss] Failed to save settings: {error.Message}");
        }
    }
}
