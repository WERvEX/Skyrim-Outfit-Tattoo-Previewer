using System.Diagnostics;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Binary.Parameters;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;
using Mutagen.Bethesda.Strings.DI;
using SkyrimPreview.Server.Models;

namespace SkyrimPreview.Server.Services;

public sealed class ArmorCatalogService
{
    private static readonly BinaryReadParameters ReadParams = new()
    {
        StringsParam = new StringsReadParameters
        {
            TargetLanguage = Language.Chinese,
            NonLocalizedEncodingOverride = MutagenEncoding._utf8
        }
    };

    private static readonly HashSet<string> VanillaPlugins = new(StringComparer.OrdinalIgnoreCase)
    {
        "Skyrim.esm", "Update.esm", "Dawnguard.esm", "HearthFires.esm", "Dragonborn.esm"
    };

    private static readonly FormKey DefaultRaceKey = FormKey.Factory("000019:Skyrim.esm");

    private static readonly string[] ClothingKeywords =
    [
        "服装", "高跟", "饰品", "装备", "衣装", "armor", "outfit", "clothes", "clothing",
        "3ba", "cbbe", "heel", "liltoon", "cosplay", "dress", "bikini", "lingerie",
        "maid", "bunny", "suit", "set", "pack", "garment", "wear", "stocking", "boots"
    ];

    private static readonly (uint Bit, string Label)[] SlotLabelsMap =
    [
        (1u << 0, "头部"),   // 30 Head
        (1u << 1, "发型"),   // 31 Hair
        (1u << 2, "身体"),   // 32 Body
        (1u << 3, "手部"),   // 33 Hands
        (1u << 4, "前臂"),   // 34 Forearms
        (1u << 5, "项链"),   // 35 Amulet
        (1u << 6, "戒指"),   // 36 Ring
        (1u << 7, "脚部"),   // 37 Feet
        (1u << 8, "小腿"),   // 38 Calves
        (1u << 9, "盾牌"),   // 39 Shield
        (1u << 10, "尾巴"),  // 40 Tail
        (1u << 11, "长发"),  // 41 LongHair
        (1u << 12, "头环"),  // 42 Circlet
        (1u << 13, "耳朵"),  // 43 Ears
        (1u << 14, "面罩"),  // 44
        (1u << 15, "颈饰"),  // 45
        (1u << 16, "披风"),  // 46
        (1u << 17, "背饰"),  // 47
        (1u << 18, "腰饰"),  // 48
        (1u << 19, "骨盆"),  // 49
        (1u << 20, "头部饰品"), // 50
        (1u << 21, "面部"),  // 51
        (1u << 22, "胸饰"),  // 52
        (1u << 23, "腹饰"),  // 53
        (1u << 24, "腿饰"),  // 54
        (1u << 25, "外套"),  // 55
        (1u << 26, "外衣"),  // 56
        (1u << 27, "肩甲"),  // 57
        (1u << 28, "大腿"),  // 58
        (1u << 29, "手臂"),  // 59
        (1u << 30, "其他"),  // 60
        (1u << 31, "FX")     // 61
    ];

    private sealed record TxstEntry(string? Diffuse, string? Normal, string? Glow, string? EnvMask);

    private sealed record AltTexEntry(string Name, int Index, FormKey TxstKey);

    private sealed record ArmaEntry(
        string? FemaleModelPath,
        string? MaleModelPath,
        uint SlotsMask,
        FormKey? RaceKey,
        List<AltTexEntry> FemaleAltTex);

    private sealed record ArmoEntry(
        FormKey FormKey,
        string EditorId,
        string Name,
        uint SlotsMask,
        List<FormKey> ArmatureKeys,
        FormKey? TemplateArmorKey,
        bool NonPlayable,
        string DefiningPlugin,
        string DisplayModName);

    private sealed record ResolvedArmoRecord(
        ArmoEntry Entry,
        List<ResolvedArmatureMesh> Meshes,
        bool HasTxstOverrides,
        string PrimaryMeshPath,
        string MeshSignature);

    private readonly Mo2VfsService _vfs;
    private readonly object _lock = new();
    private bool _indexed;
    private Task? _indexTask;
    private string? _lastError;
    private int _scanMs;
    private int _pluginCount;

    private Dictionary<string, ResolvedArmoRecord> _byFormKey = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, ArmorPluginDetail> _pluginDetails = new(StringComparer.OrdinalIgnoreCase);
    private List<ArmorPluginSummary> _pluginSummaries = [];

    public ArmorCatalogService(Mo2VfsService vfs)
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
            _pluginCount = 0;
            _byFormKey.Clear();
            _pluginDetails.Clear();
            _pluginSummaries.Clear();
        }
    }

    public ArmorCatalogStatus GetStatus()
    {
        lock (_lock)
        {
            int outfitCount = _pluginSummaries.Count(p => p.IsClothingMod);
            return new ArmorCatalogStatus(_indexed, _pluginCount, outfitCount, _byFormKey.Count, _scanMs, _lastError);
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

    public ArmorPluginListResponse ListPlugins(string? filter, string? query, string? scope)
    {
        EnsureIndexed();
        lock (_lock)
        {
            IEnumerable<ArmorPluginSummary> items = _pluginSummaries;
            if (string.Equals(filter, "clothing", StringComparison.OrdinalIgnoreCase))
                items = items.Where(p => p.IsClothingMod);

            if (!string.IsNullOrWhiteSpace(query))
            {
                string q = query.Trim();
                items = items.Where(p =>
                    (scope is not ("tag" or "plugin") && p.ModName.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                    (scope == "plugin" || scope == null || scope == "all") && p.PluginName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    scope is not ("mod" or "plugin") && (_pluginDetails.TryGetValue(p.PluginName, out var detail) &&
                     detail.Groups.Any(g =>
                         g.BaseName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                         g.SlotLabels.Any(label => label.Contains(q, StringComparison.OrdinalIgnoreCase)) ||
                         g.Variants.Any(v => v.Name.Contains(q, StringComparison.OrdinalIgnoreCase)))));
            }

            var list = items.ToList();
            var status = new ArmorCatalogStatus(_indexed, _pluginCount, _pluginSummaries.Count(p => p.IsClothingMod), _byFormKey.Count, _scanMs, _lastError);
            return new ArmorPluginListResponse(status, list);
        }
    }

    public ArmorPluginDetail? GetPluginDetail(string pluginName)
    {
        EnsureIndexed();
        lock (_lock)
        {
            return _pluginDetails.GetValueOrDefault(pluginName);
        }
    }

    public (uint SlotsMask, IReadOnlyList<ResolvedArmatureMesh> Meshes)? GetResolvedArmo(string formKeyStr)
    {
        EnsureIndexed();
        lock (_lock)
        {
            if (!_byFormKey.TryGetValue(formKeyStr.Trim(), out var rec))
                return null;
            return (rec.Entry.SlotsMask, rec.Meshes);
        }
    }

    private void BuildIndex()
    {
        var sw = Stopwatch.StartNew();
        var order = _vfs.GetDisplayOrder();
        var loadOrder = _vfs.GetEnabledPluginLoadOrder();

        var txstMap = new Dictionary<FormKey, TxstEntry>();
        var armaMap = new Dictionary<FormKey, ArmaEntry>();
        var armoMap = new Dictionary<FormKey, ArmoEntry>();
        var pluginOriginMod = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (pluginName, ownerMod, physicalPath) in loadOrder)
        {
            if (!pluginOriginMod.ContainsKey(pluginName))
                pluginOriginMod[pluginName] = ownerMod;

            try
            {
                using var mod = SkyrimMod.CreateFromBinaryOverlay(ModPath.FromPath(physicalPath), SkyrimRelease.SkyrimSE, ReadParams);

                foreach (var txst in mod.TextureSets)
                {
                    txstMap[txst.FormKey] = new TxstEntry(
                        NormalizeTexGivenPath(txst.Diffuse?.GivenPath),
                        NormalizeTexGivenPath(txst.NormalOrGloss?.GivenPath),
                        NormalizeTexGivenPath(txst.GlowOrDetailMap?.GivenPath),
                        NormalizeTexGivenPath(txst.EnvironmentMaskOrSubsurfaceTint?.GivenPath));
                }

                foreach (var arma in mod.ArmorAddons)
                {
                    var altTex = new List<AltTexEntry>();
                    var fAlts = arma.WorldModel?.Female?.AlternateTextures;
                    if (fAlts != null)
                    {
                        foreach (var at in fAlts)
                        {
                            if (!at.NewTexture.IsNull)
                                altTex.Add(new AltTexEntry(at.Name ?? "", at.Index, at.NewTexture.FormKey));
                        }
                    }

                    uint slots = arma.BodyTemplate != null
                        ? (uint)arma.BodyTemplate.FirstPersonFlags
                        : 0u;
                    FormKey? raceKey = !arma.Race.IsNull ? arma.Race.FormKey : null;

                    armaMap[arma.FormKey] = new ArmaEntry(
                        NormalizeMeshGivenPath(arma.WorldModel?.Female?.File.GivenPath),
                        NormalizeMeshGivenPath(arma.WorldModel?.Male?.File.GivenPath),
                        slots,
                        raceKey,
                        altTex);
                }

                foreach (var armo in mod.Armors)
                {
                    string editorId = armo.EditorID ?? "";
                    string name = SafeReadArmorName(armo, editorId);
                    uint slots = armo.BodyTemplate != null
                        ? (uint)armo.BodyTemplate.FirstPersonFlags
                        : 0u;

                    var armatureKeys = new List<FormKey>();
                    foreach (var aa in armo.Armature)
                    {
                        if (!aa.IsNull)
                            armatureKeys.Add(aa.FormKey);
                    }

                    FormKey? templateKey = !armo.TemplateArmor.IsNull ? armo.TemplateArmor.FormKey : null;
                    bool nonPlayable = armo.MajorFlags.HasFlag(Armor.MajorFlag.NonPlayable);
                    string definingPlugin = armo.FormKey.ModKey.FileName.String;
                    string displayMod = pluginOriginMod.GetValueOrDefault(definingPlugin, ownerMod);

                    armoMap[armo.FormKey] = new ArmoEntry(
                        armo.FormKey,
                        editorId,
                        name,
                        slots,
                        armatureKeys,
                        templateKey,
                        nonPlayable,
                        definingPlugin,
                        displayMod);
                }
            }
            catch
            {
                // Skip unreadable/corrupt plugins without aborting catalog indexing.
            }
        }

        // Resolve playable female armatures for each ARMO.
        var existsCache = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool VfsExistsCached(string path)
        {
            if (existsCache.TryGetValue(path, out bool ok)) return ok;
            ok = _vfs.Exists(path);
            existsCache[path] = ok;
            return ok;
        }

        var resolvedByKey = new Dictionary<string, ResolvedArmoRecord>(StringComparer.OrdinalIgnoreCase);
        var byPlugin = new Dictionary<string, List<ResolvedArmoRecord>>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in armoMap.Values)
        {
            if (entry.NonPlayable) continue;

            var armatureKeys = ResolveArmatureKeys(entry, armoMap);
            if (armatureKeys.Count == 0) continue;

            var candidateArmas = new List<ArmaEntry>();
            foreach (var ak in armatureKeys)
            {
                if (armaMap.TryGetValue(ak, out var arma))
                    candidateArmas.Add(arma);
            }
            if (candidateArmas.Count == 0) continue;

            // Prefer DefaultRace / null race armatures to avoid beast/creature duplicates.
            var preferredArmas = candidateArmas.Where(a => a.RaceKey == null || a.RaceKey.Value == DefaultRaceKey).ToList();
            var finalArmas = preferredArmas.Count > 0 ? preferredArmas : candidateArmas;

            var meshes = new List<ResolvedArmatureMesh>();
            var seenMeshKey = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasTxst = false;

            foreach (var arma in finalArmas)
            {
                string? nifPath = arma.FemaleModelPath;
                if (string.IsNullOrEmpty(nifPath) || !VfsExistsCached(nifPath))
                {
                    if (!string.IsNullOrEmpty(arma.MaleModelPath) && VfsExistsCached(arma.MaleModelPath))
                        nifPath = arma.MaleModelPath;
                    else
                        continue;
                }

                var overrides = new List<ShapeTextureOverride>();
                foreach (var at in arma.FemaleAltTex)
                {
                    if (!txstMap.TryGetValue(at.TxstKey, out var tx)) continue;
                    string? alphaMask = null;
                    if (!string.IsNullOrEmpty(tx.EnvMask) &&
                        tx.EnvMask.Replace("_", "").Contains("alphamask", StringComparison.OrdinalIgnoreCase))
                    {
                        alphaMask = tx.EnvMask;
                    }
                    overrides.Add(new ShapeTextureOverride(at.Name, at.Index, tx.Diffuse, tx.Normal, tx.Glow, alphaMask,
                        alphaMask == null ? tx.EnvMask : null));
                    hasTxst = true;
                }

                string dedupKey = System.Text.Json.JsonSerializer.Serialize(new { nifPath, arma.SlotsMask, overrides });
                if (seenMeshKey.Add(dedupKey))
                {
                    meshes.Add(new ResolvedArmatureMesh(nifPath, arma.SlotsMask, overrides));
                }
            }

            if (meshes.Count == 0) continue;

            string primaryMesh = meshes[0].NifPath;
            string meshSig = string.Join("|", meshes.Select(m => m.NifPath).OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
            string fkStr = entry.FormKey.ToString();

            var rec = new ResolvedArmoRecord(entry, meshes, hasTxst, primaryMesh, meshSig);
            resolvedByKey[fkStr] = rec;

            if (!byPlugin.TryGetValue(entry.DefiningPlugin, out var plist))
            {
                plist = [];
                byPlugin[entry.DefiningPlugin] = plist;
            }
            plist.Add(rec);
        }

        // Group TXST variants within each defining plugin.
        var details = new Dictionary<string, ArmorPluginDetail>(StringComparer.OrdinalIgnoreCase);
        var summaries = new List<ArmorPluginSummary>();

        foreach (var (pluginName, records) in byPlugin)
        {
            string modName = records[0].Entry.DisplayModName;
            var groups = new List<ArmorItemGroup>();

            var grouped = records.GroupBy(r => (r.MeshSignature, r.Entry.SlotsMask));
            int gid = 0;
            foreach (var grp in grouped)
            {
                var ordered = grp
                    .OrderBy(r => r.HasTxstOverrides ? 1 : 0)
                    .ThenBy(r => IsDefaultVariantName(r.Entry.Name) ? 0 : 1)
                    .ThenBy(r => r.Entry.Name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var names = ordered.Select(r => string.IsNullOrWhiteSpace(r.Entry.Name) ? r.Entry.EditorId : r.Entry.Name).ToList();
                string baseName = ordered.Count == 1 ? names[0] : ComputeCommonBaseName(names);
                var slotLabels = GetSlotLabels(grp.Key.SlotsMask);

                var variants = ordered.Select((r, idx) =>
                {
                    string fullName = names[idx];
                    string varLabel = ordered.Count == 1 ? "" : ComputeVariantLabel(fullName, baseName);
                    return new ArmorVariantInfo(
                        r.Entry.FormKey.ToString(),
                        fullName,
                        varLabel,
                        r.Entry.SlotsMask,
                        slotLabels,
                        r.HasTxstOverrides);
                }).ToList();

                groups.Add(new ArmorItemGroup(
                    GroupId: $"{pluginName}#{gid++}",
                    BaseName: baseName,
                    SlotsMask: grp.Key.SlotsMask,
                    SlotLabels: slotLabels,
                    PrimaryMeshPath: ordered[0].PrimaryMeshPath,
                    Variants: variants));
            }

            groups = groups
                .OrderBy(g => SlotSortPriority(g.SlotsMask))
                .ThenBy(g => g.BaseName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var defaultSet = ComputeDefaultSet(groups);
            bool isVanilla = VanillaPlugins.Contains(pluginName) ||
                             pluginName.StartsWith("cc", StringComparison.OrdinalIgnoreCase);
            bool hasCoreSlot = groups.Any(g => (g.SlotsMask & (0x04u | 0x08u | 0x80u)) != 0);
            bool modMatches = ClothingKeywords.Any(k =>
                modName.Contains(k, StringComparison.OrdinalIgnoreCase) ||
                pluginName.Contains(k, StringComparison.OrdinalIgnoreCase));
            bool isClothingMod = !isVanilla && (modMatches || hasCoreSlot);

            details[pluginName] = new ArmorPluginDetail(pluginName, modName, groups, defaultSet);
            summaries.Add(new ArmorPluginSummary(
                PluginName: pluginName,
                ModName: modName,
                IsVanilla: isVanilla,
                IsClothingMod: isClothingMod,
                GroupCount: groups.Count,
                VariantCount: records.Count,
                DefaultSetFormKeys: defaultSet));
        }

        summaries = summaries
            .OrderBy(s => order.GetValueOrDefault(s.ModName, int.MaxValue))
            .ThenBy(s => s.ModName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(s => s.PluginName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        sw.Stop();
        lock (_lock)
        {
            _byFormKey = resolvedByKey;
            _pluginDetails = details;
            _pluginSummaries = summaries;
            _pluginCount = loadOrder.Count;
            _scanMs = (int)sw.ElapsedMilliseconds;
            _indexed = true;
            _lastError = null;
        }
    }

    private static List<FormKey> ResolveArmatureKeys(ArmoEntry entry, Dictionary<FormKey, ArmoEntry> armoMap)
    {
        if (entry.ArmatureKeys.Count > 0) return entry.ArmatureKeys;
        var cur = entry;
        for (int depth = 0; depth < 4 && cur.TemplateArmorKey.HasValue; depth++)
        {
            if (!armoMap.TryGetValue(cur.TemplateArmorKey.Value, out var next)) break;
            if (next.ArmatureKeys.Count > 0) return next.ArmatureKeys;
            cur = next;
        }
        return [];
    }

    private static string SafeReadArmorName(IArmorGetter armo, string fallback)
    {
        try
        {
            var s = armo.Name?.String;
            return string.IsNullOrWhiteSpace(s) ? fallback : s.Trim();
        }
        catch
        {
            return fallback;
        }
    }

    private static string? NormalizeMeshGivenPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string p = Mo2VfsService.NormalizePath(raw);
        if (string.IsNullOrEmpty(p)) return null;
        if (!p.StartsWith(@"meshes\", StringComparison.OrdinalIgnoreCase))
            p = @"meshes\" + p;
        return p;
    }

    private static string? NormalizeTexGivenPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string p = Mo2VfsService.NormalizePath(raw);
        if (string.IsNullOrEmpty(p)) return null;
        if (!p.StartsWith(@"textures\", StringComparison.OrdinalIgnoreCase))
            p = @"textures\" + p;
        return p;
    }

    private static bool IsDefaultVariantName(string name) =>
        name.Contains("原色", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("基础", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("basis", StringComparison.OrdinalIgnoreCase) ||
        name.Contains("default", StringComparison.OrdinalIgnoreCase);

    private static string ComputeCommonBaseName(List<string> names)
    {
        string prefix = names[0];
        for (int i = 1; i < names.Count; i++)
        {
            int len = Math.Min(prefix.Length, names[i].Length);
            int k = 0;
            while (k < len && prefix[k] == names[i][k]) k++;
            prefix = prefix[..k];
            if (prefix.Length == 0) break;
        }

        prefix = prefix.TrimEnd(' ', '-', '_', '·', '（', '(', '[', '【', '/');
        return prefix.Length >= 2 ? prefix : names[0];
    }

    private static string ComputeVariantLabel(string fullName, string baseName)
    {
        string tail = fullName.StartsWith(baseName, StringComparison.OrdinalIgnoreCase)
            ? fullName[baseName.Length..]
            : fullName;
        tail = tail.Trim(' ', '-', '_', '·', '（', '）', '(', ')', '[', ']', '【', '】', '/');
        return string.IsNullOrWhiteSpace(tail) ? fullName : tail;
    }

    private static IReadOnlyList<string> GetSlotLabels(uint mask)
    {
        if (mask == 0) return ["无槽位"];
        var list = new List<string>(2);
        foreach (var (bit, label) in SlotLabelsMap)
        {
            if ((mask & bit) != 0)
                list.Add(label);
            if (list.Count >= 3) break;
        }
        return list.Count > 0 ? list : ["其他"];
    }

    private static int SlotSortPriority(uint mask)
    {
        if ((mask & (1u << 2)) != 0) return 0;  // Body 32
        if ((mask & (1u << 7)) != 0) return 1;  // Feet 37
        if ((mask & (1u << 3)) != 0) return 2;  // Hands 33
        if ((mask & (1u << 4)) != 0) return 3;  // Forearms 34
        if ((mask & (1u << 8)) != 0) return 4;  // Calves 38
        if ((mask & (1u << 0)) != 0 || (mask & (1u << 12)) != 0) return 5; // Head/Circlet
        if ((mask & (1u << 1)) != 0) return 6;  // Hair
        return 10;
    }

    private static List<string> ComputeDefaultSet(List<ArmorItemGroup> groups)
    {
        var chosen = new List<string>();
        uint usedSlots = 0u;
        bool pickedZeroSlot = false;

        foreach (var g in groups)
        {
            if (g.Variants.Count == 0) continue;
            if (g.SlotsMask == 0)
            {
                if (!pickedZeroSlot && chosen.Count == 0)
                {
                    chosen.Add(g.Variants[0].FormKey);
                    pickedZeroSlot = true;
                }
                continue;
            }

            // Skip hair overrides in default outfit set if we already have a nice CharGen face hair,
            // wait: keep Circlet/Accessories, only skip pure Hair slot (bit 1) when plugin is huge.
            if ((g.SlotsMask & usedSlots) != 0)
                continue;

            chosen.Add(g.Variants[0].FormKey);
            usedSlots |= g.SlotsMask;
        }

        return chosen;
    }
}
