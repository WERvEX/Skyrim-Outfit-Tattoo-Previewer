using System.Numerics;
using nifly;

namespace SkyrimPreview.Server.Services;

/// <summary>
/// Explicit column-vector transform: v' = scale * (R * v) + T.
/// Avoids System.Numerics.Matrix4x4 row/column convention mistakes.
/// </summary>
public readonly struct NifTransform
{
    // Row-major 3x3 rotation matrix applied to column vector:
    // x' = M00*x + M01*y + M02*z
    public readonly float M00, M01, M02;
    public readonly float M10, M11, M12;
    public readonly float M20, M21, M22;
    public readonly System.Numerics.Vector3 T;
    public readonly float Scale;

    public static readonly NifTransform Identity = new(
        1, 0, 0,
        0, 1, 0,
        0, 0, 1,
        System.Numerics.Vector3.Zero,
        1f);

    public NifTransform(
        float m00, float m01, float m02,
        float m10, float m11, float m12,
        float m20, float m21, float m22,
        System.Numerics.Vector3 t,
        float scale)
    {
        M00 = m00; M01 = m01; M02 = m02;
        M10 = m10; M11 = m11; M12 = m12;
        M20 = m20; M21 = m21; M22 = m22;
        T = t;
        Scale = scale;
    }

    public static NifTransform FromMatTransform(MatTransform mt)
    {
        using var m4 = mt.ToMatrix();
        using var r0 = new nifly.Vector3();
        using var r1 = new nifly.Vector3();
        using var r2 = new nifly.Vector3();
        m4.GetRow(0, r0);
        m4.GetRow(1, r1);
        m4.GetRow(2, r2);

        // Extract pure rotation by factoring out uniform scale from MatTransform if present.
        float s = mt.scale;
        if (MathF.Abs(s) < 1e-6f) s = 1f;
        float invS = 1f / s;
        // Check if ToMatrix() already multiplied scale into the 3x3 rows.
        float row0Len = MathF.Sqrt(r0.x * r0.x + r0.y * r0.y + r0.z * r0.z);
        bool scaledInMatrix = MathF.Abs(row0Len - MathF.Abs(s)) < 0.01f && MathF.Abs(s - 1f) > 1e-3f;
        float f = scaledInMatrix ? invS : 1f;

        var t = new System.Numerics.Vector3(mt.translation.x, mt.translation.y, mt.translation.z);
        return new NifTransform(
            r0.x * f, r0.y * f, r0.z * f,
            r1.x * f, r1.y * f, r1.z * f,
            r2.x * f, r2.y * f, r2.z * f,
            t,
            s);
    }

    public System.Numerics.Vector3 Apply(System.Numerics.Vector3 v)
    {
        float rx = M00 * v.X + M01 * v.Y + M02 * v.Z;
        float ry = M10 * v.X + M11 * v.Y + M12 * v.Z;
        float rz = M20 * v.X + M21 * v.Y + M22 * v.Z;
        return new System.Numerics.Vector3(
            Scale * rx + T.X,
            Scale * ry + T.Y,
            Scale * rz + T.Z);
    }

    public System.Numerics.Vector3 ApplyDirection(System.Numerics.Vector3 v)
    {
        return new System.Numerics.Vector3(
            M00 * v.X + M01 * v.Y + M02 * v.Z,
            M10 * v.X + M11 * v.Y + M12 * v.Z,
            M20 * v.X + M21 * v.Y + M22 * v.Z);
    }

    /// <summary>
    /// Computes parent * child so Apply(v) == parent.Apply(child.Apply(v)).
    /// </summary>
    public static NifTransform Compose(in NifTransform parent, in NifTransform child)
    {
        float m00 = parent.M00 * child.M00 + parent.M01 * child.M10 + parent.M02 * child.M20;
        float m01 = parent.M00 * child.M01 + parent.M01 * child.M11 + parent.M02 * child.M21;
        float m02 = parent.M00 * child.M02 + parent.M01 * child.M12 + parent.M02 * child.M22;

        float m10 = parent.M10 * child.M00 + parent.M11 * child.M10 + parent.M12 * child.M20;
        float m11 = parent.M10 * child.M01 + parent.M11 * child.M11 + parent.M12 * child.M21;
        float m12 = parent.M10 * child.M02 + parent.M11 * child.M12 + parent.M12 * child.M22;

        float m20 = parent.M20 * child.M00 + parent.M21 * child.M10 + parent.M22 * child.M20;
        float m21 = parent.M20 * child.M01 + parent.M21 * child.M11 + parent.M22 * child.M21;
        float m22 = parent.M20 * child.M02 + parent.M21 * child.M12 + parent.M22 * child.M22;

        var t = parent.Apply(child.T);
        return new NifTransform(m00, m01, m02, m10, m11, m12, m20, m21, m22, t, parent.Scale * child.Scale);
    }
}

public sealed class SkeletonService
{
    public const string FemaleSkeletonPath = @"meshes\actors\character\character assets female\skeleton_female.nif";

    private readonly Mo2VfsService _vfs;
    private readonly string _tempDir;
    private readonly object _lock = new();
    private Dictionary<string, NifTransform> _bones = new(StringComparer.OrdinalIgnoreCase);

    public SkeletonService(Mo2VfsService vfs, string cacheDir)
    {
        _vfs = vfs;
        _tempDir = Path.Combine(cacheDir, "tmp");
        Directory.CreateDirectory(_tempDir);
        Reload();
    }

    public int BoneCount
    {
        get { lock (_lock) return _bones.Count; }
    }

    public void Reload()
    {
        var map = new Dictionary<string, NifTransform>(StringComparer.OrdinalIgnoreCase);
        string? tempPath = null;
        string? loadPath = null;

        if (_vfs.TryResolveLoose(FemaleSkeletonPath, out string loosePath, out _, out _))
        {
            loadPath = loosePath;
        }
        else if (_vfs.TryOpenRead(FemaleSkeletonPath, out var stream, out _) && stream != null)
        {
            using (stream)
            {
                tempPath = Path.Combine(_tempDir, $"skel_{Guid.NewGuid():N}.nif");
                using var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None);
                stream.CopyTo(fs);
                loadPath = tempPath;
            }
        }

        if (loadPath != null)
        {
            try
            {
                using var nif = new NifFile();
                if (nif.Load(loadPath) == 0 && nif.IsValid())
                {
                    using var nodes = nif.GetNodes();
                    for (int i = 0; i < nodes.Count; i++)
                    {
                        var node = nodes[i];
                        string name = node.name.get();
                        if (string.IsNullOrEmpty(name)) continue;

                        using var mt = new MatTransform();
                        if (nif.GetNodeTransformToGlobal(name, mt))
                        {
                            map[name] = NifTransform.FromMatTransform(mt);
                        }
                    }
                }
            }
            finally
            {
                if (tempPath != null && File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { }
                }
            }
        }

        lock (_lock)
        {
            _bones = map;
        }
    }

    public bool TryGetBoneWorldTransform(string boneName, out NifTransform transform)
    {
        lock (_lock)
        {
            return _bones.TryGetValue(boneName, out transform);
        }
    }
}
