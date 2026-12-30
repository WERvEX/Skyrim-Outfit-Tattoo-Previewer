using System.Collections.Concurrent;
using System.Numerics;
using System.Text.Json;
using nifly;
using SkyrimPreview.Server.Models;

namespace SkyrimPreview.Server.Services;

public sealed class NifMeshService
{
    public const float WorldScale = 0.015f;

    private int _cacheEpoch;
    private const int MaxMeshCacheEntries = 48;

    private readonly Mo2VfsService _vfs;
    private readonly SkeletonService _skeleton;
    private readonly TriMorphService _triMorphs;
    private readonly BodySlidePresetService _presets;
    private readonly string _tempDir;

    private sealed record LilToonMaterialHints(string Shader, string RenderType, int RenderQueue, bool? ZWrite, float? Cutoff);

    private readonly object _cacheLock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, byte[] Data)>> _meshCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<(string Key, byte[] Data)> _meshLru = new();
    private volatile ConcurrentDictionary<string, LilToonMaterialHints?> _lilToonCache = new(StringComparer.OrdinalIgnoreCase);

    public NifMeshService(
        Mo2VfsService vfs,
        SkeletonService skeleton,
        TriMorphService triMorphs,
        BodySlidePresetService presets,
        string cacheDir)
    {
        _vfs = vfs;
        _skeleton = skeleton;
        _triMorphs = triMorphs;
        _presets = presets;
        _tempDir = Path.Combine(cacheDir, "tmp");
        Directory.CreateDirectory(_tempDir);
    }

    public void ClearCache()
    {
        lock (_cacheLock)
        {
            Interlocked.Increment(ref _cacheEpoch);
            _meshCache.Clear();
            _meshLru.Clear();
        }
        _lilToonCache = new(StringComparer.OrdinalIgnoreCase);
    }

    private bool TryGetCachedPacket(string key, out byte[] data)
    {
        lock (_cacheLock)
        {
            if (_meshCache.TryGetValue(key, out var node))
            {
                _meshLru.Remove(node);
                _meshLru.AddFirst(node);
                data = node.Value.Data;
                return true;
            }
        }
        data = [];
        return false;
    }

    private void PutCachedPacket(string key, byte[] data)
    {
        // Avoid pinning huge outlier packets (>20MB) in RAM.
        if (data.Length > 20 * 1024 * 1024) return;
        lock (_cacheLock)
        {
            if (_meshCache.TryGetValue(key, out var existing))
            {
                _meshLru.Remove(existing);
                _meshCache.Remove(key);
            }
            var node = _meshLru.AddFirst((key, data));
            _meshCache[key] = node;
            while (_meshLru.Count > MaxMeshCacheEntries)
            {
                var last = _meshLru.Last;
                if (last == null) break;
                _meshLru.RemoveLast();
                _meshCache.Remove(last.Value.Key);
            }
        }
    }

    public byte[] BuildMeshPacket(
        string virtualPath,
        string? presetId,
        float weight,
        string? fallbackDiffusePath = null,
        string? overrideTintHex = null,
        string? fallbackTintMaskPath = null,
        bool disableTintMask = false)
    {
        string normPath = Mo2VfsService.NormalizePath(virtualPath);
        float weight01 = Math.Clamp(weight / 100f, 0f, 1f);
        int epoch = Volatile.Read(ref _cacheEpoch);
        var preset = _presets.GetPreset(presetId);

        string cacheKey = $"m|{epoch}|{normPath}|{preset?.Id ?? ""}|{weight:F1}|{fallbackDiffusePath ?? ""}|{overrideTintHex ?? ""}|{fallbackTintMaskPath ?? ""}|noTint:{(disableTintMask ? 1 : 0)}";
        if (TryGetCachedPacket(cacheKey, out var cached))
            return cached;

        var outHeader = new MeshBundleHeader
        {
            MeshPath = normPath,
            Preset = preset?.Id,
            Weight = weight
        };
        var buffers = new List<(float[] Positions, float[] Normals, float[] Uvs, uint[] Indices)>();
        var bMin = new System.Numerics.Vector3(float.PositiveInfinity);
        var bMax = new System.Numerics.Vector3(float.NegativeInfinity);

        bool loaded = AppendNifShapes(
            normPath,
            preset,
            weight01,
            fallbackDiffusePath,
            overrideTintHex,
            fallbackTintMaskPath,
            disableTintMask,
            txstOverrides: null,
            outHeader,
            buffers,
            ref bMin,
            ref bMax);

        if (!loaded)
            throw new FileNotFoundException($"Unable to load NIF: {virtualPath}");

        if (float.IsFinite(bMin.X))
        {
            outHeader.BoundsMin = [bMin.X, bMin.Y, bMin.Z];
            outHeader.BoundsMax = [bMax.X, bMax.Y, bMax.Z];
        }

        byte[] packed = BinaryMeshSerializer.Pack(outHeader, buffers);
        PutCachedPacket(cacheKey, packed);
        return packed;
    }

    public byte[] BuildOutfitMeshPacket(
        IReadOnlyList<ResolvedArmatureMesh> armatures,
        uint slotsMask,
        string? presetId,
        float weight)
    {
        float weight01 = Math.Clamp(weight / 100f, 0f, 1f);
        int epoch = Volatile.Read(ref _cacheEpoch);
        var preset = _presets.GetPreset(presetId);

        // Include shape index and every TXST channel, even when diffuse paths match.
        string armSig = JsonSerializer.Serialize(armatures);
        string cacheKey = $"o|{epoch}|{armSig}|{slotsMask}|{preset?.Id ?? ""}|{weight:F1}";
        if (TryGetCachedPacket(cacheKey, out var cached))
            return cached;

        var outHeader = new MeshBundleHeader
        {
            MeshPath = armatures.Count > 0 ? armatures[0].NifPath : "",
            Preset = preset?.Id,
            Weight = weight,
            SlotsMask = slotsMask
        };
        var buffers = new List<(float[] Positions, float[] Normals, float[] Uvs, uint[] Indices)>();
        var bMin = new System.Numerics.Vector3(float.PositiveInfinity);
        var bMax = new System.Numerics.Vector3(float.NegativeInfinity);
        int anyLoaded = 0;

        foreach (var arm in armatures)
        {
            string normPath = Mo2VfsService.NormalizePath(arm.NifPath);
            if (AppendNifShapes(
                normPath,
                preset,
                weight01,
                fallbackDiffusePath: null,
                overrideTintHex: null,
                fallbackTintMaskPath: null,
                disableTintMask: false,
                txstOverrides: arm.Overrides,
                outHeader,
                buffers,
                ref bMin,
                ref bMax))
            {
                anyLoaded++;
            }
        }

        if (anyLoaded == 0)
            throw new FileNotFoundException("No readable armature NIFs found for armor item.");

        if (float.IsFinite(bMin.X))
        {
            outHeader.BoundsMin = [bMin.X, bMin.Y, bMin.Z];
            outHeader.BoundsMax = [bMax.X, bMax.Y, bMax.Z];
        }

        byte[] packed = BinaryMeshSerializer.Pack(outHeader, buffers);
        PutCachedPacket(cacheKey, packed);
        return packed;
    }

    private bool AppendNifShapes(
        string normPath,
        BodySlidePreset? preset,
        float weight01,
        string? fallbackDiffusePath,
        string? overrideTintHex,
        string? fallbackTintMaskPath,
        bool disableTintMask,
        IReadOnlyList<ShapeTextureOverride>? txstOverrides,
        MeshBundleHeader outHeader,
        List<(float[] Positions, float[] Normals, float[] Uvs, uint[] Indices)> buffers,
        ref System.Numerics.Vector3 bMin,
        ref System.Numerics.Vector3 bMax)
    {
        // Determine _0 / _1 pair for smooth weight interpolation.
        string primaryPath = normPath;
        string? twinLowPath = null;
        string? twinHighPath = null;
        bool isWeightedPair = false;
        if (normPath.EndsWith("_1.nif", StringComparison.OrdinalIgnoreCase))
        {
            string low = normPath[..^6] + "_0.nif";
            if (_vfs.Exists(low))
            {
                twinLowPath = low;
                twinHighPath = normPath;
                isWeightedPair = true;
                primaryPath = weight01 <= 0.001f ? low : normPath;
            }
        }
        else if (normPath.EndsWith("_0.nif", StringComparison.OrdinalIgnoreCase))
        {
            string high = normPath[..^6] + "_1.nif";
            if (_vfs.Exists(high))
            {
                twinLowPath = normPath;
                twinHighPath = high;
                isWeightedPair = true;
                primaryPath = weight01 >= 0.999f ? high : normPath;
            }
        }

        bool useLerp = isWeightedPair && weight01 > 0.001f && weight01 < 0.999f && twinLowPath != null && twinHighPath != null;

        using var nifPrimary = LoadNif(primaryPath, out string sourceLabel);
        if (nifPrimary == null || !nifPrimary.IsValid())
            return false;

        if (string.IsNullOrEmpty(outHeader.Source))
            outHeader.Source = sourceLabel;

        NifFile? nifLow = null;
        if (useLerp)
            nifLow = LoadNif(twinLowPath!, out _);

        try
        {
            var hdr = nifPrimary.GetHeader();
            string? bodyTriPath = null;
            float hhOffset = 0f;
            bool isLilToon = false;

            // Scan extra data blocks for BODYTRI, HH_OFFSET, SDTA, lilToon.Material.
            uint numBlocks = hdr.GetNumBlocks();
            for (uint i = 0; i < numBlocks; i++)
            {
                var block = hdr.GetBlockById(i);
                if (block is NiStringExtraData sed)
                {
                    string edName = sed.name.get();
                    if (string.Equals(edName, "BODYTRI", StringComparison.OrdinalIgnoreCase))
                    {
                        string val = sed.stringData.get();
                        if (!string.IsNullOrWhiteSpace(val))
                            bodyTriPath = NormalizeTriPath(val);
                    }
                    else if (string.Equals(edName, "SDTA", StringComparison.OrdinalIgnoreCase))
                    {
                        float sdtaZ = TryParseSdtaHeightOffset(sed.stringData.get());
                        if (MathF.Abs(sdtaZ) > MathF.Abs(hhOffset))
                            hhOffset = sdtaZ;
                    }
                    else if (edName.Contains("lilToon", StringComparison.OrdinalIgnoreCase))
                    {
                        isLilToon = true;
                    }
                }
                else if (block is NiFloatExtraData fed)
                {
                    string edName = fed.name.get();
                    if (string.Equals(edName, "HH_OFFSET", StringComparison.OrdinalIgnoreCase))
                    {
                        if (MathF.Abs(fed.floatData) > MathF.Abs(hhOffset))
                            hhOffset = fed.floatData;
                    }
                }
            }

            if (MathF.Abs(hhOffset) > MathF.Abs(outHeader.HhOffset))
                outHeader.HhOffset = hhOffset;

            // Fallback sibling .tri path if BODYTRI wasn't explicitly set.
            if (bodyTriPath == null)
            {
                string stem = normPath;
                if (stem.EndsWith("_0.nif", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("_1.nif", StringComparison.OrdinalIgnoreCase))
                    stem = stem[..^6];
                else if (stem.EndsWith(".nif", StringComparison.OrdinalIgnoreCase))
                    stem = stem[..^4];
                string siblingTri = stem + ".tri";
                if (_vfs.Exists(siblingTri))
                    bodyTriPath = siblingTri;
            }

            TriMorphFile? triFile = (preset != null && bodyTriPath != null)
                ? _triMorphs.LoadTri(bodyTriPath)
                : null;

            if (triFile != null && string.IsNullOrEmpty(outHeader.TriPath))
                outHeader.TriPath = triFile.VirtualPath;

            // Index low-weight shapes for interpolation by shape name.
            Dictionary<string, System.Numerics.Vector3[]>? lowVertsByShape = null;
            if (useLerp && nifLow != null && nifLow.IsValid())
            {
                lowVertsByShape = new Dictionary<string, System.Numerics.Vector3[]>(StringComparer.OrdinalIgnoreCase);
                using var lowShapes = nifLow.GetShapes();
                for (int si = 0; si < lowShapes.Count; si++)
                {
                    var ls = lowShapes[si];
                    lowVertsByShape[ls.name.get()] = ReadShapeVertices(nifLow, ls);
                }
            }

            if (useLerp && lowVertsByShape != null)
                outHeader.UsedWeightInterpolation = true;

            bool isKnownSkinMesh = IsKnownSkinMeshPath(normPath);

            using var shapes = nifPrimary.GetShapes();
            for (int si = 0; si < shapes.Count; si++)
            {
                var shape = shapes[si];
                string shapeName = shape.name.get();

                // Skip hidden shapes, HDT-SMP collision proxies, VirtualBody, missing shaders, and 0alfa dummy meshes.
                if (ShouldSkipShape(nifPrimary, shape, shapeName))
                    continue;

                var localVerts = ReadShapeVertices(nifPrimary, shape);
                var uvs = ReadShapeUvs(nifPrimary, shape);
                var indices = ReadShapeTriangles(shape);

                if (localVerts.Length == 0 || indices.Length == 0)
                    continue;

                // Weight lerp if matching _0 shape exists.
                if (lowVertsByShape != null &&
                    lowVertsByShape.TryGetValue(shapeName, out var lowVerts) &&
                    lowVerts.Length == localVerts.Length)
                {
                    float invW = 1f - weight01;
                    for (int vi = 0; vi < localVerts.Length; vi++)
                    {
                        localVerts[vi] = lowVerts[vi] * invW + localVerts[vi] * weight01;
                    }
                }

                // Apply BodySlide TRIP morphs in mesh/skin space before skinning.
                int appliedMorphs = 0;
                if (triFile != null && preset != null)
                {
                    appliedMorphs = TriMorphService.ApplyMorphs(localVerts, triFile, shapeName, preset, weight01);
                    outHeader.TotalAppliedMorphs += appliedMorphs;
                }

                // Apply bind-pose skinning or node hierarchy transform (in Skyrim Z-up space).
                // Author normals preserve seams and hard edges when the surface is unchanged.
                var localNormals = !useLerp && appliedMorphs == 0
                    ? ReadShapeNormals(nifPrimary, shape, localVerts.Length) : null;
                var worldNormals = localNormals == null ? null : new System.Numerics.Vector3[localVerts.Length];
                bool wasSkinned = false;
                var worldVerts = new System.Numerics.Vector3[localVerts.Length];
                if (shape.HasSkinInstance() && TrySkinVertices(nifPrimary, hdr, shape, localVerts, worldVerts, localNormals, worldNormals))
                {
                    wasSkinned = true;
                }
                else
                {
                    var nodeXf = NifTransform.Identity;
                    using var mt = new MatTransform();
                    if (nifPrimary.GetNodeTransformToGlobal(shapeName, mt))
                    {
                        nodeXf = NifTransform.FromMatTransform(mt);
                    }
                    for (int vi = 0; vi < localVerts.Length; vi++)
                    {
                        worldVerts[vi] = nodeXf.Apply(localVerts[vi]);
                        if (worldNormals != null)
                            worldNormals[vi] = nodeXf.ApplyDirection(localNormals![vi]);
                    }
                }

                worldNormals ??= ComputeSmoothNormals(worldVerts, indices);

                // Convert Skyrim Z-up (+Y forward) -> Three.js Y-up (+Z forward): (-x, z, y) * WorldScale (det = +1).
                var posArr = new float[worldVerts.Length * 3];
                var nrmArr = new float[worldNormals.Length * 3];
                var uvArr = new float[worldVerts.Length * 2];
                var sMin = new System.Numerics.Vector3(float.PositiveInfinity);
                var sMax = new System.Numerics.Vector3(float.NegativeInfinity);

                for (int vi = 0; vi < worldVerts.Length; vi++)
                {
                    var v = worldVerts[vi];
                    float tx = -v.X * WorldScale;
                    float ty = v.Z * WorldScale;
                    float tz = v.Y * WorldScale;
                    int o3 = vi * 3;
                    posArr[o3] = tx;
                    posArr[o3 + 1] = ty;
                    posArr[o3 + 2] = tz;

                    var pt = new System.Numerics.Vector3(tx, ty, tz);
                    sMin = System.Numerics.Vector3.Min(sMin, pt);
                    sMax = System.Numerics.Vector3.Max(sMax, pt);

                    var n = worldNormals[vi];
                    float nx = -n.X;
                    float ny = n.Z;
                    float nz = n.Y;
                    float len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                    if (len > 1e-6f)
                    {
                        nx /= len;
                        ny /= len;
                        nz /= len;
                    }
                    else
                    {
                        nx = 0f; ny = 1f; nz = 0f;
                    }
                    nrmArr[o3] = nx;
                    nrmArr[o3 + 1] = ny;
                    nrmArr[o3 + 2] = nz;

                    int o2 = vi * 2;
                    if (vi < uvs.Length)
                    {
                        uvArr[o2] = uvs[vi].X;
                        uvArr[o2 + 1] = uvs[vi].Y;
                    }
                }

                // Skip non-head shapes in CharGen NIFs with blatantly corrupted stray vertices (e.g. Vexillith lashes at Y=5.37).
                bool isCharGenNif = normPath.Contains(@"skse\plugins\chargen\", StringComparison.OrdinalIgnoreCase);
                if (isCharGenNif &&
                    !shapeName.Contains("head", StringComparison.OrdinalIgnoreCase) &&
                    (sMax.Y > 2.8f || sMin.Y < 0.0f))
                {
                    continue;
                }

                ShapeTextureOverride? txOverride = FindTextureOverride(txstOverrides, shapeName, si);

                // Material extraction (+ TXST override + lilToon fallback).
                var shapeHeader = ExtractMaterial(
                    nifPrimary, hdr, shape, shapeName, normPath, isKnownSkinMesh, isLilToon,
                    fallbackDiffusePath, overrideTintHex, fallbackTintMaskPath, disableTintMask, txOverride);
                shapeHeader.AppliedMorphCount = appliedMorphs;
                shapeHeader.Skinned = wasSkinned;

                bMin = System.Numerics.Vector3.Min(bMin, sMin);
                bMax = System.Numerics.Vector3.Max(bMax, sMax);
                outHeader.Shapes.Add(shapeHeader);
                buffers.Add((posArr, nrmArr, uvArr, indices));
            }

            return true;
        }
        finally
        {
            nifLow?.Dispose();
        }
    }

    private static ShapeTextureOverride? FindTextureOverride(
        IReadOnlyList<ShapeTextureOverride>? overrides,
        string shapeName,
        int shapeIndex)
    {
        if (overrides == null || overrides.Count == 0) return null;
        foreach (var ov in overrides)
        {
            if (!string.IsNullOrEmpty(ov.ShapeName) &&
                string.Equals(ov.ShapeName, shapeName, StringComparison.OrdinalIgnoreCase))
            {
                return ov;
            }
        }
        foreach (var ov in overrides)
        {
            if (ov.ShapeIndex == shapeIndex)
                return ov;
        }
        return null;
    }

    private NifFile? LoadNif(string normPath, out string sourceLabel)
    {
        sourceLabel = "";
        string? tempPath = null;
        string? loadPath = null;

        if (_vfs.TryResolveLoose(normPath, out string loosePath, out string owner, out _))
        {
            loadPath = loosePath;
            sourceLabel = $"loose:{owner}";
        }
        else if (_vfs.TryOpenRead(normPath, out var stream, out var src) && stream != null)
        {
            using (stream)
            {
                tempPath = Path.Combine(_tempDir, $"nif_{Guid.NewGuid():N}.nif");
                using var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);
                stream.CopyTo(fs);
                loadPath = tempPath;
                sourceLabel = $"bsa:{src.Owner}";
            }
        }

        if (loadPath == null) return null;

        try
        {
            var nif = new NifFile();
            int rc = nif.Load(loadPath);
            if (rc != 0 || !nif.IsValid())
            {
                nif.Dispose();
                return null;
            }
            return nif;
        }
        finally
        {
            if (tempPath != null && File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    private static System.Numerics.Vector3[] ReadShapeVertices(NifFile nif, NiShape shape)
    {
        // BSDynamicTriShape stores dynamic morphable positions in dynamicData; prefer GetVertsForShape
        // and double-check dynamicData if GetVertsForShape returns empty.
        if (shape is BSDynamicTriShape dyn && dyn.dynamicData.Count > 0)
        {
            int n = dyn.dynamicData.Count;
            var res = new System.Numerics.Vector3[n];
            for (int i = 0; i < n; i++)
            {
                var v = dyn.dynamicData[i];
                res[i] = new System.Numerics.Vector3(v.x, v.y, v.z);
            }
            return res;
        }

        using var verts = nif.GetVertsForShape(shape);
        if (verts == null || verts.Count == 0) return [];
        var arr = new System.Numerics.Vector3[verts.Count];
        for (int i = 0; i < verts.Count; i++)
        {
            var v = verts[i];
            arr[i] = new System.Numerics.Vector3(v.x, v.y, v.z);
        }
        return arr;
    }

    private static System.Numerics.Vector2[] ReadShapeUvs(NifFile nif, NiShape shape)
    {
        using var uvs = nif.GetUvsForShape(shape);
        if (uvs == null || uvs.Count == 0) return [];
        var arr = new System.Numerics.Vector2[uvs.Count];
        for (int i = 0; i < uvs.Count; i++)
        {
            var u = uvs[i];
            arr[i] = new System.Numerics.Vector2(u.u, u.v);
        }
        return arr;
    }

    private static uint[] ReadShapeTriangles(NiShape shape)
    {
        using var tris = new vectorTriangle();
        if (!shape.GetTriangles(tris) || tris.Count == 0) return [];
        var arr = new uint[tris.Count * 3];
        for (int i = 0; i < tris.Count; i++)
        {
            var t = tris[i];
            arr[i * 3] = t.p1;
            arr[i * 3 + 1] = t.p2;
            arr[i * 3 + 2] = t.p3;
        }
        return arr;
    }

    private static System.Numerics.Vector3[]? ReadShapeNormals(NifFile nif, NiShape shape, int count)
    {
        using var normals = nif.GetNormalsForShape(shape);
        if (normals == null || normals.Count != count) return null;
        var result = new System.Numerics.Vector3[count];
        for (int i = 0; i < count; i++)
        {
            var n = normals[i];
            result[i] = new System.Numerics.Vector3(n.x, n.y, n.z);
            if (!(result[i].LengthSquared() is > 0.25f and < 2.25f)) return null;
        }
        return result;
    }

    private bool TrySkinVertices(
        NifFile nif,
        NiHeader hdr,
        NiShape shape,
        System.Numerics.Vector3[] localVerts,
        System.Numerics.Vector3[] outWorldVerts,
        System.Numerics.Vector3[]? localNormals,
        System.Numerics.Vector3[]? worldNormals)
    {
        using var boneNames = new vectorstring();
        nif.GetShapeBoneList(shape, boneNames);
        if (boneNames.Count == 0) return false;

        var siRef = shape.SkinInstanceRef();
        if (siRef.IsEmpty()) return false;
        var skinInst = hdr.GetBlockById(siRef.index) as NiSkinInstance;
        if (skinInst == null) return false;

        var skinData = !skinInst.dataRef.IsEmpty()
            ? hdr.GetBlockById(skinInst.dataRef.index) as NiSkinData
            : null;
        if (skinData == null || skinData.bones.Count == 0) return false;

        int boneCount = Math.Min(boneNames.Count, skinData.bones.Count);
        var finalMats = new NifTransform[boneCount];
        var foundInSkeleton = new bool[boneCount];
        NifTransform? shapeAnchorMat = null;

        // First pass: resolve bones present in skeleton_female.nif (or anchored by a parent chain in the NIF).
        for (int b = 0; b < boneCount; b++)
        {
            string bName = boneNames[b];
            var boneToSkin = NifTransform.FromMatTransform(skinData.bones[b].boneTransform);

            if (TryResolveSkeletonOrChainTransform(nif, bName, out var boneWorld))
            {
                finalMats[b] = NifTransform.Compose(boneWorld, boneToSkin);
                foundInSkeleton[b] = true;
                shapeAnchorMat ??= finalMats[b];
            }
        }

        // Second pass: for unparented custom/HDT physics bones (e.g. RaceMenu exported BDO SMP hair),
        // keep them in exact rest pose using the shape's skeleton anchor matrix (usually Identity).
        // Because bone_rest_in_skin = inv(boneToSkin), M_bone_world * boneToSkin == M_skin_to_world.
        var fallbackRestMat = shapeAnchorMat ?? NifTransform.Identity;
        for (int b = 0; b < boneCount; b++)
        {
            if (!foundInSkeleton[b])
            {
                finalMats[b] = fallbackRestMat;
            }
        }

        int vCount = localVerts.Length;
        var accum = new System.Numerics.Vector3[vCount];
        var wSum = new float[vCount];
        bool anyWeight = false;

        if (skinData.hasVertWeights != 0)
        {
            for (int b = 0; b < boneCount; b++)
            {
                var vws = skinData.bones[b].vertexWeights;
                if (vws == null || vws.Count == 0) continue;
                ref readonly var m = ref finalMats[b];
                for (int k = 0; k < vws.Count; k++)
                {
                    var vw = vws[k];
                    int vi = vw.index;
                    float w = vw.weight;
                    if ((uint)vi >= (uint)vCount || w <= 0f) continue;
                    accum[vi] += m.Apply(localVerts[vi]) * w;
                    if (worldNormals != null) worldNormals[vi] += m.ApplyDirection(localNormals![vi]) * w;
                    wSum[vi] += w;
                    anyWeight = true;
                }
            }
        }

        // Fallback to NiSkinPartition.vertData (common when hasVertWeights == 0 in Skyrim SE).
        if (!anyWeight && !skinInst.skinPartitionRef.IsEmpty())
        {
            var skinPart = hdr.GetBlockById(skinInst.skinPartitionRef.index) as NiSkinPartition;
            if (skinPart != null && skinPart.vertData.Count >= vCount)
            {
                for (int vi = 0; vi < vCount; vi++)
                {
                    var vd = skinPart.vertData[vi];
                    var ws = vd.weights;
                    var bs = vd.weightBones;
                    for (int slot = 0; slot < 4; slot++)
                    {
                        float w = ws[slot];
                        int bi = bs[slot];
                        if (w <= 0f || (uint)bi >= (uint)boneCount) continue;
                        accum[vi] += finalMats[bi].Apply(localVerts[vi]) * w;
                        if (worldNormals != null) worldNormals[vi] += finalMats[bi].ApplyDirection(localNormals![vi]) * w;
                        wSum[vi] += w;
                        anyWeight = true;
                    }
                }
            }
        }

        if (!anyWeight) return false;

        // Compute fallback transform for any unweighted vertices.
        NifTransform g2sFallback = NifTransform.Identity;
        using (var g2s = new MatTransform())
        {
            if (nif.GetNodeTransformToGlobal(shape.name.get(), g2s))
                g2sFallback = NifTransform.FromMatTransform(g2s);
        }

        for (int vi = 0; vi < vCount; vi++)
        {
            if (wSum[vi] > 1e-5f)
                outWorldVerts[vi] = accum[vi] / wSum[vi];
            else
            {
                outWorldVerts[vi] = g2sFallback.Apply(localVerts[vi]);
                if (worldNormals != null) worldNormals[vi] = g2sFallback.ApplyDirection(localNormals![vi]);
            }
        }

        return true;
    }

    private static System.Numerics.Vector3[] ComputeSmoothNormals(System.Numerics.Vector3[] verts, uint[] indices)
    {
        var normals = new System.Numerics.Vector3[verts.Length];
        for (int i = 0; i < indices.Length; i += 3)
        {
            uint i0 = indices[i];
            uint i1 = indices[i + 1];
            uint i2 = indices[i + 2];
            if (i0 >= verts.Length || i1 >= verts.Length || i2 >= verts.Length) continue;

            var e1 = verts[i1] - verts[i0];
            var e2 = verts[i2] - verts[i0];
            var faceN = System.Numerics.Vector3.Cross(e1, e2); // Area-weighted
            normals[i0] += faceN;
            normals[i1] += faceN;
            normals[i2] += faceN;
        }
        return normals;
    }

    private bool TryResolveSkeletonOrChainTransform(NifFile nif, string boneName, out NifTransform transform)
    {
        if (_skeleton.TryGetBoneWorldTransform(boneName, out transform))
            return true;

        // Walk up parent chain in the NIF until hitting an anchor bone present in skeleton_female.nif.
        // Keeps child HDT hair bones locked to the exact skeleton head position when parented.
        var chain = new List<NifTransform>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        NiNode? cur = nif.FindBlockByNameNiNode(boneName);
        while (cur != null)
        {
            string curName = cur.name.get();
            if (string.IsNullOrEmpty(curName) || !visited.Add(curName))
                break;

            if (_skeleton.TryGetBoneWorldTransform(curName, out var anchorWorld))
            {
                var acc = anchorWorld;
                for (int i = chain.Count - 1; i >= 0; i--)
                    acc = NifTransform.Compose(acc, chain[i]);
                transform = acc;
                return true;
            }

            using var localMt = new MatTransform();
            if (nif.GetNodeTransformToParent(curName, localMt))
                chain.Add(NifTransform.FromMatTransform(localMt));
            else
                break;

            cur = nif.GetParentNode(cur);
        }

        transform = NifTransform.Identity;
        return false;
    }

    private static bool ShouldSkipShape(NifFile nif, NiShape shape, string shapeName)
    {
        // Hidden flag in NiAVObject.flags (bit 0).
        if ((shape.flags & 0x0001u) != 0)
            return true;

        // Skip shapes without any shader property (e.g. Silent Code's VirtualBody collider).
        if (!shape.HasShaderProperty())
            return true;

        var shader = nif.GetShader(shape);
        if (shader != null && shader.GetAlpha() <= 0.001f)
            return true;

        if (shapeName.Contains("VirtualGround", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("VirtualBody", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("colHead", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("colHMid", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("colHFull", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("HDT_Collider", StringComparison.OrdinalIgnoreCase) ||
            shapeName.StartsWith("col_", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        string? diff = NormalizeTex(nif.GetTexturePathByIndex(shape, 0));
        if (diff != null)
        {
            string fn = Path.GetFileName(diff);
            if (string.Equals(fn, "0alfa.dds", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fn, "0alpha.dds", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(fn, "invisible.dds", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private ShapeHeader ExtractMaterial(
        NifFile nif,
        NiHeader hdr,
        NiShape shape,
        string shapeName,
        string meshNormPath,
        bool isKnownSkinMesh,
        bool isLilToon,
        string? fallbackDiffusePath,
        string? overrideTintHex,
        string? fallbackTintMaskPath,
        bool disableTintMask,
        ShapeTextureOverride? txOverride)
    {
        var sh = new ShapeHeader { Name = shapeName };

        string? diffuse = NormalizeTex(nif.GetTexturePathByIndex(shape, 0));
        string? normal = NormalizeTex(nif.GetTexturePathByIndex(shape, 1));
        string? glow = NormalizeTex(nif.GetTexturePathByIndex(shape, 2));
        string? slot5 = NormalizeTex(nif.GetTexturePathByIndex(shape, 5));
        string? tintMask = NormalizeTex(nif.GetTexturePathByIndex(shape, 6));
        string? specular = NormalizeTex(nif.GetTexturePathByIndex(shape, 7));
        string? alphaMask = null;

        // Apply ARMA AlternateTextures (TXST) overrides when present.
        if (txOverride != null)
        {
            if (!string.IsNullOrEmpty(txOverride.DiffusePath)) diffuse = NormalizeTex(txOverride.DiffusePath);
            if (!string.IsNullOrEmpty(txOverride.NormalPath)) normal = NormalizeTex(txOverride.NormalPath);
            if (!string.IsNullOrEmpty(txOverride.GlowPath)) glow = NormalizeTex(txOverride.GlowPath);
            if (!string.IsNullOrEmpty(txOverride.AlphaMaskPath)) alphaMask = NormalizeTex(txOverride.AlphaMaskPath);
        }

        // lilToon AlphaMask slot 5 detection (e.g. Silent Code Tex_P1_AlphaMask1.dds).
        if (alphaMask == null && slot5 != null &&
            (slot5.Contains("alphamask", StringComparison.OrdinalIgnoreCase) ||
             slot5.Contains("alpha_mask", StringComparison.OrdinalIgnoreCase)))
        {
            if (_vfs.Exists(slot5))
                alphaMask = slot5;
        }

        // lilToon placeholder / missing Main.dds fallback.
        bool diffuseIsPlaceholder = string.IsNullOrEmpty(diffuse) ||
                                    Path.GetFileName(diffuse).StartsWith("Default-Tex2D-", StringComparison.OrdinalIgnoreCase);
        if (diffuseIsPlaceholder && isLilToon)
        {
            string? candidate = TryFindLilToonMainFallback(normal, slot5, glow);
            if (candidate != null)
                diffuse = candidate;
        }

        bool isSkin = isKnownSkinMesh;
        bool hasGlow = false;
        bool emissive = false;
        bool isFacegen = false;
        bool isHair = false;
        bool looksLikeBrowOrLash =
            shapeName.Contains("brow", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("pfb", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("lash", StringComparison.OrdinalIgnoreCase) ||
            (diffuse != null && (
                diffuse.Contains("brow", StringComparison.OrdinalIgnoreCase) ||
                diffuse.Contains("pfb", StringComparison.OrdinalIgnoreCase) ||
                diffuse.Contains("lash", StringComparison.OrdinalIgnoreCase)));
        bool looksLikeHairAccessory =
            ContainsAnyIgnoreCase(shapeName, "flower", "chain", "earring", "hairdeco", "ribbon", "pin", "clip", "ornament", "jewel", "tiara", "crown", "_scr") ||
            (diffuse != null && ContainsAnyIgnoreCase(diffuse, "flower", "chain", "earring", "hairdeco", "ribbon", "pin", "clip", "ornament", "jewel", "tiara", "crown", "_scr"));
        float[]? tintRgb = null;

        if (shape.HasShaderProperty())
        {
            var shIdx = shape.ShaderPropertyRef().index;
            var shaderBlock = hdr.GetBlockById(shIdx);
            var bslsp = shaderBlock as BSLightingShaderProperty;
            var shader = nif.GetShader(shape);

            if (shader != null)
            {
                sh.DoubleSided = shader.IsDoubleSided();
                sh.Opacity = Math.Clamp(shader.GetAlpha(), 0f, 1f);
                sh.Glossiness = Math.Clamp(shader.GetGlossiness(), 1f, 500f);
                sh.SpecularStrength = Math.Clamp(shader.GetSpecularStrength(), 0f, 5f);
                sh.HasEnvMap = shader.HasEnvironmentMapping();
                sh.EnvMapScale = Math.Clamp(shader.GetEnvironmentMapScale(), 0f, 4f);
                sh.ModelSpaceNormal = shader.IsModelSpace();
                hasGlow = shader.HasGlowmap();
                emissive = shader.IsEmissive();
                if (shader.IsSkinTinted() || shader.IsFaceTinted())
                    isSkin = true;
            }

            if (bslsp != null)
            {
                if (hasGlow || emissive)
                {
                    var rgb = bslsp.emissiveColor;
                    if (Math.Max(rgb.x, Math.Max(rgb.y, rgb.z)) > 0.001f)
                        sh.EmissiveRgb = [rgb.x, rgb.y, rgb.z];
                    sh.EmissiveStrength = Math.Clamp(bslsp.emissiveMultiple, 0f, 12f);
                }
                uint st = bslsp.GetShaderType();
                if (st == 16) // Eye Envmap
                {
                    sh.IsEye = true;
                }
                else if (st == 4) // Facegen
                {
                    isFacegen = true;
                    isSkin = true;
                }
                else if (st == 5) // SkinTint
                {
                    isSkin = true;
                }
                else if (st == 6) // HairTint
                {
                    if (!looksLikeBrowOrLash)
                        isHair = true;

                    if (string.IsNullOrEmpty(overrideTintHex))
                    {
                        var ht = bslsp.hairTintColor;
                        if (ht.x > 0.01f || ht.y > 0.01f || ht.z > 0.01f)
                        {
                            float rx = Math.Clamp(ht.x, 0f, 1.5f);
                            float ry = Math.Clamp(ht.y, 0f, 1.5f);
                            float rz = Math.Clamp(ht.z, 0f, 1.5f);
                            tintRgb = [rx, ry, rz];
                            overrideTintHex = ToHexColor(rx, ry, rz);
                        }
                    }
                }
            }
        }

        if (!isHair && !looksLikeBrowOrLash && diffuse != null && diffuse.Contains(@"\hair\", StringComparison.OrdinalIgnoreCase))
        {
            isHair = true;
        }

        if (!sh.IsEye &&
            (shapeName.Contains("eye", StringComparison.OrdinalIgnoreCase) ||
             meshNormPath.Contains("eyesfemale", StringComparison.OrdinalIgnoreCase)) &&
            !shapeName.Contains("brow", StringComparison.OrdinalIgnoreCase) &&
            !shapeName.Contains("lash", StringComparison.OrdinalIgnoreCase))
        {
            sh.IsEye = true;
        }

        if (normal != null && normal.EndsWith("_msn.dds", StringComparison.OrdinalIgnoreCase))
        {
            sh.ModelSpaceNormal = true;
            if (GuessSkinZone(meshNormPath, shapeName, diffuse) != null) isSkin = true;
        }

        if (string.IsNullOrEmpty(diffuse))
        {
            diffuse = !string.IsNullOrWhiteSpace(fallbackDiffusePath)
                ? Mo2VfsService.NormalizePath(fallbackDiffusePath)
                : GuessSkinFallback(meshNormPath, shapeName);
        }

        // Resolve FaceGen tintmask (normalize RaceMenu's "textures\data\skse\plugins\chargen\..." prefix).
        if (isFacegen && !disableTintMask)
        {
            if (tintMask != null && !_vfs.Exists(tintMask))
                tintMask = null;
            if (tintMask == null && !string.IsNullOrWhiteSpace(fallbackTintMaskPath))
            {
                string fb = NormalizeTex(fallbackTintMaskPath)!;
                if (_vfs.Exists(fb)) tintMask = fb;
            }
        }
        else
        {
            tintMask = null;
        }

        sh.DiffusePath = diffuse;
        sh.NormalPath = normal;
        // Slot 2 also carries skin detail. Never interpret that as self-illumination.
        bool namedGlow = glow != null && ContainsAnyIgnoreCase(Path.GetFileName(glow), "_g.dds", "_glow", "emissive");
        if (glow != null && (hasGlow || (!isSkin && namedGlow)) && _vfs.Exists(glow))
        {
            sh.GlowPath = glow;
            if (!hasGlow && !emissive) sh.EmissiveStrength = 1f;
        }
        else if (!emissive || hasGlow || sh.EmissiveRgb == null)
        {
            sh.EmissiveStrength = 0;
        }
        string? envMask = txOverride?.EnvironmentMaskPath ?? slot5;
        if (sh.HasEnvMap && !isSkin && envMask != null && alphaMask == null && _vfs.Exists(envMask))
            sh.EnvironmentMaskPath = envMask;
        if (specular != null && (isSkin || ContainsAnyIgnoreCase(specular, "_s.dds", "specular")) && _vfs.Exists(specular))
            sh.SpecularPath = specular;
        sh.TintMaskPath = tintMask;
        sh.AlphaMaskPath = alphaMask;
        sh.IsSkin = isSkin;
        sh.IsHair = isHair;
        sh.IsHairAccessory = isHair && looksLikeHairAccessory;
        sh.SkinZone = isSkin ? GuessSkinZone(meshNormPath, shapeName, diffuse) : null;
        sh.TintHex = overrideTintHex;
        sh.TintRgb = tintRgb;

        // Check NiAlphaProperty flags (Bethesda standard bit layout).
        if (shape.HasAlphaProperty())
        {
            var alpha = nif.GetAlphaProperty(shape);
            if (alpha != null)
            {
                ushort flags = alpha.flags;
                bool blendEnabled = (flags & 0x0001) != 0;
                bool testEnabled = (flags & 0x0200) != 0;
                sh.AlphaBlend = blendEnabled;
                sh.AlphaTest = testEnabled;
                sh.AlphaThreshold = alpha.threshold / 255f;
            }
        }

        // If a lilToon AlphaMask was attached without NiAlphaProperty, enable clean alpha cutout.
        if (alphaMask != null && !sh.AlphaTest && !sh.AlphaBlend)
        {
            sh.AlphaTest = true;
            sh.AlphaThreshold = 0.45f;
        }

        // Apply lilToon SourceMaterial.json depth-write, renderType, and renderQueue hints when present
        // to prevent straps/chains/ears exported with NIF AlphaBlend=true from sorting wrong on camera orbit.
        if (diffuse != null && (isLilToon || diffuse.EndsWith(@"\main.dds", StringComparison.OrdinalIgnoreCase)))
        {
            var hints = TryReadLilToonMaterialHints(diffuse);
            if (hints != null)
            {
                if (hints.Shader.Contains("Refraction", StringComparison.OrdinalIgnoreCase))
                {
                    sh.AlphaBlend = true;
                    sh.AlphaTest = false;
                    sh.Opacity = MathF.Min(sh.Opacity, 0.35f);
                    sh.DepthWriteOverride = false;
                    sh.RenderOrder = 50;
                }
                else if (string.Equals(hints.RenderType, "Opaque", StringComparison.OrdinalIgnoreCase))
                {
                    sh.AlphaBlend = false;
                    sh.AlphaTest = false;
                    sh.DepthWriteOverride = true;
                    sh.RenderOrder = 0;
                }
                else if (hints.ZWrite == true ||
                         string.Equals(hints.RenderType, "TransparentCutout", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.Equals(hints.RenderType, "TransparentCutout", StringComparison.OrdinalIgnoreCase))
                    {
                        sh.AlphaBlend = false;
                        sh.AlphaTest = true;
                    }
                    sh.DepthWriteOverride = true;
                    sh.RenderOrder = Math.Clamp(hints.RenderQueue - 2000, 0, 1000);
                    if (hints.Cutoff.HasValue && hints.Cutoff.Value > 0.01f)
                        sh.AlphaThreshold = MathF.Max(sh.AlphaThreshold, Math.Clamp(hints.Cutoff.Value, 0.05f, 0.85f));
                }
                else if (hints.RenderQueue > 2000)
                {
                    sh.RenderOrder = Math.Clamp(hints.RenderQueue - 2000, 0, 1000);
                }
            }
        }

        return sh;
    }

    private LilToonMaterialHints? TryReadLilToonMaterialHints(string diffusePath)
    {
        string? dir = Path.GetDirectoryName(diffusePath);
        if (string.IsNullOrEmpty(dir)) return null;
        string jsonPath = Mo2VfsService.NormalizePath(Path.Combine(dir, "SourceMaterial.json"));
        return _lilToonCache.GetOrAdd(jsonPath, jp =>
        {
            if (!_vfs.TryOpenRead(jp, out var stream, out _) || stream == null)
                return null;
            using (stream)
            {
                try
                {
                    using var doc = JsonDocument.Parse(stream);
                    var root = doc.RootElement;
                    string shader = root.TryGetProperty("shader", out var shEl) && shEl.ValueKind == JsonValueKind.String
                        ? shEl.GetString() ?? ""
                        : "";
                    string renderType = root.TryGetProperty("renderType", out var rtEl) && rtEl.ValueKind == JsonValueKind.String
                        ? rtEl.GetString() ?? ""
                        : "";
                    int renderQueue = root.TryGetProperty("renderQueue", out var rqEl) && rqEl.TryGetInt32(out int rq)
                        ? rq
                        : 2000;

                    bool? zWrite = null;
                    float? cutoff = null;
                    if (root.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var prop in props.EnumerateArray())
                        {
                            if (!prop.TryGetProperty("name", out var nEl) || nEl.ValueKind != JsonValueKind.String)
                                continue;
                            string? propName = nEl.GetString();
                            if (propName != "_ZWrite" && propName != "_Cutoff")
                                continue;
                            if (prop.TryGetProperty("value", out var vEl) &&
                                vEl.ValueKind == JsonValueKind.Array &&
                                vEl.GetArrayLength() > 0 &&
                                vEl[0].TryGetSingle(out float fVal))
                            {
                                if (propName == "_ZWrite") zWrite = fVal >= 0.5f;
                                else if (propName == "_Cutoff") cutoff = fVal;
                            }
                        }
                    }

                    return new LilToonMaterialHints(shader, renderType, renderQueue, zWrite, cutoff);
                }
                catch
                {
                    return null;
                }
            }
        });
    }

    private string? TryFindLilToonMainFallback(params string?[] otherSlots)
    {
        foreach (var s in otherSlots)
        {
            if (string.IsNullOrEmpty(s)) continue;
            string? dir = Path.GetDirectoryName(s);
            if (string.IsNullOrEmpty(dir)) continue;

            string mainCandidate = Mo2VfsService.NormalizePath(Path.Combine(dir, "Main.dds"));
            if (_vfs.Exists(mainCandidate))
                return mainCandidate;

            // Check sibling SourceMaterial.json read-only for _MainTex hint if present.
            string jsonCandidate = Mo2VfsService.NormalizePath(Path.Combine(dir, "SourceMaterial.json"));
            if (_vfs.TryOpenRead(jsonCandidate, out var jStream, out _) && jStream != null)
            {
                using (jStream)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(jStream);
                        if (doc.RootElement.TryGetProperty("properties", out var props) && props.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var prop in props.EnumerateArray())
                            {
                                if (prop.TryGetProperty("name", out var n) && n.GetString() == "_MainTex" &&
                                    prop.TryGetProperty("texturePath", out var tp) && tp.ValueKind == JsonValueKind.String)
                                {
                                    string? p = tp.GetString();
                                    if (!string.IsNullOrWhiteSpace(p))
                                    {
                                        string norm = NormalizeTex(p)!;
                                        if (_vfs.Exists(norm)) return norm;
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }
            }
        }
        return null;
    }

    private static string? GuessSkinZone(string meshPath, string shapeName, string? diffuse)
    {
        // Exclude secondary intimate geometry UV sheets (femalebody_etc) so body tattoos don't smear on them.
        if (diffuse != null && diffuse.Contains("femalebody_etc", StringComparison.OrdinalIgnoreCase))
            return null;
        if (shapeName.Contains("Vagina", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("Anus", StringComparison.OrdinalIgnoreCase))
            return null;

        if ((diffuse != null && diffuse.Contains("femalehead", StringComparison.OrdinalIgnoreCase)) ||
            shapeName.Contains("head", StringComparison.OrdinalIgnoreCase))
            return "head";
        if ((diffuse != null && diffuse.Contains("femalehands", StringComparison.OrdinalIgnoreCase)) ||
            shapeName.Contains("hands", StringComparison.OrdinalIgnoreCase))
            return "hands";
        if (shapeName.Contains("feet", StringComparison.OrdinalIgnoreCase) ||
            meshPath.Contains("feet", StringComparison.OrdinalIgnoreCase) ||
            meshPath.Contains("shoe", StringComparison.OrdinalIgnoreCase) ||
            meshPath.Contains("heel", StringComparison.OrdinalIgnoreCase))
            return "feet";
        if ((diffuse != null && diffuse.Contains("femalebody", StringComparison.OrdinalIgnoreCase)) ||
            shapeName.Contains("3BA", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("CBBE", StringComparison.OrdinalIgnoreCase) ||
            shapeName.Contains("body", StringComparison.OrdinalIgnoreCase))
            return "body";
        return null;
    }

    private static string? NormalizeTex(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string p = Mo2VfsService.NormalizePath(raw);
        if (p.StartsWith(@"textures\data\", StringComparison.OrdinalIgnoreCase))
            p = p[@"textures\data\".Length..];
        return string.IsNullOrEmpty(p) ? null : p;
    }

    private static string NormalizeTriPath(string raw)
    {
        string p = Mo2VfsService.NormalizePath(raw);
        if (!p.StartsWith(@"meshes\", StringComparison.OrdinalIgnoreCase))
            p = @"meshes\" + p;
        return p;
    }

    private static bool IsKnownSkinMeshPath(string normPath) =>
        normPath.EndsWith(@"\femalebody_0.nif", StringComparison.OrdinalIgnoreCase) ||
        normPath.EndsWith(@"\femalebody_1.nif", StringComparison.OrdinalIgnoreCase) ||
        normPath.EndsWith(@"\femalehands_0.nif", StringComparison.OrdinalIgnoreCase) ||
        normPath.EndsWith(@"\femalehands_1.nif", StringComparison.OrdinalIgnoreCase) ||
        normPath.EndsWith(@"\femalefeet_0.nif", StringComparison.OrdinalIgnoreCase) ||
        normPath.EndsWith(@"\femalefeet_1.nif", StringComparison.OrdinalIgnoreCase) ||
        normPath.EndsWith(@"\femalehead.nif", StringComparison.OrdinalIgnoreCase);

    private static string? GuessSkinFallback(string normPath, string shapeName)
    {
        if (normPath.Contains("femalehead", StringComparison.OrdinalIgnoreCase))
            return @"textures\actors\character\female\femalehead.dds";
        if (normPath.Contains("femalehands", StringComparison.OrdinalIgnoreCase))
            return @"textures\actors\character\female\femalehands_1.dds";
        if (normPath.Contains("femalefeet", StringComparison.OrdinalIgnoreCase) ||
            normPath.Contains("femalebody", StringComparison.OrdinalIgnoreCase))
            return @"textures\actors\character\female\femalebody_1.dds";
        if (normPath.Contains("eyesfemale", StringComparison.OrdinalIgnoreCase))
            return @"textures\actors\character\eyes\eyebrown.dds";
        if (shapeName.Contains("head", StringComparison.OrdinalIgnoreCase))
            return @"textures\actors\character\female\femalehead.dds";
        return null;
    }

    private static float TryParseSdtaHeightOffset(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return 0f;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return 0f;
            foreach (var el in doc.RootElement.EnumerateArray())
            {
                if (el.TryGetProperty("name", out var n) &&
                    string.Equals(n.GetString(), "NPC", StringComparison.OrdinalIgnoreCase) &&
                    el.TryGetProperty("pos", out var pos) &&
                    pos.ValueKind == JsonValueKind.Array &&
                    pos.GetArrayLength() >= 3)
                {
                    return pos[2].GetSingle();
                }
            }
        }
        catch { }
        return 0f;
    }

    private static bool ContainsAnyIgnoreCase(string value, params string[] needles)
    {
        foreach (var n in needles)
        {
            if (value.Contains(n, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static string ToHexColor(float r, float g, float b)
    {
        int ri = Math.Clamp((int)MathF.Round(r * 255f), 0, 255);
        int gi = Math.Clamp((int)MathF.Round(g * 255f), 0, 255);
        int bi = Math.Clamp((int)MathF.Round(b * 255f), 0, 255);
        return $"#{ri:x2}{gi:x2}{bi:x2}";
    }
}
