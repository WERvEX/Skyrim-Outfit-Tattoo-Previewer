using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkyrimPreview.Server.Models;

public sealed record StatusResponse(
    bool NeedsSetup,
    bool CanBrowseFolder,
    string ActiveProfile,
    IReadOnlyList<string> AvailableProfiles,
    int ActiveModCount,
    int BsaCount,
    string DefaultPreset,
    int PresetCount,
    string? DefaultHairPath,
    string SkeletonPath,
    string Mo2Root,
    string GameDataDir,
    string CacheDir,
    bool ReadOnlyMode);

public sealed record ConfigInspectRequest(string? Mo2Root, string? GameDataDir);

public sealed record ConfigInspectResult(
    string Mo2Root,
    bool Mo2RootValid,
    bool HasModOrganizerIni,
    bool HasModsDir,
    bool HasProfilesDir,
    IReadOnlyList<string> Profiles,
    string DetectedProfile,
    string DetectedGameDataDir,
    bool GameDataValid,
    bool HasSkyrimEsm,
    int ModCount,
    string Message);

public sealed record ConfigApplyRequest(
    string Mo2Root,
    string GameDataDir,
    string DefaultProfile,
    string? DefaultPreset);

public sealed record BrowseFolderRequest(string? Title, string? InitialPath);

public sealed record SwitchProfileRequest(string Profile);

public sealed record PresetSummary(
    string Id,
    string Name,
    string Set,
    int SliderCount,
    bool IsDefault);

public sealed record CharacterPartInfo(
    string Id,
    string Label,
    string Category,
    string MeshPath,
    bool VisibleByDefault,
    string? FallbackDiffusePath = null,
    string? TintHex = null,
    bool IsHair = false);

public sealed record HairOptionInfo(
    string Name,
    string MeshPath,
    string SourceMod);

public sealed record BaseCharacterResponse(
    string Profile,
    string DefaultPreset,
    IReadOnlyList<CharacterPartInfo> Parts,
    IReadOnlyList<HairOptionInfo> HairOptions);

public sealed record FacePresetSummary(
    string Id,
    string Name,
    string SourceMod,
    string NifPath,
    string? TintMaskPath,
    float? JslotWeight,
    string? HairColorHex);

public sealed class ShapeHeader
{
    public required string Name { get; set; }
    public int VertexCount { get; set; }
    public int IndexCount { get; set; }
    public int PositionOffset { get; set; }
    public int NormalOffset { get; set; }
    public int UvOffset { get; set; }
    public int IndexOffset { get; set; }

    public string? DiffusePath { get; set; }
    public string? NormalPath { get; set; }
    public bool ModelSpaceNormal { get; set; }
    public string? EnvironmentMaskPath { get; set; }
    public float[]? EmissiveRgb { get; set; }
    public float EmissiveStrength { get; set; }
    public string? GlowPath { get; set; }
    public string? SpecularPath { get; set; }
    public string? TintMaskPath { get; set; }
    public string? AlphaMaskPath { get; set; }
    public string? SkinZone { get; set; }

    public bool IsSkin { get; set; }
    public bool IsHair { get; set; }
    public bool IsHairAccessory { get; set; }
    public bool IsEye { get; set; }
    public bool DoubleSided { get; set; }
    public bool AlphaTest { get; set; }
    public float AlphaThreshold { get; set; } = 0.5f;
    public bool AlphaBlend { get; set; }
    public float Opacity { get; set; } = 1.0f;
    public bool? DepthWriteOverride { get; set; }
    public int RenderOrder { get; set; }
    public float Glossiness { get; set; } = 32f;
    public float SpecularStrength { get; set; } = 0.3f;
    public bool HasEnvMap { get; set; }
    public float EnvMapScale { get; set; } = 1.0f;
    public string? TintHex { get; set; }
    public float[]? TintRgb { get; set; }
    public int AppliedMorphCount { get; set; }
    public bool Skinned { get; set; }
}

public sealed class MeshBundleHeader
{
    public required string MeshPath { get; set; }
    public string Source { get; set; } = "";
    public string? Preset { get; set; }
    public float Weight { get; set; } = 100f;
    public bool UsedWeightInterpolation { get; set; }
    public string? TriPath { get; set; }
    public int TotalAppliedMorphs { get; set; }
    public float HhOffset { get; set; }
    public uint SlotsMask { get; set; }
    public float[] BoundsMin { get; set; } = [0, 0, 0];
    public float[] BoundsMax { get; set; } = [0, 0, 0];
    public List<ShapeHeader> Shapes { get; set; } = [];
}

public static class BinaryMeshSerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static byte[] Pack(
        MeshBundleHeader header,
        IReadOnlyList<(float[] Positions, float[] Normals, float[] Uvs, uint[] Indices)> buffers)
    {
        // Compute byte offsets relative to the start of the binary payload (after header).
        int cursor = 0;
        for (int i = 0; i < header.Shapes.Count; i++)
        {
            var sh = header.Shapes[i];
            var buf = buffers[i];
            sh.VertexCount = buf.Positions.Length / 3;
            sh.IndexCount = buf.Indices.Length;

            sh.PositionOffset = cursor;
            cursor += buf.Positions.Length * sizeof(float);

            sh.NormalOffset = cursor;
            cursor += buf.Normals.Length * sizeof(float);

            sh.UvOffset = cursor;
            cursor += buf.Uvs.Length * sizeof(float);

            sh.IndexOffset = cursor;
            cursor += buf.Indices.Length * sizeof(uint);
        }

        byte[] jsonBytes = JsonSerializer.SerializeToUtf8Bytes(header, JsonOptions);
        // Align payload start to 4 bytes (already naturally 4-byte aligned because prefix is uint32,
        // pad JSON with ASCII spaces if needed so typed array views in JS are always 4-byte aligned).
        int jsonPaddedLen = (jsonBytes.Length + 3) & ~3;
        byte[] packet = new byte[4 + jsonPaddedLen + cursor];

        BitConverter.TryWriteBytes(packet.AsSpan(0, 4), (uint)jsonPaddedLen);
        jsonBytes.CopyTo(packet.AsSpan(4, jsonBytes.Length));
        for (int i = jsonBytes.Length; i < jsonPaddedLen; i++)
            packet[4 + i] = (byte)' ';

        int dataBase = 4 + jsonPaddedLen;
        for (int i = 0; i < buffers.Count; i++)
        {
            var sh = header.Shapes[i];
            var buf = buffers[i];
            Buffer.BlockCopy(buf.Positions, 0, packet, dataBase + sh.PositionOffset, buf.Positions.Length * sizeof(float));
            Buffer.BlockCopy(buf.Normals, 0, packet, dataBase + sh.NormalOffset, buf.Normals.Length * sizeof(float));
            Buffer.BlockCopy(buf.Uvs, 0, packet, dataBase + sh.UvOffset, buf.Uvs.Length * sizeof(float));
            Buffer.BlockCopy(buf.Indices, 0, packet, dataBase + sh.IndexOffset, buf.Indices.Length * sizeof(uint));
        }

        return packet;
    }
}
