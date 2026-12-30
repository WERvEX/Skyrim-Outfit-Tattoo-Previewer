using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using SkiaSharp;

namespace SkyrimPreview.Desktop;

internal static class DependencyCheck
{
    public const string VcRedistX64Url = "https://aka.ms/vs/17/release/vc_redist.x64.exe";
    public const string WebView2EvergreenUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";

    public sealed record NativeCheckResult(bool Ok, string? ErrorDetail, bool LikelyMissingVcRedist = false);

    public sealed record WebView2CheckResult(
        bool LoaderOk,
        bool RuntimeAvailable,
        string? BrowserVersion,
        string? ErrorDetail);

    public static NativeCheckResult CheckNifly()
    {
        try
        {
            using var _ = new nifly.NifFile();
            return new NativeCheckResult(true, null);
        }
        catch (Exception ex)
        {
            var root = UnwrapException(ex);
            bool likelyVcMissing =
                root is DllNotFoundException or BadImageFormatException ||
                root.Message.Contains("MSVCP140", StringComparison.OrdinalIgnoreCase) ||
                root.Message.Contains("VCRUNTIME140", StringComparison.OrdinalIgnoreCase) ||
                root.Message.Contains("nifly", StringComparison.OrdinalIgnoreCase) ||
                root.Message.Contains("0x8007007E", StringComparison.OrdinalIgnoreCase);

            return new NativeCheckResult(false, root.Message, likelyVcMissing);
        }
    }

    public static NativeCheckResult CheckSkiaSharp()
    {
        try
        {
            using var bitmap = new SKBitmap(4, 4, SKColorType.Rgba8888, SKAlphaType.Premul);
            bitmap.Erase(SKColors.Transparent);
            using var image = SKImage.FromBitmap(bitmap);
            if (image == null)
            {
                return new NativeCheckResult(false, "Failed to create SKImage from 4x4 SKBitmap.");
            }
            using var encoded = image.Encode(SKEncodedImageFormat.Webp, 80);
            if (encoded == null || encoded.Size <= 0)
            {
                return new NativeCheckResult(false, "SkiaSharp WebP encoder returned empty output.");
            }
            return new NativeCheckResult(true, null);
        }
        catch (Exception ex)
        {
            var root = UnwrapException(ex);
            return new NativeCheckResult(false, root.Message);
        }
    }

    public static WebView2CheckResult CheckWebView2Loader()
    {
        try
        {
            string version = CoreWebView2Environment.GetAvailableBrowserVersionString();
            bool hasRuntime = !string.IsNullOrWhiteSpace(version);
            return new WebView2CheckResult(true, hasRuntime, hasRuntime ? version : null, null);
        }
        catch (WebView2RuntimeNotFoundException ex)
        {
            return new WebView2CheckResult(true, false, null, ex.Message);
        }
        catch (Exception ex)
        {
            var root = UnwrapException(ex);
            return new WebView2CheckResult(false, false, null, root.Message);
        }
    }

    public static bool OpenUrlInDefaultBrowser(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
            {
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static Exception UnwrapException(Exception ex)
    {
        Exception current = ex;
        while (current is TypeInitializationException && current.InnerException != null)
        {
            current = current.InnerException;
        }
        return current;
    }
}
