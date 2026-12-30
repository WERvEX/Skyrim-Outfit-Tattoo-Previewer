using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using SkyrimPreview.Server;
using SkyrimPreview.Server.Config;

namespace SkyrimPreview.Desktop;

internal static class Program
{
    private static bool Chinese => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--verify", StringComparison.OrdinalIgnoreCase)))
        {
            return RunHeadlessVerifyAsync().GetAwaiter().GetResult();
        }

        bool forceBrowserMode = args.Any(a => string.Equals(a, "--browser", StringComparison.OrdinalIgnoreCase));

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            string logPath = WriteCrashLog("UI Thread Exception", e.Exception);
            MessageBox.Show(
                Chinese
                    ? $"程序发生未处理的错误：\n{e.Exception.Message}\n\n错误日志已写入：\n{logPath}"
                    : $"An unexpected error occurred:\n{e.Exception.Message}\n\nCrash log written to:\n{logPath}",
                Chinese ? "Skyrim 3D 预览器 - 错误" : "Skyrim Preview - Error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                WriteCrashLog($"Unhandled Exception (Terminating={e.IsTerminating})", ex);
            }
            else
            {
                WriteCrashLog($"Unhandled Non-Exception Object (Terminating={e.IsTerminating})",
                    new Exception(e.ExceptionObject?.ToString() ?? "Unknown error"));
            }
        };

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm(forceBrowserMode));
        return 0;
    }

    private static string WriteCrashLog(string context, Exception ex)
    {
        string logDir;
        try
        {
            logDir = AppSettings.ResolveDataRootDir(AppSettings.ResolveAppRootDir());
        }
        catch
        {
            logDir = AppContext.BaseDirectory;
        }

        string logPath = Path.Combine(logDir, "crash.log");
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}] {context}");
            sb.AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");
            sb.AppendLine($"OS: {RuntimeInformation.OSDescription}");
            sb.AppendLine(ex.ToString());
            sb.AppendLine(new string('-', 60));
            File.AppendAllText(logPath, sb.ToString(), Encoding.UTF8);
        }
        catch
        {
            // Ignore secondary logging failures during crash handling.
        }
        return logPath;
    }

    private static async Task<int> RunHeadlessVerifyAsync()
    {
        string dataRoot = AppSettings.ResolveDataRootDir(AppSettings.ResolveAppRootDir());
        Console.WriteLine($"VERIFY Runtime={RuntimeInformation.FrameworkDescription} Arch={RuntimeInformation.ProcessArchitecture} SingleFile={string.IsNullOrEmpty(typeof(Program).Assembly.Location)}");

        var niflyCheck = DependencyCheck.CheckNifly();
        var skiaCheck = DependencyCheck.CheckSkiaSharp();
        var wv2Check = DependencyCheck.CheckWebView2Loader();

        await using var app = PreviewServerHost.BuildApp([], new PreviewServerHost.HostOptions(
            AppRootDir: dataRoot,
            WebRootPath: "", // Force embedded wwwroot verification
            BindUrl: "http://127.0.0.1:0",
            BrowseFolder: null,
            EmbeddedWebRootAssembly: typeof(MainForm).Assembly));

        await app.StartAsync();
        try
        {
            string url = app.Urls.First();
            using var http = new HttpClient { BaseAddress = new Uri(url) };

            var rootRes = await http.GetAsync("/");
            string rootHtml = await rootRes.Content.ReadAsStringAsync();
            Console.WriteLine($"VERIFY GET / => {(int)rootRes.StatusCode} ({rootRes.Content.Headers.ContentType}) len={rootHtml.Length}");

            var stJson = await http.GetStringAsync("/api/status");
            Console.WriteLine($"VERIFY GET /api/status => {stJson}");

            bool hasAsset = false;
            var jsMatch = System.Text.RegularExpressions.Regex.Match(rootHtml, @"/assets/[^""]+\.js");
            if (jsMatch.Success)
            {
                var jsRes = await http.GetAsync(jsMatch.Value);
                hasAsset = jsRes.IsSuccessStatusCode;
                Console.WriteLine($"VERIFY GET {jsMatch.Value} => {(int)jsRes.StatusCode} ({jsRes.Content.Headers.ContentType})");
            }

            if (!niflyCheck.Ok)
                Console.WriteLine($"VERIFY NiflyError => {niflyCheck.ErrorDetail}");
            if (!skiaCheck.Ok)
                Console.WriteLine($"VERIFY SkiaError => {skiaCheck.ErrorDetail}");
            if (!wv2Check.LoaderOk)
                Console.WriteLine($"VERIFY WebView2LoaderError => {wv2Check.ErrorDetail}");

            Console.WriteLine($"VERIFY NiflyOK={niflyCheck.Ok}");
            Console.WriteLine($"VERIFY SkiaOK={skiaCheck.Ok}");
            Console.WriteLine($"VERIFY WebView2LoaderOK={wv2Check.LoaderOk} WebView2Version={wv2Check.BrowserVersion ?? "missing"}");
            Console.WriteLine($"VERIFY EmbeddedAssetOK={hasAsset}");

            return rootRes.IsSuccessStatusCode && hasAsset && niflyCheck.Ok && skiaCheck.Ok && wv2Check.LoaderOk ? 0 : 1;
        }
        finally
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await app.StopAsync(cts.Token);
        }
    }
}
