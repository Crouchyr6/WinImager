using WinImager.Core;

namespace WinImager.Gui.Services;

/// <summary>Adapter zwischen GUI und Konfigurations-Logik (Standardwerte, Laden, Speichern, Pruefen).</summary>
public interface IConfigService
{
    string DefaultPresetPath { get; }
    string PresetDirectory { get; }
    WinImagerConfig CreateDefault();
    WinImagerConfig Load(string path);
    void Save(WinImagerConfig config, string path);
    /// <summary>Liefert verstaendliche Fehlermeldungen (leer = gueltig).</summary>
    IReadOnlyList<string> Validate(WinImagerConfig config);
}

/// <summary>Verdrahtet mit WinImager.Core.ConfigStore (Defaults + Merge, Migration) und WinImager.Core.ConfigValidator.</summary>
public sealed class CoreConfigService : IConfigService
{
    public CoreConfigService() { ConfigStore.ProjectRoot = AppPaths.Root; }
    public string PresetDirectory => AppPaths.ConfigDir;
    public string DefaultPresetPath
    {
        get
        {
            var last = WinImager.Gui.Models.LastPresetStore.Read(AppPaths.StateFile);   // zuletzt benutztes Preset, sonst build.config.json
            return last.Length > 0 ? last : Path.Combine(PresetDirectory, "build.config.json");
        }
    }
    public WinImagerConfig CreateDefault() => ConfigStore.Defaults();
    public WinImagerConfig Load(string path) => ConfigStore.Load(path);
    public void Save(WinImagerConfig config, string path) => ConfigStore.Save(config, path);
    public IReadOnlyList<string> Validate(WinImagerConfig config) => ConfigValidator.Validate(config);
}
