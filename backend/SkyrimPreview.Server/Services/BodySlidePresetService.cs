using System.Globalization;
using System.Xml.Linq;
using SkyrimPreview.Server.Models;

namespace SkyrimPreview.Server.Services;

public sealed class BodySlidePreset
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Set { get; init; } = "";
    public string SourcePath { get; init; } = "";
    public Dictionary<string, float> Small { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, float> Big { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public int SliderCount => new HashSet<string>(Small.Keys, StringComparer.OrdinalIgnoreCase)
        .Union(Big.Keys, StringComparer.OrdinalIgnoreCase)
        .Count();

    public float GetFactor(string sliderName, float weight01)
    {
        float s = Small.GetValueOrDefault(sliderName, 0f);
        float b = Big.GetValueOrDefault(sliderName, 0f);
        return ((1f - weight01) * s + weight01 * b) / 100f;
    }
}

public sealed class BodySlidePresetService
{
    private const string PresetsVirtualDir = @"calientetools\bodyslide\sliderpresets";
    private readonly Mo2VfsService _vfs;
    private string _defaultPresetName;
    private readonly object _lock = new();
    private Dictionary<string, BodySlidePreset> _presets = new(StringComparer.OrdinalIgnoreCase);
    private string _defaultPresetId = "";

    public BodySlidePresetService(Mo2VfsService vfs, string defaultPresetName)
    {
        _vfs = vfs;
        _defaultPresetName = defaultPresetName ?? "";
        Reload();
    }

    public string DefaultPresetId
    {
        get { lock (_lock) return _defaultPresetId; }
    }

    public int PresetCount
    {
        get { lock (_lock) return _presets.Count; }
    }

    public void Reload(string? preferredName = null)
    {
        if (preferredName != null)
            _defaultPresetName = preferredName.Trim();
        var loaded = new Dictionary<string, BodySlidePreset>(StringComparer.OrdinalIgnoreCase);
        // Enumerate lowest-to-highest? Mo2VfsService returns highest-priority first, so keep first seen per filename.
        var xmlFiles = _vfs.EnumerateLooseFiles(PresetsVirtualDir, "*.xml", recursive: false);
        foreach (var entry in xmlFiles)
        {
            try
            {
                using var fs = new FileStream(entry.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                var doc = XDocument.Load(fs);
                var root = doc.Root;
                if (root == null) continue;

                foreach (var presetEl in root.Elements("Preset"))
                {
                    var name = (string?)presetEl.Attribute("name");
                    if (string.IsNullOrWhiteSpace(name)) continue;

                    var set = (string?)presetEl.Attribute("set") ?? "";
                    var small = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
                    var big = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);

                    foreach (var sliderEl in presetEl.Elements("SetSlider"))
                    {
                        var sliderName = (string?)sliderEl.Attribute("name");
                        var size = (string?)sliderEl.Attribute("size");
                        var valStr = (string?)sliderEl.Attribute("value");
                        if (string.IsNullOrWhiteSpace(sliderName) ||
                            !float.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out float val))
                        {
                            continue;
                        }

                        if (string.Equals(size, "small", StringComparison.OrdinalIgnoreCase))
                            small[sliderName] = val;
                        else if (string.Equals(size, "big", StringComparison.OrdinalIgnoreCase))
                            big[sliderName] = val;
                    }

                    // Keep highest-priority entry if duplicate preset names exist.
                    if (!loaded.ContainsKey(name))
                    {
                        loaded[name] = new BodySlidePreset
                        {
                            Id = name,
                            Name = name,
                            Set = set,
                            SourcePath = $"{entry.ModName} -> {entry.VirtualPath}",
                            Small = small,
                            Big = big
                        };
                    }
                }
            }
            catch
            {
                // Skip malformed preset XMLs without breaking startup.
            }
        }

        string defId = "";
        if (loaded.ContainsKey(_defaultPresetName))
            defId = _defaultPresetName;
        else if (loaded.Count > 0)
            defId = loaded.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).First();

        lock (_lock)
        {
            _presets = loaded;
            _defaultPresetId = defId;
        }
    }

    public IReadOnlyList<PresetSummary> ListPresets()
    {
        lock (_lock)
        {
            return _presets.Values
                .OrderByDescending(p => string.Equals(p.Id, _defaultPresetId, StringComparison.OrdinalIgnoreCase))
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .Select(p => new PresetSummary(
                    p.Id,
                    p.Name,
                    p.Set,
                    p.SliderCount,
                    string.Equals(p.Id, _defaultPresetId, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }

    public BodySlidePreset? GetPreset(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        lock (_lock)
        {
            return _presets.GetValueOrDefault(id.Trim());
        }
    }
}
