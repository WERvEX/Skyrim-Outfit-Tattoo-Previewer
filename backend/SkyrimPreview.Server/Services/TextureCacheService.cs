using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using BCnEncoder.Shared.ImageFiles;
using Pfim;
using SkiaSharp;

namespace SkyrimPreview.Server.Services;

public sealed class TextureCacheService
{
    private readonly Mo2VfsService _vfs;
    private readonly string _texturesCacheDir;
    private readonly string _thumbsCacheDir;
    private readonly int _defaultMaxSize;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public TextureCacheService(Mo2VfsService vfs, string cacheDir, int defaultMaxSize)
    {
        _vfs = vfs;
        _texturesCacheDir = Path.Combine(cacheDir, "textures");
        _thumbsCacheDir = Path.Combine(cacheDir, "thumbs");
        _defaultMaxSize = defaultMaxSize;
        Directory.CreateDirectory(_texturesCacheDir);
        Directory.CreateDirectory(_thumbsCacheDir);
    }

    public async Task<string?> GetOrCreateWebpAsync(
        string virtualPath,
        int? requestedMaxSize,
        string? tintMaskPath,
        string? alphaMaskPath,
        CancellationToken ct)
    {
        string norm = Mo2VfsService.NormalizePath(virtualPath);
        if (string.IsNullOrEmpty(norm)) return null;

        string normTint = NormalizeMaskPath(tintMaskPath);
        string normAlpha = NormalizeMaskPath(alphaMaskPath);

        int maxSize = requestedMaxSize.HasValue && requestedMaxSize.Value > 0
            ? Math.Clamp(requestedMaxSize.Value, 64, 4096)
            : _defaultMaxSize;

        if (!_vfs.TryOpenRead(norm, out var stream, out var src) || stream == null)
            return null;

        Stream? tintStream = null;
        VfsSourceInfo? tintSrc = null;
        if (normTint.Length > 0 && _vfs.TryOpenRead(normTint, out var ts, out var tInfo) && ts != null)
        {
            tintStream = ts;
            tintSrc = tInfo;
        }

        Stream? alphaStream = null;
        VfsSourceInfo? alphaSrc = null;
        if (normAlpha.Length > 0 && _vfs.TryOpenRead(normAlpha, out var aSt, out var aInfo) && aSt != null)
        {
            alphaStream = aSt;
            alphaSrc = aInfo;
        }

        var keySb = new StringBuilder();
        keySb.Append(norm).Append('|').Append(src.Kind).Append('|').Append(src.Owner)
             .Append('|').Append(src.Size).Append('|').Append(src.LastWriteTicks).Append('|').Append(maxSize);
        if (tintSrc != null)
            keySb.Append("|tintv2:").Append(normTint).Append('|').Append(tintSrc.Size).Append('|').Append(tintSrc.LastWriteTicks);
        if (alphaSrc != null)
            keySb.Append("|alpha:").Append(normAlpha).Append('|').Append(alphaSrc.Size).Append('|').Append(alphaSrc.LastWriteTicks);

        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keySb.ToString()))).ToLowerInvariant()[..32];
        string outPath = Path.Combine(_texturesCacheDir, $"{hash}.webp");

        if (File.Exists(outPath))
        {
            await stream.DisposeAsync();
            if (tintStream != null) await tintStream.DisposeAsync();
            if (alphaStream != null) await alphaStream.DisposeAsync();
            return outPath;
        }

        var gate = _locks.GetOrAdd(hash, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (File.Exists(outPath))
            {
                await stream.DisposeAsync();
                if (tintStream != null) await tintStream.DisposeAsync();
                if (alphaStream != null) await alphaStream.DisposeAsync();
                return outPath;
            }

            byte[] ddsBytes;
            using (stream)
            {
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, ct);
                ddsBytes = ms.ToArray();
            }

            byte[]? tintBytes = null;
            if (tintStream != null)
            {
                using (tintStream)
                {
                    using var ms = new MemoryStream();
                    await tintStream.CopyToAsync(ms, ct);
                    tintBytes = ms.ToArray();
                }
            }

            byte[]? alphaBytes = null;
            if (alphaStream != null)
            {
                using (alphaStream)
                {
                    using var ms = new MemoryStream();
                    await alphaStream.CopyToAsync(ms, ct);
                    alphaBytes = ms.ToArray();
                }
            }

            byte[] webpBytes = await Task.Run(() => DecodeAndEncodeWebp(ddsBytes, tintBytes, alphaBytes, maxSize), ct);

            string tmpPath = outPath + $".{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(tmpPath, webpBytes, ct);
            File.Move(tmpPath, outPath, overwrite: true);
            return outPath;
        }
        finally
        {
            gate.Release();
        }
    }

    private static string NormalizeMaskPath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string p = Mo2VfsService.NormalizePath(raw);
        if (p.StartsWith(@"textures\data\", StringComparison.OrdinalIgnoreCase))
            p = p[@"textures\data\".Length..];
        return p;
    }

    public async Task<string?> GetOrCreateTattooThumbAsync(
        string virtualPath,
        int requestedSize,
        CancellationToken ct)
    {
        string norm = Mo2VfsService.NormalizePath(virtualPath);
        if (string.IsNullOrEmpty(norm)) return null;

        int size = Math.Clamp(requestedSize <= 0 ? 192 : requestedSize, 64, 512);
        if (!_vfs.TryOpenRead(norm, out var stream, out var src) || stream == null)
            return null;

        string keyInput = $"thumb|{norm}|{src.Kind}|{src.Owner}|{src.Size}|{src.LastWriteTicks}|{size}";
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keyInput))).ToLowerInvariant()[..32];
        string outPath = Path.Combine(_thumbsCacheDir, $"{hash}.webp");

        if (File.Exists(outPath))
        {
            await stream.DisposeAsync();
            return outPath;
        }

        var gate = _locks.GetOrAdd("t:" + hash, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            if (File.Exists(outPath))
            {
                await stream.DisposeAsync();
                return outPath;
            }

            byte[] ddsBytes;
            using (stream)
            {
                using var ms = new MemoryStream();
                await stream.CopyToAsync(ms, ct);
                ddsBytes = ms.ToArray();
            }

            byte[] webpBytes = await Task.Run(() => BuildSmartCroppedThumbWebp(ddsBytes, size), ct);
            string tmpPath = outPath + $".{Guid.NewGuid():N}.tmp";
            await File.WriteAllBytesAsync(tmpPath, webpBytes, ct);
            File.Move(tmpPath, outPath, overwrite: true);
            return outPath;
        }
        finally
        {
            gate.Release();
        }
    }

    private static byte[] BuildSmartCroppedThumbWebp(byte[] ddsBytes, int targetSize)
    {
        using var bmp = DecodeDdsToBitmap(ddsBytes, Math.Max(targetSize * 2, 512));
        int w = bmp.Width;
        int h = bmp.Height;

        // Fast strided alpha bounding-box scan (up to ~256x256 samples).
        int step = Math.Max(1, Math.Max(w, h) / 256);
        int byteCount = w * h * 4;
        var pixels = new byte[byteCount];
        Marshal.Copy(bmp.GetPixels(), pixels, 0, byteCount);

        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (int y = 0; y < h; y += step)
        {
            int rowBase = y * w * 4;
            for (int x = 0; x < w; x += step)
            {
                byte a = pixels[rowBase + x * 4 + 3];
                if (a > 12)
                {
                    if (x < minX) minX = x;
                    if (x > maxX) maxX = x;
                    if (y < minY) minY = y;
                    if (y > maxY) maxY = y;
                }
            }
        }

        SKRect srcRect;
        if (maxX > minX && maxY > minY)
        {
            int bw = maxX - minX + step;
            int bh = maxY - minY + step;
            float areaRatio = (float)(bw * bh) / (w * h);
            if (areaRatio < 0.80f)
            {
                float cx = minX + bw * 0.5f;
                float cy = minY + bh * 0.5f;
                float side = Math.Max(bw, bh) * 1.12f;
                side = Math.Min(side, Math.Max(w, h));
                float sx = Math.Clamp(cx - side * 0.5f, 0, Math.Max(0, w - side));
                float sy = Math.Clamp(cy - side * 0.5f, 0, Math.Max(0, h - side));
                srcRect = new SKRect(sx, sy, Math.Min(w, sx + side), Math.Min(h, sy + side));
            }
            else
            {
                srcRect = new SKRect(0, 0, w, h);
            }
        }
        else
        {
            srcRect = new SKRect(0, 0, w, h);
        }

        var dstInfo = new SKImageInfo(targetSize, targetSize, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var outBmp = new SKBitmap(dstInfo);
        using (var canvas = new SKCanvas(outBmp))
        {
            canvas.Clear(SKColors.Transparent);
            // Fit srcRect cleanly inside targetSize x targetSize preserving aspect ratio.
            float sw = Math.Max(1, srcRect.Width);
            float sh = Math.Max(1, srcRect.Height);
            float scale = Math.Min(targetSize / sw, targetSize / sh);
            float dw = sw * scale;
            float dh = sh * scale;
            float dx = (targetSize - dw) * 0.5f;
            float dy = (targetSize - dh) * 0.5f;
            var dstRect = new SKRect(dx, dy, dx + dw, dy + dh);

            using var srcImg = SKImage.FromBitmap(bmp);
            canvas.DrawImage(srcImg, srcRect, dstRect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        using var outImg = SKImage.FromBitmap(outBmp);
        using var data = outImg.Encode(SKEncodedImageFormat.Webp, 85);
        if (data == null)
            throw new InvalidOperationException("SkiaSharp failed to encode tattoo thumbnail WebP.");
        return data.ToArray();
    }

    private static byte[] DecodeAndEncodeWebp(byte[] ddsBytes, byte[]? tintBytes, byte[]? alphaBytes, int maxSize)
    {
        using var bitmap = DecodeDdsToBitmap(ddsBytes, maxSize);
        SKBitmap toEncode = bitmap;
        SKBitmap? resized = null;
        try
        {
            if (maxSize > 0 && (bitmap.Width > maxSize || bitmap.Height > maxSize))
            {
                float scale = Math.Min((float)maxSize / bitmap.Width, (float)maxSize / bitmap.Height);
                int nw = Math.Max(1, (int)MathF.Round(bitmap.Width * scale));
                int nh = Math.Max(1, (int)MathF.Round(bitmap.Height * scale));
                var info = new SKImageInfo(nw, nh, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                resized = bitmap.Resize(info, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
                if (resized != null)
                    toEncode = resized;
            }

            int byteCount = toEncode.Width * toEncode.Height * 4;
            byte[]? dstPixels = null;

            if (tintBytes != null && tintBytes.Length > 0)
            {
                using var tintBmp = DecodeDdsToBitmap(tintBytes, Math.Max(toEncode.Width, toEncode.Height));
                using var tintResized = tintBmp.Width != toEncode.Width || tintBmp.Height != toEncode.Height
                    ? tintBmp.Resize(new SKImageInfo(toEncode.Width, toEncode.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                    : null;
                var tintAligned = tintResized ?? tintBmp;
                if (tintAligned.Width == toEncode.Width && tintAligned.Height == toEncode.Height)
                {
                    dstPixels ??= CopyPixels(toEncode, byteCount);
                    var srcTint = CopyPixels(tintAligned, byteCount);

                    // White-balance normalize FaceGen tintmask background using 4x4 corner samples
                    // so baked actor skin-tone darkening/color-cast doesn't create a neck seam.
                    int tw = tintAligned.Width;
                    int th = tintAligned.Height;
                    long sumR = 0, sumG = 0, sumB = 0;
                    int sampleCount = 0;
                    int block = Math.Min(4, Math.Min(tw, th));
                    int[] cornerX = [0, tw - block];
                    int[] cornerY = [0, th - block];
                    foreach (int cy in cornerY)
                    {
                        foreach (int cx in cornerX)
                        {
                            for (int dy = 0; dy < block; dy++)
                            {
                                int rowBase = (cy + dy) * tw * 4;
                                for (int dx = 0; dx < block; dx++)
                                {
                                    int idx = rowBase + (cx + dx) * 4;
                                    sumR += srcTint[idx];
                                    sumG += srcTint[idx + 1];
                                    sumB += srcTint[idx + 2];
                                    sampleCount++;
                                }
                            }
                        }
                    }

                    float bgR = sampleCount > 0 ? (float)sumR / sampleCount : 255f;
                    float bgG = sampleCount > 0 ? (float)sumG / sampleCount : 255f;
                    float bgB = sampleCount > 0 ? (float)sumB / sampleCount : 255f;
                    float scaleR = bgR >= 32f ? 255f / bgR : 1f;
                    float scaleG = bgG >= 32f ? 255f / bgG : 1f;
                    float scaleB = bgB >= 32f ? 255f / bgB : 1f;

                    for (int i = 0; i < byteCount; i += 4)
                    {
                        float tr = MathF.Min(255f, srcTint[i] * scaleR);
                        float tg = MathF.Min(255f, srcTint[i + 1] * scaleG);
                        float tb = MathF.Min(255f, srcTint[i + 2] * scaleB);
                        dstPixels[i] = (byte)Math.Clamp((int)MathF.Round(dstPixels[i] * tr / 255f), 0, 255);
                        dstPixels[i + 1] = (byte)Math.Clamp((int)MathF.Round(dstPixels[i + 1] * tg / 255f), 0, 255);
                        dstPixels[i + 2] = (byte)Math.Clamp((int)MathF.Round(dstPixels[i + 2] * tb / 255f), 0, 255);
                    }
                }
            }

            if (alphaBytes != null && alphaBytes.Length > 0)
            {
                using var alphaBmp = DecodeDdsToBitmap(alphaBytes, Math.Max(toEncode.Width, toEncode.Height));
                using var alphaResized = alphaBmp.Width != toEncode.Width || alphaBmp.Height != toEncode.Height
                    ? alphaBmp.Resize(new SKImageInfo(toEncode.Width, toEncode.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear))
                    : null;
                var alphaAligned = alphaResized ?? alphaBmp;
                if (alphaAligned.Width == toEncode.Width && alphaAligned.Height == toEncode.Height)
                {
                    dstPixels ??= CopyPixels(toEncode, byteCount);
                    var srcAlpha = CopyPixels(alphaAligned, byteCount);
                    for (int i = 0; i < byteCount; i += 4)
                    {
                        dstPixels[i + 3] = (byte)((dstPixels[i + 3] * srcAlpha[i] + 127) / 255);
                    }
                }
            }

            if (dstPixels != null)
                Marshal.Copy(dstPixels, 0, toEncode.GetPixels(), byteCount);

            using var img = SKImage.FromBitmap(toEncode);
            using var data = img.Encode(SKEncodedImageFormat.Webp, 90);
            if (data == null)
                throw new InvalidOperationException("SkiaSharp failed to encode WebP.");
            return data.ToArray();
        }
        finally
        {
            resized?.Dispose();
        }
    }

    private static byte[] CopyPixels(SKBitmap bmp, int byteCount)
    {
        var arr = new byte[byteCount];
        Marshal.Copy(bmp.GetPixels(), arr, 0, byteCount);
        return arr;
    }

    private static SKBitmap DecodeDdsToBitmap(byte[] ddsBytes, int desiredMinDim = 0)
    {
        Exception? bcError = null;
        try
        {
            using var ms = new MemoryStream(ddsBytes, writable: false);
            var decoder = new BcDecoder();
            var dds = DdsFile.Load(ms);
            if (dds.Faces.Count > 0 && dds.Faces[0].MipMaps.Length > 0)
            {
                var fmt = decoder.GetFormat(dds);
                var mips = dds.Faces[0].MipMaps;
                var chosen = mips[0];
                // Fast-path: pick the smallest mipmap still >= desiredMinDim to avoid decoding 4K/8K mip[0].
                if (desiredMinDim > 0 && mips.Length > 1)
                {
                    for (int i = mips.Length - 1; i >= 0; i--)
                    {
                        var m = mips[i];
                        if (Math.Max(m.Width, m.Height) >= (uint)desiredMinDim)
                        {
                            chosen = m;
                            break;
                        }
                    }
                }

                var raw = decoder.DecodeRaw(chosen.Data, (int)chosen.Width, (int)chosen.Height, fmt);
                int w = (int)chosen.Width;
                int h = (int)chosen.Height;
                var info = new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Unpremul);
                var bmp = new SKBitmap(info);
                unsafe
                {
                    // Single bulk copy of RGBA32 pixels into SKBitmap without allocating a second 67MB buffer.
                    var srcBytes = MemoryMarshal.AsBytes(raw.AsSpan());
                    var dstBytes = new Span<byte>((void*)bmp.GetPixels(), w * h * 4);
                    srcBytes[..dstBytes.Length].CopyTo(dstBytes);
                }
                return bmp;
            }
            throw new InvalidDataException("DDS contains no faces/mipmaps.");
        }
        catch (Exception ex)
        {
            bcError = ex;
        }

        // Fallback via Pfim for uncompressed / legacy DDS variants.
        try
        {
            using var ms = new MemoryStream(ddsBytes, writable: false);
            using var image = Pfimage.FromStream(ms);
            int w = image.Width;
            int h = image.Height;
            int stride = image.Stride;
            byte[] src = image.Data;
            var rgba = new byte[w * h * 4];

            switch (image.Format)
            {
                case ImageFormat.Rgba32:
                    for (int y = 0; y < h; y++)
                    {
                        int sRow = y * stride;
                        int dRow = y * w * 4;
                        for (int x = 0; x < w; x++)
                        {
                            // Pfim outputs BGRA byte order for Rgba32.
                            int s = sRow + x * 4;
                            int d = dRow + x * 4;
                            rgba[d] = src[s + 2];
                            rgba[d + 1] = src[s + 1];
                            rgba[d + 2] = src[s];
                            rgba[d + 3] = src[s + 3];
                        }
                    }
                    break;
                case ImageFormat.Rgb24:
                    for (int y = 0; y < h; y++)
                    {
                        int sRow = y * stride;
                        int dRow = y * w * 4;
                        for (int x = 0; x < w; x++)
                        {
                            int s = sRow + x * 3;
                            int d = dRow + x * 4;
                            rgba[d] = src[s + 2];
                            rgba[d + 1] = src[s + 1];
                            rgba[d + 2] = src[s];
                            rgba[d + 3] = 255;
                        }
                    }
                    break;
                case ImageFormat.Rgb8:
                    for (int y = 0; y < h; y++)
                    {
                        int sRow = y * stride;
                        int dRow = y * w * 4;
                        for (int x = 0; x < w; x++)
                        {
                            byte v = src[sRow + x];
                            int d = dRow + x * 4;
                            rgba[d] = v;
                            rgba[d + 1] = v;
                            rgba[d + 2] = v;
                            rgba[d + 3] = 255;
                        }
                    }
                    break;
                default:
                    throw new NotSupportedException($"Unsupported Pfim DDS format: {image.Format}");
            }

            return CreateBitmapFromRgba(w, h, rgba);
        }
        catch (Exception pfimEx)
        {
            throw new InvalidOperationException($"Failed to decode DDS (BCnEncoder: {bcError?.Message}; Pfim: {pfimEx.Message})");
        }
    }

    private static SKBitmap CreateBitmapFromRgba(int width, int height, byte[] rgba)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var bmp = new SKBitmap(info);
        Marshal.Copy(rgba, 0, bmp.GetPixels(), rgba.Length);
        return bmp;
    }
}
