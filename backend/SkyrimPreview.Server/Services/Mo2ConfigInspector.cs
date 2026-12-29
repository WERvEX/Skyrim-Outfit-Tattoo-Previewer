using System.Globalization;
using System.Text;
using Microsoft.Win32;
using SkyrimPreview.Server.Models;

namespace SkyrimPreview.Server.Services;

public static class Mo2ConfigInspector
{
    public static ConfigInspectResult Inspect(string? rawMo2Root, string? rawGameDataDir = null)
    {
        string mo2Root = (rawMo2Root ?? "").Trim().Trim('"');
        string explicitDataDir = (rawGameDataDir ?? "").Trim().Trim('"');

        if (string.IsNullOrWhiteSpace(mo2Root))
        {
            return new ConfigInspectResult(
                Mo2Root: "",
                Mo2RootValid: false,
                HasModOrganizerIni: false,
                HasModsDir: false,
                HasProfilesDir: false,
                Profiles: [],
                DetectedProfile: "",
                DetectedGameDataDir: explicitDataDir,
                GameDataValid: HasValidGameData(explicitDataDir, out bool emptyHasEsm),
                HasSkyrimEsm: emptyHasEsm,
                ModCount: 0,
                Message: "请选择 Mod Organizer 2 根目录。");
        }

        bool rootExists = Directory.Exists(mo2Root);
        if (!rootExists)
        {
            return new ConfigInspectResult(
                Mo2Root: mo2Root,
                Mo2RootValid: false,
                HasModOrganizerIni: false,
                HasModsDir: false,
                HasProfilesDir: false,
                Profiles: [],
                DetectedProfile: "",
                DetectedGameDataDir: explicitDataDir,
                GameDataValid: HasValidGameData(explicitDataDir, out bool missHasEsm),
                HasSkyrimEsm: missHasEsm,
                ModCount: 0,
                Message: "指定的 MO2 目录不存在。");
        }

        string iniPath = Path.Combine(mo2Root, "ModOrganizer.ini");
        bool hasIni = File.Exists(iniPath);
        string? iniProfile = null;
        string? iniGamePath = null;
        if (hasIni)
        {
            TryParseModOrganizerIni(iniPath, out iniProfile, out iniGamePath);
        }

        string modsDir = Path.Combine(mo2Root, "mods");
        string profilesDir = Path.Combine(mo2Root, "profiles");
        bool hasMods = Directory.Exists(modsDir);
        bool hasProfiles = Directory.Exists(profilesDir);

        var profiles = new List<string>();
        if (hasProfiles)
        {
            try
            {
                profiles = Directory.EnumerateDirectories(profilesDir)
                    .Select(Path.GetFileName)
                    .Where(n => !string.IsNullOrEmpty(n))
                    .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                    .ToList()!;
            }
            catch { }
        }

        int modCount = 0;
        if (hasMods)
        {
            try
            {
                modCount = Directory.EnumerateDirectories(modsDir).Count();
            }
            catch { }
        }

        string detectedProfile = "";
        if (!string.IsNullOrWhiteSpace(iniProfile) &&
            profiles.Any(p => string.Equals(p, iniProfile, StringComparison.OrdinalIgnoreCase)))
        {
            detectedProfile = profiles.First(p => string.Equals(p, iniProfile, StringComparison.OrdinalIgnoreCase));
        }
        else if (profiles.Count > 0)
        {
            detectedProfile = profiles[0];
        }

        string detectedGameDataDir = !string.IsNullOrWhiteSpace(explicitDataDir)
            ? explicitDataDir
            : DetectGameDataDir(mo2Root, iniGamePath);

        bool gameDataValid = HasValidGameData(detectedGameDataDir, out bool hasSkyrimEsm);
        bool mo2Valid = hasProfiles && profiles.Count > 0;

        string message;
        if (mo2Valid && gameDataValid)
            message = $"检测成功：{modCount} 个 Mod，{profiles.Count} 个配置，已找到 Skyrim.esm。";
        else if (!hasProfiles)
            message = "该目录下未找到 profiles 文件夹，请确认是否为 MO2 实例根目录。";
        else if (profiles.Count == 0)
            message = "profiles 文件夹为空，请至少保留一个 MO2 配置。";
        else if (!gameDataValid)
            message = "已识别 MO2，但未自动找到有效的游戏 Data 目录（需包含 Skyrim.esm），请手动指定。";
        else
            message = "请检查路径设置。";

        return new ConfigInspectResult(
            Mo2Root: mo2Root,
            Mo2RootValid: mo2Valid,
            HasModOrganizerIni: hasIni,
            HasModsDir: hasMods,
            HasProfilesDir: hasProfiles,
            Profiles: profiles,
            DetectedProfile: detectedProfile,
            DetectedGameDataDir: detectedGameDataDir,
            GameDataValid: gameDataValid,
            HasSkyrimEsm: hasSkyrimEsm,
            ModCount: modCount,
            Message: message);
    }

    private static bool HasValidGameData(string? dataDir, out bool hasSkyrimEsm)
    {
        hasSkyrimEsm = false;
        if (string.IsNullOrWhiteSpace(dataDir) || !Directory.Exists(dataDir))
            return false;
        hasSkyrimEsm = File.Exists(Path.Combine(dataDir, "Skyrim.esm"));
        return hasSkyrimEsm;
    }

    private static string DetectGameDataDir(string mo2Root, string? iniGamePath)
    {
        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(iniGamePath))
        {
            candidates.Add(Path.Combine(iniGamePath, "Data"));
            if (iniGamePath.TrimEnd('\\', '/').EndsWith("Data", StringComparison.OrdinalIgnoreCase))
                candidates.Add(iniGamePath);
        }

        candidates.Add(Path.Combine(mo2Root, "Skyrim Special Edition", "Data"));
        candidates.Add(Path.Combine(mo2Root, "Stock Game", "Data"));
        candidates.Add(Path.Combine(mo2Root, "Game Root", "Data"));

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Bethesda Softworks\Skyrim Special Edition")
                             ?? Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Bethesda Softworks\Skyrim Special Edition");
                if (key?.GetValue("Installed Path") is string installed && !string.IsNullOrWhiteSpace(installed))
                {
                    candidates.Add(Path.Combine(installed.Trim(), "Data"));
                }
            }
            catch { }
        }

        foreach (var c in candidates)
        {
            if (HasValidGameData(c, out _))
                return Path.GetFullPath(c);
        }

        return !string.IsNullOrWhiteSpace(iniGamePath) ? Path.Combine(iniGamePath, "Data") : "";
    }

    private static void TryParseModOrganizerIni(string iniPath, out string? selectedProfile, out string? gamePath)
    {
        selectedProfile = null;
        gamePath = null;
        try
        {
            using var fs = new FileStream(iniPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            bool inGeneral = false;
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
                {
                    inGeneral = string.Equals(trimmed, "[General]", StringComparison.OrdinalIgnoreCase);
                    continue;
                }
                if (!inGeneral) continue;

                int eq = trimmed.IndexOf('=');
                if (eq <= 0) continue;
                string key = trimmed[..eq].Trim();
                string val = trimmed[(eq + 1)..].Trim();

                if (string.Equals(key, "selected_profile", StringComparison.OrdinalIgnoreCase))
                    selectedProfile = DecodeQtValue(val);
                else if (string.Equals(key, "gamePath", StringComparison.OrdinalIgnoreCase))
                    gamePath = DecodeQtValue(val);
            }
        }
        catch { }
    }

    /// <summary>
    /// Decodes Qt INI @ByteArray(...) strings containing \xHH UTF-8 escapes and \\ backslashes.
    /// </summary>
    public static string DecodeQtValue(string raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        if (!raw.StartsWith("@ByteArray(", StringComparison.Ordinal) || !raw.EndsWith(')'))
            return raw;

        string inner = raw["@ByteArray(".Length..^1];
        var bytes = new List<byte>(inner.Length);
        for (int i = 0; i < inner.Length; i++)
        {
            char ch = inner[i];
            if (ch == '\\' && i + 1 < inner.Length)
            {
                char next = inner[i + 1];
                if (next == 'x' && i + 3 < inner.Length &&
                    byte.TryParse(inner.AsSpan(i + 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte hexByte))
                {
                    bytes.Add(hexByte);
                    i += 3;
                    continue;
                }
                if (next == '\\') { bytes.Add((byte)'\\'); i++; continue; }
                if (next == 'n') { bytes.Add((byte)'\n'); i++; continue; }
                if (next == 'r') { bytes.Add((byte)'\r'); i++; continue; }
                if (next == 't') { bytes.Add((byte)'\t'); i++; continue; }
                if (next == '0') { bytes.Add(0); i++; continue; }
                bytes.AddRange(Encoding.UTF8.GetBytes([next]));
                i++;
            }
            else
            {
                bytes.AddRange(Encoding.UTF8.GetBytes([ch]));
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }
}
