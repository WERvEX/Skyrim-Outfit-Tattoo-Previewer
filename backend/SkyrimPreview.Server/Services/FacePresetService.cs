using System.Text.Json;
using SkyrimPreview.Server.Models;

namespace SkyrimPreview.Server.Services;

public sealed class FacePresetService
{
    private const string CharGenDir = @"skse\plugins\chargen";
    private const string CharGenPresetsDir = @"skse\plugins\chargen\presets";

    private readonly Mo2VfsService _vfs;
    private string _preferredName;
    private readonly object _lock = new();
    private Dictionary<string, FacePresetSummary> _presets = new(StringComparer.OrdinalIgnoreCase);

    public FacePresetService(Mo2VfsService vfs, string preferredName = "")
    {
        _vfs = vfs;
        _preferredName = preferredName ?? "";
        Reload();
    }

    public int Count
    {
        get { lock (_lock) return _presets.Count; }
    }

    public void Reload(string? preferredName = null)
    {
        if (preferredName != null)
            _preferredName = preferredName.Trim();
        var loaded = new Dictionary<string, FacePresetSummary>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in _vfs.EnumerateLooseFiles(CharGenDir, "*.nif", recursive: false))
        {
            string stem = Path.GetFileNameWithoutExtension(entry.FullPath);
            if (string.IsNullOrWhiteSpace(stem)) continue;

            // Skip broken double-extension exports such as "dksrudWlsEksu.nif.nif".
            if (stem.EndsWith(".nif", StringComparison.OrdinalIgnoreCase))
                continue;

            // Highest MO2 priority wins for duplicate preset stems.
            if (loaded.ContainsKey(stem))
                continue;

            string tintCandidate = $@"{CharGenDir}\{stem}.dds";
            string? tintMaskPath = _vfs.Exists(tintCandidate) ? Mo2VfsService.NormalizePath(tintCandidate) : null;

            string jslotCandidate = $@"{CharGenPresetsDir}\{stem}.jslot";
            float? jslotWeight = null;
            string? hairColorHex = null;
            if (_vfs.TryOpenRead(jslotCandidate, out var jStream, out _) && jStream != null)
            {
                using (jStream)
                {
                    TryParseJslotActor(jStream, out jslotWeight, out hairColorHex);
                }
            }

            loaded[stem] = new FacePresetSummary(
                Id: stem,
                Name: stem,
                SourceMod: entry.ModName,
                NifPath: entry.VirtualPath,
                TintMaskPath: tintMaskPath,
                JslotWeight: jslotWeight,
                HairColorHex: hairColorHex);
        }

        lock (_lock)
        {
            _presets = loaded;
        }
    }

    public IReadOnlyList<FacePresetSummary> ListPresets()
    {
        lock (_lock)
        {
            return _presets.Values
                .OrderByDescending(p => string.Equals(p.Id, _preferredName, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(p => string.Equals(p.SourceMod, "overwrite", StringComparison.OrdinalIgnoreCase))
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    public FacePresetSummary? GetPreset(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_lock)
        {
            return _presets.GetValueOrDefault(id.Trim());
        }
    }

    private static void TryParseJslotActor(Stream stream, out float? weight, out string? hairColorHex)
    {
        weight = null;
        hairColorHex = null;
        try
        {
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("actor", out var actor) || actor.ValueKind != JsonValueKind.Object)
                return;

            if (actor.TryGetProperty("weight", out var wEl) && wEl.TryGetSingle(out float w))
                weight = Math.Clamp(w, 0f, 100f);

            if (actor.TryGetProperty("hairColor", out var cEl) && cEl.TryGetInt64(out long c))
            {
                // RaceMenu stores hairColor as 0xRRGGBB integer (or ARGB).
                int r = (int)((c >> 16) & 0xFF);
                int g = (int)((c >> 8) & 0xFF);
                int b = (int)(c & 0xFF);
                hairColorHex = $"#{r:x2}{g:x2}{b:x2}";
            }
        }
        catch
        {
            // Ignore malformed jslot metadata.
        }
    }
}
