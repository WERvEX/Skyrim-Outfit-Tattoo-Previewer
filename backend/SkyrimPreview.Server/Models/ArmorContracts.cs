namespace SkyrimPreview.Server.Models;

public sealed record ArmorCatalogStatus(
    bool Ready,
    int PluginCount,
    int OutfitPluginCount,
    int TotalArmors,
    int ScanMs,
    string? Error = null);

public sealed record ArmorPluginSummary(
    string PluginName,
    string ModName,
    bool IsVanilla,
    bool IsClothingMod,
    int GroupCount,
    int VariantCount,
    IReadOnlyList<string> DefaultSetFormKeys);

public sealed record ArmorPluginListResponse(
    ArmorCatalogStatus Status,
    IReadOnlyList<ArmorPluginSummary> Plugins);

public sealed record ArmorVariantInfo(
    string FormKey,
    string Name,
    string VariantLabel,
    uint SlotsMask,
    IReadOnlyList<string> SlotLabels,
    bool HasTxstOverrides);

public sealed record ArmorItemGroup(
    string GroupId,
    string BaseName,
    uint SlotsMask,
    IReadOnlyList<string> SlotLabels,
    string PrimaryMeshPath,
    IReadOnlyList<ArmorVariantInfo> Variants);

public sealed record ArmorPluginDetail(
    string PluginName,
    string ModName,
    IReadOnlyList<ArmorItemGroup> Groups,
    IReadOnlyList<string> DefaultSetFormKeys);

public sealed record ShapeTextureOverride(
    string ShapeName,
    int ShapeIndex,
    string? DiffusePath,
    string? NormalPath,
    string? GlowPath,
    string? AlphaMaskPath,
    string? EnvironmentMaskPath);

public sealed record ResolvedArmatureMesh(
    string NifPath,
    uint SlotsMask,
    IReadOnlyList<ShapeTextureOverride> Overrides);
