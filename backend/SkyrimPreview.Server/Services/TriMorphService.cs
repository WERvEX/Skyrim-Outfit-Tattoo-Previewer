using System.Collections.Concurrent;
using System.Numerics;
using System.Text;

namespace SkyrimPreview.Server.Services;

public sealed class TriMorphDelta
{
    public required string MorphName { get; init; }
    public required ushort[] VertexIndices { get; init; }
    public required float[] Deltas { get; init; } // flat dx, dy, dz
}

public sealed class TriMorphFile
{
    public required string VirtualPath { get; init; }
    public Dictionary<string, List<TriMorphDelta>> Shapes { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed class TriMorphService
{
    private readonly Mo2VfsService _vfs;
    private volatile ConcurrentDictionary<string, TriMorphFile?> _cache = new(StringComparer.OrdinalIgnoreCase);

    public TriMorphService(Mo2VfsService vfs)
    {
        _vfs = vfs;
    }

    public void ClearCache() => _cache = new(StringComparer.OrdinalIgnoreCase);

    public TriMorphFile? LoadTri(string virtualPath)
    {
        var norm = Mo2VfsService.NormalizePath(virtualPath);
        if (string.IsNullOrEmpty(norm)) return null;
        return _cache.GetOrAdd(norm, LoadTriUncached);
    }

    private TriMorphFile? LoadTriUncached(string normalizedPath)
    {
        if (!_vfs.TryOpenRead(normalizedPath, out var stream, out _) || stream == null)
            return null;

        using (stream)
        {
            try
            {
                using var ms = new MemoryStream();
                stream.CopyTo(ms);
                var data = ms.ToArray();
                if (data.Length < 6) return null;

                // BodySlide TRIP magic is "PIRT" (0x50 0x49 0x52 0x54).
                if (data[0] != (byte)'P' || data[1] != (byte)'I' || data[2] != (byte)'R' || data[3] != (byte)'T')
                    return null;

                int pos = 4;
                ushort shapeCount = BitConverter.ToUInt16(data, pos);
                pos += 2;

                var tri = new TriMorphFile { VirtualPath = normalizedPath };
                for (int s = 0; s < shapeCount; s++)
                {
                    if (pos >= data.Length) break;
                    int shapeNameLen = data[pos++];
                    if (pos + shapeNameLen + 2 > data.Length) break;
                    string shapeName = Encoding.UTF8.GetString(data, pos, shapeNameLen);
                    pos += shapeNameLen;

                    ushort morphCount = BitConverter.ToUInt16(data, pos);
                    pos += 2;

                    var morphs = new List<TriMorphDelta>(morphCount);
                    for (int m = 0; m < morphCount; m++)
                    {
                        if (pos >= data.Length) break;
                        int morphNameLen = data[pos++];
                        if (pos + morphNameLen + 6 > data.Length) break;
                        string morphName = Encoding.UTF8.GetString(data, pos, morphNameLen);
                        pos += morphNameLen;

                        float scale = BitConverter.ToSingle(data, pos);
                        pos += 4;
                        ushort vertCount = BitConverter.ToUInt16(data, pos);
                        pos += 2;

                        int byteLen = vertCount * 8;
                        if (pos + byteLen > data.Length) break;

                        var indices = new ushort[vertCount];
                        var deltas = new float[vertCount * 3];
                        for (int k = 0; k < vertCount; k++)
                        {
                            int entry = pos + k * 8;
                            indices[k] = BitConverter.ToUInt16(data, entry);
                            short dx = BitConverter.ToInt16(data, entry + 2);
                            short dy = BitConverter.ToInt16(data, entry + 4);
                            short dz = BitConverter.ToInt16(data, entry + 6);
                            deltas[k * 3] = dx * scale;
                            deltas[k * 3 + 1] = dy * scale;
                            deltas[k * 3 + 2] = dz * scale;
                        }
                        pos += byteLen;

                        morphs.Add(new TriMorphDelta
                        {
                            MorphName = morphName,
                            VertexIndices = indices,
                            Deltas = deltas
                        });
                    }

                    tri.Shapes[shapeName] = morphs;
                }

                // Trailing UV morph section (if any) is intentionally ignored.
                return tri;
            }
            catch
            {
                return null;
            }
        }
    }

    public static int ApplyMorphs(
        Vector3[] vertices,
        TriMorphFile tri,
        string shapeName,
        BodySlidePreset preset,
        float weight01)
    {
        if (!tri.Shapes.TryGetValue(shapeName, out var morphs))
        {
            // Fallback match ignoring numeric suffixes like ":0" or whitespace differences.
            var match = tri.Shapes.FirstOrDefault(kv =>
                string.Equals(kv.Key.Trim(), shapeName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                shapeName.StartsWith(kv.Key, StringComparison.OrdinalIgnoreCase));
            morphs = match.Value;
            if (morphs == null) return 0;
        }

        int applied = 0;
        int vertLen = vertices.Length;
        foreach (var morph in morphs)
        {
            float factor = preset.GetFactor(morph.MorphName, weight01);
            if (MathF.Abs(factor) < 1e-5f) continue;

            var idxs = morph.VertexIndices;
            var d = morph.Deltas;
            for (int k = 0; k < idxs.Length; k++)
            {
                int vi = idxs[k];
                if ((uint)vi >= (uint)vertLen) continue;
                int o = k * 3;
                vertices[vi].X += d[o] * factor;
                vertices[vi].Y += d[o + 1] * factor;
                vertices[vi].Z += d[o + 2] * factor;
            }
            applied++;
        }

        return applied;
    }
}
