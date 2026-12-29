namespace SkyrimPreview.Server.Models;

public sealed record TattooCatalogStatus(
    bool Ready,
    int PackCount,
    int TotalItems,
    int SlaveTatsCount,
    int RaceMenuCount,
    int ScanMs,
    string? Error = null);

public sealed record TattooPackSummary(
    string Id,
    string Name,
    string Source,
    string SourceMod,
    int ItemCount,
    IReadOnlyList<string> Areas);

public sealed record TattooItemInfo(
    string Id,
    string Name,
    string PackId,
    string PackName,
    string Source,
    string SourceMod,
    string Area,
    string TexturePath,
    string? DefaultColorHex);

public sealed record TattooPackListResponse(
    TattooCatalogStatus Status,
    IReadOnlyList<TattooPackSummary> Packs);

public sealed record TattooItemListResponse(
    TattooCatalogStatus Status,
    int TotalMatched,
    int Page,
    int PageSize,
    IReadOnlyList<TattooItemInfo> Items);
