using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;
using SkyrimPreview.Server;
using SkyrimPreview.Server.Config;

namespace SkyrimPreview.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--verify", StringComparison.OrdinalIgnoreCase)))
        {
            return RunHeadlessVerifyAsync().GetAwaiter().GetResult();
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
        return 0;
    }

    private static async Task<int> RunHeadlessVerifyAsync()
    {
        string appRoot = AppSettings.ResolveAppRootDir();
        await using var app = PreviewServerHost.BuildApp([], new PreviewServerHost.HostOptions(
            AppRootDir: appRoot,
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

            if (Directory.Exists(@"D:\MAOMAO V1RE"))
            {
                var reqContent = new StringContent("{\"mo2Root\":\"D:\\\\MAOMAO V1RE\"}", Encoding.UTF8, "application/json");
                var insRes = await http.PostAsync("/api/config/inspect", reqContent);
                string insJson = await insRes.Content.ReadAsStringAsync();
                Console.WriteLine($"VERIFY POST /api/config/inspect => {(int)insRes.StatusCode} {insJson}");
            }

            bool niflyOk = false;
            try
            {
                using var nf = new nifly.NifFile();
                niflyOk = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"VERIFY NiflyError => {ex.Message}");
            }
            Console.WriteLine($"VERIFY NiflyOK={niflyOk} EmbeddedAssetOK={hasAsset}");

            return rootRes.IsSuccessStatusCode && hasAsset && niflyOk ? 0 : 1;
        }
        finally
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await app.StopAsync(cts.Token);
        }
    }
}
