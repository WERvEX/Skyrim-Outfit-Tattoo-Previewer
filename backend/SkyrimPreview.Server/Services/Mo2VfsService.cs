using System.Collections.Concurrent;
using System.Text;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Archives;
using Noggog;

namespace SkyrimPreview.Server.Services;

public sealed record VfsSourceInfo(string Kind, string Owner, string VirtualPath, string? PhysicalPath, long Size, long LastWriteTicks);

public sealed record LooseFileEntry(string ModName, string VirtualPath, string FullPath);

public sealed class Mo2VfsService
{
    private string _mo2Root = "";
    private string _modsRoot = "";
    private string _overwriteRoot = "";
    private string _profilesRoot = "";
    private string _gameDataDir = "";
    private readonly object _lock = new();

    public bool IsConfigured { get; private set; }

    private string _activeProfile = "";
    private List<ActiveModEntry> _activeMods = [];
    private List<string> _enabledPlugins = [];
    private bool _bsaIndexed;
    private Dictionary<string, (string BsaName, string ArchivePath, long Ticks, IArchiveFile File)> _bsaFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<IDisposable> _bsaReaders = [];
    private int _bsaCount;

    private sealed record LooseCacheEntry(string FullPath, string Owner, long Length, long LastWriteTicks);

    private volatile ConcurrentDictionary<string, LooseCacheEntry?> _looseCache = new(StringComparer.OrdinalIgnoreCase);

    private sealed class ActiveModEntry
    {
        public required string Name { get; init; }
        public required string RootPath { get; init; }
        public required HashSet<string> TopLevelDirs { get; init; }
        private readonly ConcurrentDictionary<string, HashSet<string>> _subDirCache = new(StringComparer.OrdinalIgnoreCase);

        public bool MayContainSubDir(string topDir, string subDir)
        {
            if (topDir.Length == 0 || subDir.Length == 0) return true;
            if (!string.Equals(topDir, "meshes", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(topDir, "textures", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var set = _subDirCache.GetOrAdd(topDir, td =>
            {
                var dirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string path = Path.Combine(RootPath, td);
                if (Directory.Exists(path))
                {
                    try
                    {
                        foreach (var d in Directory.EnumerateDirectories(path))
                        {
                            var dn = Path.GetFileName(d);
                            if (!string.IsNullOrEmpty(dn)) dirs.Add(dn);
                        }
                    }
                    catch { }
                }
                return dirs;
            });

            return set.Contains(subDir);
        }
    }

    public Mo2VfsService(string mo2Root, string gameDataDir, string initialProfile)
    {
        Reconfigure(mo2Root, gameDataDir, initialProfile);
    }

    public void Reconfigure(string mo2Root, string gameDataDir, string initialProfile)
    {
        string cleanMo2 = (mo2Root ?? "").Trim();
        string cleanData = (gameDataDir ?? "").Trim();
        string cleanProfile = (initialProfile ?? "").Trim();

        lock (_lock)
        {
            _looseCache = new(StringComparer.OrdinalIgnoreCase);
            _bsaIndexed = false;
            _bsaFiles = new(StringComparer.OrdinalIgnoreCase);
            _bsaCount = 0;
            foreach (var r in _bsaReaders)
            {
                try { r.Dispose(); } catch { }
            }
            _bsaReaders.Clear();

            _mo2Root = cleanMo2;
            _modsRoot = cleanMo2.Length > 0 ? Path.Combine(cleanMo2, "mods") : "";
            _overwriteRoot = cleanMo2.Length > 0 ? Path.Combine(cleanMo2, "overwrite") : "";
            _profilesRoot = cleanMo2.Length > 0 ? Path.Combine(cleanMo2, "profiles") : "";
            _gameDataDir = cleanData;
            _activeProfile = "";
            _activeMods = [];
            _enabledPlugins = [];

            bool valid = cleanMo2.Length > 0 &&
                         Directory.Exists(cleanMo2) &&
                         Directory.Exists(_profilesRoot) &&
                         Directory.Exists(cleanData) &&
                         File.Exists(Path.Combine(cleanData, "Skyrim.esm"));

            IsConfigured = valid;
        }

        if (!IsConfigured) return;

        var profiles = GetAvailableProfiles();
        if (profiles.Count == 0)
        {
            lock (_lock) IsConfigured = false;
            return;
        }

        string chosen = profiles.FirstOrDefault(p => string.Equals(p, cleanProfile, StringComparison.OrdinalIgnoreCase))
                        ?? profiles[0];
        SwitchProfile(chosen);
    }

    public string Mo2Root => _mo2Root;
    public string GameDataDir => _gameDataDir;

    // MO stores highest priority first. Display in ascending left-pane order.
    public Dictionary<string, int> GetDisplayOrder()
    {
        var order = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            for (int i = 0; i < _activeMods.Count; i++)
                order[_activeMods[i].Name] = _activeMods.Count - i;
            order["overwrite"] = _activeMods.Count + 1;
        }
        return order;
    }

    public string ActiveProfile
    {
        get { lock (_lock) return _activeProfile; }
    }

    public int ActiveModCount
    {
        get { lock (_lock) return _activeMods.Count; }
    }

    public int BsaCount
    {
        get
        {
            EnsureBsaIndex();
            lock (_lock) return _bsaCount;
        }
    }

    public IReadOnlyList<string> GetAvailableProfiles()
    {
        if (!IsConfigured || string.IsNullOrEmpty(_profilesRoot) || !Directory.Exists(_profilesRoot)) return [];
        return Directory.EnumerateDirectories(_profilesRoot)
            .Select(Path.GetFileName)
            .Where(n => !string.IsNullOrEmpty(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList()!;
    }

    public void SwitchProfile(string profileName)
    {
        string profileDir = Path.Combine(_profilesRoot, profileName);
        if (!Directory.Exists(profileDir))
            throw new DirectoryNotFoundException($"MO2 profile not found: {profileName}");

        var activeMods = new List<ActiveModEntry>();
        string modlistPath = Path.Combine(profileDir, "modlist.txt");
        if (File.Exists(modlistPath))
        {
            // Read-only access with FileShare.ReadWrite
            using var fs = new FileStream(modlistPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                if (!line.StartsWith('+')) continue;
                string modName = line[1..].Trim();
                if (string.IsNullOrEmpty(modName) || modName.EndsWith("_separator", StringComparison.OrdinalIgnoreCase))
                    continue;

                string modDir = Path.Combine(_modsRoot, modName);
                if (!Directory.Exists(modDir)) continue;

                var topDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    foreach (var d in Directory.EnumerateDirectories(modDir))
                    {
                        var dn = Path.GetFileName(d);
                        if (!string.IsNullOrEmpty(dn)) topDirs.Add(dn);
                    }
                }
                catch
                {
                    // Skip unreadable directories.
                }

                activeMods.Add(new ActiveModEntry
                {
                    Name = modName,
                    RootPath = modDir,
                    TopLevelDirs = topDirs
                });
            }
        }

        var enabledPlugins = new List<string>();
        string pluginsPath = Path.Combine(profileDir, "plugins.txt");
        if (File.Exists(pluginsPath))
        {
            using var fs = new FileStream(pluginsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var sr = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = sr.ReadLine()) != null)
            {
                line = line.Trim();
                if (!line.StartsWith('*')) continue;
                string plugin = line[1..].Trim();
                if (!string.IsNullOrEmpty(plugin))
                    enabledPlugins.Add(plugin);
            }
        }

        lock (_lock)
        {
            _activeProfile = profileName;
            _activeMods = activeMods;
            _enabledPlugins = enabledPlugins;
            _looseCache = new(StringComparer.OrdinalIgnoreCase);
            _bsaIndexed = false;
            _bsaFiles = new(StringComparer.OrdinalIgnoreCase);
            _bsaCount = 0;
            // Dispose old readers only when none are actively borrowed (safe for profile switch in local single-user app).
            foreach (var r in _bsaReaders)
            {
                try { r.Dispose(); } catch { }
            }
            _bsaReaders.Clear();
        }
    }

    public static string NormalizePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string p = raw.Trim().Replace('/', '\\');
        while (p.StartsWith('\\')) p = p[1..];
        if (p.StartsWith(@"data\", StringComparison.OrdinalIgnoreCase))
            p = p[5..];
        while (p.StartsWith('\\')) p = p[1..];
        return p.ToLowerInvariant();
    }

    public bool Exists(string virtualPath)
    {
        string norm = NormalizePath(virtualPath);
        if (string.IsNullOrEmpty(norm)) return false;
        if (TryResolveLoose(norm, out _, out _, out _)) return true;
        EnsureBsaIndex();
        lock (_lock)
        {
            return _bsaFiles.ContainsKey(norm);
        }
    }

    public bool TryResolveLoose(string virtualPath, out string fullPath, out string owner, out FileInfo? info)
    {
        fullPath = "";
        owner = "";
        info = null;

        if (!IsConfigured) return false;
        string norm = NormalizePath(virtualPath);
        if (string.IsNullOrEmpty(norm)) return false;

        // Keep in-flight lookups tied to their original profile cache.
        var cache = _looseCache;
        if (cache.TryGetValue(norm, out var cached))
        {
            if (cached == null) return false;
            fullPath = cached.FullPath;
            owner = cached.Owner;
            info = new FileInfo(cached.FullPath);
            return info.Exists;
        }

        int sep1 = norm.IndexOf('\\');
        string topDir = sep1 > 0 ? norm[..sep1] : "";
        string subDir = "";
        if (sep1 > 0 && sep1 + 1 < norm.Length)
        {
            int sep2 = norm.IndexOf('\\', sep1 + 1);
            // Only prune using 2nd-level subfolder when there IS a 3rd segment (i.e. it's a directory, not a file).
            if (sep2 > sep1 + 1)
                subDir = norm[(sep1 + 1)..sep2];
        }

        // 1. Overwrite (highest priority)
        if (Directory.Exists(_overwriteRoot))
        {
            string candidate = Path.Combine(_overwriteRoot, norm);
            if (File.Exists(candidate))
            {
                var fi = new FileInfo(candidate);
                cache[norm] = new LooseCacheEntry(candidate, "overwrite", fi.Length, fi.LastWriteTimeUtc.Ticks);
                fullPath = candidate;
                owner = "overwrite";
                info = fi;
                return true;
            }
        }

        // 2. Active mods in modlist.txt order (top = highest priority)
        List<ActiveModEntry> modsSnapshot;
        lock (_lock) modsSnapshot = _activeMods;

        foreach (var mod in modsSnapshot)
        {
            if (topDir.Length > 0 && !mod.TopLevelDirs.Contains(topDir))
                continue;
            if (subDir.Length > 0 && !mod.MayContainSubDir(topDir, subDir))
                continue;

            string candidate = Path.Combine(mod.RootPath, norm);
            if (File.Exists(candidate))
            {
                var fi = new FileInfo(candidate);
                cache[norm] = new LooseCacheEntry(candidate, mod.Name, fi.Length, fi.LastWriteTimeUtc.Ticks);
                fullPath = candidate;
                owner = mod.Name;
                info = fi;
                return true;
            }
        }

        // 3. Base Game Data folder
        if (Directory.Exists(_gameDataDir))
        {
            string candidate = Path.Combine(_gameDataDir, norm);
            if (File.Exists(candidate))
            {
                var fi = new FileInfo(candidate);
                cache[norm] = new LooseCacheEntry(candidate, "Data", fi.Length, fi.LastWriteTimeUtc.Ticks);
                fullPath = candidate;
                owner = "Data";
                info = fi;
                return true;
            }
        }

        cache[norm] = null;
        return false;
    }

    public bool TryOpenRead(string virtualPath, out Stream? stream, out VfsSourceInfo source)
    {
        stream = null;
        string norm = NormalizePath(virtualPath);
        source = new VfsSourceInfo("missing", "", norm, null, 0, 0);
        if (string.IsNullOrEmpty(norm)) return false;

        if (TryResolveLoose(norm, out string fullPath, out string owner, out var fi) && fi != null)
        {
            stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            source = new VfsSourceInfo("loose", owner, norm, fullPath, fi.Length, fi.LastWriteTimeUtc.Ticks);
            return true;
        }

        EnsureBsaIndex();
        (string BsaName, string ArchivePath, long Ticks, IArchiveFile File) entry;
        lock (_lock)
        {
            if (!_bsaFiles.TryGetValue(norm, out entry))
                return false;
        }

        stream = entry.File.AsStream();
        source = new VfsSourceInfo("bsa", entry.BsaName, norm, entry.ArchivePath, entry.File.Size, entry.Ticks);
        return true;
    }

    public IReadOnlyList<(string PluginName, string OwnerMod, string PhysicalPath)> GetEnabledPluginLoadOrder()
    {
        if (!IsConfigured) return [];
        var orderedNames = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddName(string name)
        {
            if (!string.IsNullOrWhiteSpace(name) && seen.Add(name))
                orderedNames.Add(name);
        }

        // Official Skyrim masters always load before plugins.txt entries.
        foreach (var master in new[] { "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm" })
        {
            if (TryResolveLoose(master, out _, out _, out _))
                AddName(master);
        }

        List<string> enabledSnapshot;
        lock (_lock) enabledSnapshot = _enabledPlugins.ToList();
        foreach (var p in enabledSnapshot)
            AddName(p);

        var result = new List<(string PluginName, string OwnerMod, string PhysicalPath)>(orderedNames.Count);
        foreach (var name in orderedNames)
        {
            if (TryResolveLoose(name, out string fullPath, out string owner, out _))
                result.Add((name, owner, fullPath));
        }

        return result;
    }

    public IEnumerable<LooseFileEntry> EnumerateLooseFiles(string virtualDir, string searchPattern, bool recursive)
    {
        if (!IsConfigured) yield break;
        string normDir = NormalizePath(virtualDir);
        if (string.IsNullOrEmpty(normDir)) yield break;

        int sep = normDir.IndexOf('\\');
        string topDir = sep > 0 ? normDir[..sep] : normDir;
        var opt = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;

        // 1. Overwrite
        string owDir = Path.Combine(_overwriteRoot, normDir);
        if (Directory.Exists(owDir))
        {
            foreach (var f in SafeEnumerate(owDir, searchPattern, opt))
                yield return new LooseFileEntry("overwrite", NormalizePath(Path.GetRelativePath(_overwriteRoot, f)), f);
        }

        // 2. Active mods (highest priority first)
        List<ActiveModEntry> modsSnapshot;
        lock (_lock) modsSnapshot = _activeMods;

        foreach (var mod in modsSnapshot)
        {
            if (!mod.TopLevelDirs.Contains(topDir)) continue;
            string dir = Path.Combine(mod.RootPath, normDir);
            if (!Directory.Exists(dir)) continue;

            foreach (var f in SafeEnumerate(dir, searchPattern, opt))
                yield return new LooseFileEntry(mod.Name, NormalizePath(Path.GetRelativePath(mod.RootPath, f)), f);
        }

        // 3. Game Data
        string dataDir = Path.Combine(_gameDataDir, normDir);
        if (Directory.Exists(dataDir))
        {
            foreach (var f in SafeEnumerate(dataDir, searchPattern, opt))
                yield return new LooseFileEntry("Data", NormalizePath(Path.GetRelativePath(_gameDataDir, f)), f);
        }
    }

    private static IEnumerable<string> SafeEnumerate(string dir, string pattern, SearchOption opt)
    {
        try
        {
            return Directory.EnumerateFiles(dir, pattern, opt).ToList();
        }
        catch
        {
            return [];
        }
    }

    public void EnsureBsaIndex()
    {
        lock (_lock)
        {
            if (_bsaIndexed) return;
            if (!IsConfigured)
            {
                _bsaFiles = new(StringComparer.OrdinalIgnoreCase);
                _bsaCount = 0;
                _bsaIndexed = true;
                return;
            }

            var bsaPathsOrdered = new List<(string DisplayName, string FullPath)>();
            var addedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            void TryAddBsa(string owner, string path)
            {
                if (!File.Exists(path)) return;
                string name = Path.GetFileName(path);
                if (name.Contains("Voices", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Sounds", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Animations", StringComparison.OrdinalIgnoreCase) ||
                    name.Contains("Shaders", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                if (addedPaths.Add(path))
                    bsaPathsOrdered.Add(($"{owner}:{name}", path));
            }

            // 1. Base Skyrim & official Data BSAs (lowest priority; loaded first so later entries override).
            if (Directory.Exists(_gameDataDir))
            {
                var dataBsas = Directory.EnumerateFiles(_gameDataDir, "*.bsa", SearchOption.TopDirectoryOnly)
                    .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase)
                    .ToList();

                // Vanilla Skyrim - * first, then DLC/CC/ResourcePack.
                foreach (var p in dataBsas.Where(x => Path.GetFileName(x).StartsWith("Skyrim -", StringComparison.OrdinalIgnoreCase)))
                    TryAddBsa("Data", p);
                foreach (var p in dataBsas.Where(x => Path.GetFileName(x).StartsWith("_ResourcePack", StringComparison.OrdinalIgnoreCase)))
                    TryAddBsa("Data", p);
                foreach (var p in dataBsas.Where(x => Path.GetFileName(x).StartsWith("cc", StringComparison.OrdinalIgnoreCase)))
                    TryAddBsa("Data", p);
                foreach (var p in dataBsas)
                    TryAddBsa("Data", p);
            }

            // 2. Collect loose mod BSAs keyed by base plugin name (highest modlist priority wins for same filename).
            var modBsasByFilename = new Dictionary<string, (string Owner, string FullPath)>(StringComparer.OrdinalIgnoreCase);
            foreach (var mod in _activeMods)
            {
                try
                {
                    foreach (var p in Directory.EnumerateFiles(mod.RootPath, "*.bsa", SearchOption.TopDirectoryOnly))
                    {
                        string fn = Path.GetFileName(p);
                        if (!modBsasByFilename.ContainsKey(fn))
                            modBsasByFilename[fn] = (mod.Name, p);
                    }
                }
                catch { }
            }

            // Group mod BSAs by plugin stem (e.g. "MyMod.bsa", "MyMod - Textures.bsa").
            var enabledStems = new List<string>();
            foreach (var plugin in _enabledPlugins)
            {
                string stem = Path.GetFileNameWithoutExtension(plugin);
                if (!string.IsNullOrEmpty(stem))
                    enabledStems.Add(stem);
            }

            // Add matching mod BSAs in plugins.txt order (later plugin overrides earlier).
            var modBsaList = modBsasByFilename.Values.ToList();
            foreach (var stem in enabledStems)
            {
                foreach (var (owner, fullPath) in modBsaList)
                {
                    string bsaStem = Path.GetFileNameWithoutExtension(fullPath);
                    if (string.Equals(bsaStem, stem, StringComparison.OrdinalIgnoreCase) ||
                        bsaStem.StartsWith(stem + " -", StringComparison.OrdinalIgnoreCase))
                    {
                        TryAddBsa(owner, fullPath);
                    }
                }
            }

            // Index all collected BSAs (later overrides earlier).
            var index = new Dictionary<string, (string BsaName, string ArchivePath, long Ticks, IArchiveFile File)>(StringComparer.OrdinalIgnoreCase);
            int count = 0;
            foreach (var (displayName, path) in bsaPathsOrdered)
            {
                try
                {
                    var reader = Archive.CreateReader(GameRelease.SkyrimSE, new FilePath(path));
                    if (reader is IDisposable disp)
                        _bsaReaders.Add(disp);
                    count++;
                    long ticks = File.GetLastWriteTimeUtc(path).Ticks;
                    foreach (var file in reader.Files)
                    {
                        string norm = NormalizePath(file.Path);
                        if (!string.IsNullOrEmpty(norm))
                            index[norm] = (displayName, path, ticks, file);
                    }
                }
                catch
                {
                    // Skip unreadable/non-SE BSA without aborting indexing.
                }
            }

            _bsaFiles = index;
            _bsaCount = count;
            _bsaIndexed = true;
        }
    }
}
