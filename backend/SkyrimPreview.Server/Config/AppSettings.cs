using System.Text.Json;
using Microsoft.Extensions.Configuration;

namespace SkyrimPreview.Server.Config;

public sealed class AppSettings
{
    public const string UserConfigFileName = "user-config.json";

    public string Mo2Root { get; set; } = "";
    public string GameDataDir { get; set; } = "";
    public string DefaultProfile { get; set; } = "";
    public string CacheDir { get; set; } = "cache";
    public string DefaultPreset { get; set; } = "";
    public int DefaultTextureMaxSize { get; set; } = 2048;

    public string ResolveCacheDir(string appRootDir)
    {
        string raw = string.IsNullOrWhiteSpace(CacheDir) ? "cache" : CacheDir;
        return Path.IsPathRooted(raw)
            ? Path.GetFullPath(raw)
            : Path.GetFullPath(raw, appRootDir);
    }

    public static string ResolveAppRootDir()
    {
        // In dev/repo layout, walk up to find the workspace root containing both backend/ and frontend/.
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 8 && dir != null; i++)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "backend")) &&
                Directory.Exists(Path.Combine(dir.FullName, "frontend")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        // Portable release layout: store config and cache alongside the executable.
        return AppContext.BaseDirectory;
    }

    public static string ResolveDataRootDir(string preferredRootDir)
    {
        try
        {
            Directory.CreateDirectory(preferredRootDir);
            string probePath = Path.Combine(preferredRootDir, $".write-test-{Guid.NewGuid():N}.tmp");
            using (var fs = new FileStream(probePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
            {
                fs.WriteByte(0);
            }
            return preferredRootDir;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            string fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "SkyrimOutfitTattooPreviewer");
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }

    public static AppSettings LoadEffective(IConfiguration configuration, string appRootDir)
    {
        var settings = new AppSettings();
        configuration.GetSection("SkyrimPreview").Bind(settings);

        string userConfigPath = Path.Combine(appRootDir, UserConfigFileName);
        if (File.Exists(userConfigPath))
        {
            try
            {
                using var fs = new FileStream(userConfigPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var loaded = JsonSerializer.Deserialize<AppSettings>(fs, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
                if (loaded != null)
                {
                    if (!string.IsNullOrWhiteSpace(loaded.Mo2Root)) settings.Mo2Root = loaded.Mo2Root.Trim();
                    if (!string.IsNullOrWhiteSpace(loaded.GameDataDir)) settings.GameDataDir = loaded.GameDataDir.Trim();
                    if (loaded.DefaultProfile != null) settings.DefaultProfile = loaded.DefaultProfile.Trim();
                    if (loaded.DefaultPreset != null) settings.DefaultPreset = loaded.DefaultPreset.Trim();
                    if (!string.IsNullOrWhiteSpace(loaded.CacheDir)) settings.CacheDir = loaded.CacheDir.Trim();
                    if (loaded.DefaultTextureMaxSize > 0) settings.DefaultTextureMaxSize = loaded.DefaultTextureMaxSize;
                }
            }
            catch
            {
                // Ignore malformed user config and fall back to setup wizard.
            }
        }

        return settings;
    }

    public static void SaveUserConfig(string appRootDir, AppSettings settings)
    {
        Directory.CreateDirectory(appRootDir);
        string targetPath = Path.Combine(appRootDir, UserConfigFileName);
        string tmpPath = targetPath + $".{Guid.NewGuid():N}.tmp";

        var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions
        {
            WriteIndented = true
        });
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, targetPath, overwrite: true);
    }
}
