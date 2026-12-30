using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SkyrimPreview.Server.Models;

namespace SkyrimPreview.Server.Services;

public sealed class TattooCatalogService
{
    private const string SlaveTatsDir = @"textures\actors\character\slavetats";
    private const string OverlaysDirA = @"textures\actors\character\overlays";
    private const string OverlaysDirB = @"textures\actors\character\character assets\overlays";

    private static readonly JsonDocumentOptions JsonOpts = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip
    };

    private static readonly string[] SkipFileSuffixes =
    [
        "_n.dds", "_s.dds", "_msn.dds", "_sk.dds", "_g.dds", "_m.dds", "_em.dds"
    ];

    private static readonly string[] SkipFileNames =
    [
        "default.dds", "blank.dds", "empty.dds", "dummy.dds"
    ];

    private readonly Mo2VfsService _vfs;
    private readonly object _lock = new();
    private bool _indexed;
    private Task? _indexTask;
    private string? _lastError;
    private int _scanMs;

    private List<TattooItemInfo> _items = [];
    private List<TattooPackSummary> _packs = [];

    public TattooCatalogService(Mo2VfsService vfs)
    {
        _vfs = vfs;
    }

    public void Reset()
    {
        lock (_lock)
        {
            _indexed = false;
            _indexTask = null;
            _lastError = null;
            _scanMs = 0;
            _items.Clear();
            _packs.Clear();
        }
    }

    public TattooCatalogStatus GetStatus()
    {
        lock (_lock)
        {
            int stCount = _items.Count(i => i.Source == "slavetats");
            int rmCount = _items.Count(i => i.Source == "racemenu");
            return new TattooCatalogStatus(_indexed, _packs.Count, _items.Count, stCount, rmCount, _scanMs, _lastError);
        }
    }

    public void EnsureIndexed()
    {
        Task? toWait = null;
        lock (_lock)
        {
            if (_indexed) return;
            if (_indexTask != null)
            {
                toWait = _indexTask;
            }
            else
            {
                _indexTask = Task.Run(() =>
                {
                    try
                    {
                        BuildIndex();
                    }
                    catch (Exception ex)
                    {
                        lock (_lock)
                        {
                            _lastError = ex.Message;
                        }
                    }
                });
                toWait = _indexTask;
            }
        }

        toWait.GetAwaiter().GetResult();
    }

    public TattooPackListResponse ListPacks(string? area, string? source, string? query, string? scope)
    {
        EnsureIndexed();
        lock (_lock)
        {
            var filteredItems = FilterItems(_items, null, area, source, query, scope);
            var packs = filteredItems
                .GroupBy(i => i.PackId, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var first = g.First();
                    var areas = g.Select(x => x.Area).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
                    return new TattooPackSummary(first.PackId, first.PackName, first.Source, first.SourceMod, g.Count(), areas);
                })
                .ToList();

            return new TattooPackListResponse(BuildStatusUnsafe(), packs);
        }
    }

    public TattooItemListResponse ListItems(string? packId, string? area, string? source, string? query, string? scope, int page, int pageSize)
    {
        EnsureIndexed();
        int safePage = Math.Max(0, page);
        int safeSize = Math.Clamp(pageSize <= 0 ? 60 : pageSize, 1, 120);

        lock (_lock)
        {
            var filtered = FilterItems(_items, packId, area, source, query, scope).ToList();
            var slice = filtered.Skip(safePage * safeSize).Take(safeSize).ToList();
            return new TattooItemListResponse(BuildStatusUnsafe(), filtered.Count, safePage, safeSize, slice);
        }
    }

    private TattooCatalogStatus BuildStatusUnsafe()
    {
        int stCount = _items.Count(i => i.Source == "slavetats");
        int rmCount = _items.Count(i => i.Source == "racemenu");
        return new TattooCatalogStatus(_indexed, _packs.Count, _items.Count, stCount, rmCount, _scanMs, _lastError);
    }

    private static IEnumerable<TattooItemInfo> FilterItems(
        IEnumerable<TattooItemInfo> items,
        string? packId,
        string? area,
        string? source,
        string? query, string? scope)
    {
        if (!string.IsNullOrWhiteSpace(packId))
            items = items.Where(i => string.Equals(i.PackId, packId.Trim(), StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(area) && !string.Equals(area, "all", StringComparison.OrdinalIgnoreCase))
            items = items.Where(i => string.Equals(i.Area, area.Trim(), StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(source) && !string.Equals(source, "all", StringComparison.OrdinalIgnoreCase))
            items = items.Where(i => string.Equals(i.Source, source.Trim(), StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(query))
        {
            string q = query.Trim();
            items = items.Where(i =>
                scope != "mod" && (i.Name.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.PackName.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                scope != "tag" && i.SourceMod.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        return items;
    }

    private void BuildIndex()
    {
        var sw = Stopwatch.StartNew();
        var existsCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        bool VfsExistsCached(string path)
        {
            if (existsCache.TryGetValue(path, out bool ok)) return ok;
            ok = _vfs.Exists(path);
            existsCache[path] = ok;
            return ok;
        }

        var items = new List<TattooItemInfo>();
        var seenTextures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Source A: SlaveTats JSON definitions (highest priority metadata).
        var seenJsonPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in _vfs.EnumerateLooseFiles(SlaveTatsDir, "*.json", recursive: true))
        {
            if (!seenJsonPaths.Add(entry.VirtualPath)) continue;
            string jsonStem = Path.GetFileNameWithoutExtension(entry.FullPath);

            try
            {
                using var fs = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var doc = JsonDocument.Parse(fs, JsonOpts);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) continue;

                foreach (var el in doc.RootElement.EnumerateArray())
                {
                    if (el.ValueKind != JsonValueKind.Object) continue;
                    string? rawTex = GetStringProp(el, "texture");
                    if (string.IsNullOrWhiteSpace(rawTex)) continue;

                    string texPath = ResolveSlaveTatsTexturePath(rawTex);
                    if (seenTextures.Contains(texPath)) continue;
                    if (!VfsExistsCached(texPath)) continue;

                    string section = GetStringProp(el, "section") ?? "";
                    string packName = !string.IsNullOrWhiteSpace(section) ? section.Trim() : jsonStem;
                    string name = GetStringProp(el, "name") ?? Path.GetFileNameWithoutExtension(texPath);
                    string area = NormalizeArea(GetStringProp(el, "area"), texPath, entry.ModName);
                    string? colorHex = TryGetColorHex(el);

                    string packId = $"st{entry.ModName.Length}:{entry.ModName.ToLowerInvariant()}:{packName.ToLowerInvariant()}";
                    string id = MakeShortId($"{packId}|{texPath}");

                    seenTextures.Add(texPath);
                    items.Add(new TattooItemInfo(id, name.Trim(), packId, packName, "slavetats", entry.ModName, area, texPath, colorHex));
                }
            }
            catch
            {
                // Skip malformed JSON without aborting tattoo scan.
            }
        }

        // Source B: RaceMenu Overlay folders.
        foreach (var overlayRoot in new[] { OverlaysDirA, OverlaysDirB })
        {
            foreach (var entry in _vfs.EnumerateLooseFiles(overlayRoot, "*.dds", recursive: true))
            {
                if (seenTextures.Contains(entry.VirtualPath)) continue;
                if (ShouldSkipDds(entry.VirtualPath)) continue;

                string rel = entry.VirtualPath.StartsWith(overlayRoot + "\\", StringComparison.OrdinalIgnoreCase)
                    ? entry.VirtualPath[(overlayRoot.Length + 1)..]
                    : entry.VirtualPath;

                int slash = rel.IndexOf('\\');
                string packName = slash > 0 ? rel[..slash] : entry.ModName;
                string name = Path.GetFileNameWithoutExtension(entry.FullPath).Replace('_', ' ').Trim();
                string area = InferAreaFromPath(entry.VirtualPath, entry.ModName);

                string packId = $"rm{entry.ModName.Length}:{entry.ModName.ToLowerInvariant()}:{packName.ToLowerInvariant()}";
                string id = MakeShortId($"{packId}|{entry.VirtualPath}");

                seenTextures.Add(entry.VirtualPath);
                items.Add(new TattooItemInfo(id, name, packId, packName, "racemenu", entry.ModName, area, entry.VirtualPath, null));
            }
        }

        // Source C: Loose unreferenced DDS files inside textures\actors\character\slavetats (e.g. Breast Veins RaceMenu Overlays).
        foreach (var entry in _vfs.EnumerateLooseFiles(SlaveTatsDir, "*.dds", recursive: true))
        {
            if (seenTextures.Contains(entry.VirtualPath)) continue;
            if (ShouldSkipDds(entry.VirtualPath)) continue;

            string rel = entry.VirtualPath.StartsWith(SlaveTatsDir + "\\", StringComparison.OrdinalIgnoreCase)
                ? entry.VirtualPath[(SlaveTatsDir.Length + 1)..]
                : entry.VirtualPath;

            int slash = rel.IndexOf('\\');
            string packName = slash > 0 ? rel[..slash] : entry.ModName;
            string name = Path.GetFileNameWithoutExtension(entry.FullPath).Replace('_', ' ').Trim();
            string area = InferAreaFromPath(entry.VirtualPath, entry.ModName);

            string packId = $"rm{entry.ModName.Length}:{entry.ModName.ToLowerInvariant()}:{packName.ToLowerInvariant()}";
            string id = MakeShortId($"{packId}|{entry.VirtualPath}");

            seenTextures.Add(entry.VirtualPath);
            items.Add(new TattooItemInfo(id, name, packId, packName, "racemenu", entry.ModName, area, entry.VirtualPath, null));
        }

        var order = _vfs.GetDisplayOrder();
        items = items.OrderBy(i => order.GetValueOrDefault(i.SourceMod, int.MaxValue))
            .ThenBy(i => i.SourceMod, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.PackName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Source)
            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();

        var packs = items
            .GroupBy(i => i.PackId, StringComparer.OrdinalIgnoreCase)
            .Select(g =>
            {
                var first = g.First();
                var areas = g.Select(x => x.Area).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
                return new TattooPackSummary(first.PackId, first.PackName, first.Source, first.SourceMod, g.Count(), areas);
            })
            .ToList();

        sw.Stop();
        lock (_lock)
        {
            _items = items;
            _packs = packs;
            _scanMs = (int)sw.ElapsedMilliseconds;
            _indexed = true;
            _lastError = null;
        }
    }

    private static string ResolveSlaveTatsTexturePath(string raw)
    {
        string p = Mo2VfsService.NormalizePath(raw);
        if (p.StartsWith(@"textures\", StringComparison.OrdinalIgnoreCase))
            return p;
        if (p.StartsWith(@"actors\", StringComparison.OrdinalIgnoreCase))
            return @"textures\" + p;
        return $@"{SlaveTatsDir}\{p}";
    }

    private static bool ShouldSkipDds(string virtualPath)
    {
        string fn = Path.GetFileName(virtualPath).ToLowerInvariant();
        if (SkipFileNames.Contains(fn)) return true;
        foreach (var suffix in SkipFileSuffixes)
        {
            if (fn.EndsWith(suffix, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    private static string NormalizeArea(string? rawArea, string texPath, string modName)
    {
        if (!string.IsNullOrWhiteSpace(rawArea))
        {
            string a = rawArea.Trim().ToLowerInvariant();
            if (a.Contains("face") || a.Contains("head")) return "face";
            if (a.Contains("hand")) return "hands";
            if (a.Contains("foot") || a.Contains("feet")) return "feet";
            if (a.Contains("body")) return "body";
        }
        return InferAreaFromPath(texPath, modName);
    }

    private static string InferAreaFromPath(string texPath, string modName)
    {
        string combined = $"{texPath} {modName}".ToLowerInvariant();

        // Check body-specific keywords first so e.g. "Breast Veins" doesn't misclassify.
        if (ContainsAny(combined, "armpit", "breast", "belly", "chest", "back", "thigh", "hip", "pubic", "womb", "3ba", "cbbe", "\\body\\", "body_"))
            return "body";
        if (ContainsAny(combined, "\\hand", "hands", "nail", "glove", "finger", "手套", "指甲"))
            return "hands";
        if (ContainsAny(combined, "\\feet", "\\foot", "feet", "foot", "toe", "ankle", "足", "脚"))
            return "feet";
        if (ContainsAny(combined, "\\face", "face", "makeup", "blush", "lip", "eye", "brow", "freckle", "huadian", "花钿", "妆容", "面部", "脸", "眉", "唇", "fms", "koralina", "sdz21"))
            return "face";
        return "body";
    }

    private static bool ContainsAny(string haystack, params string[] needles)
    {
        foreach (var n in needles)
            if (haystack.Contains(n, StringComparison.Ordinal)) return true;
        return false;
    }

    private static string? GetStringProp(JsonElement obj, string propName)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (string.Equals(p.Name, propName, StringComparison.OrdinalIgnoreCase) &&
                p.Value.ValueKind == JsonValueKind.String)
            {
                return p.Value.GetString();
            }
        }
        return null;
    }

    private static string? TryGetColorHex(JsonElement obj)
    {
        foreach (var p in obj.EnumerateObject())
        {
            if (!string.Equals(p.Name, "color", StringComparison.OrdinalIgnoreCase)) continue;
            if (p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt64(out long c))
            {
                int r = (int)((c >> 16) & 0xFF);
                int g = (int)((c >> 8) & 0xFF);
                int b = (int)(c & 0xFF);
                return $"#{r:x2}{g:x2}{b:x2}";
            }
            if (p.Value.ValueKind == JsonValueKind.String)
            {
                string? s = p.Value.GetString()?.Trim();
                if (!string.IsNullOrEmpty(s) && s.StartsWith('#') && s.Length == 7)
                    return s;
            }
        }
        return null;
    }

    private static string MakeShortId(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant()[..16];
}
