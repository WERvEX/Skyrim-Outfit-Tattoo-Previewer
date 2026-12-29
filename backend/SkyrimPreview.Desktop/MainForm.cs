using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.AspNetCore.Builder;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using SkyrimPreview.Server;
using SkyrimPreview.Server.Config;

namespace SkyrimPreview.Desktop;

public sealed class MainForm : Form
{
    private const int DwmwaUseImmersiveDarkMode = 20;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly WebView2 _webView;
    private readonly Label _statusLabel;
    private WebApplication? _webApp;
    private bool _shuttingDown;

    public MainForm()
    {
        Text = "Skyrim 3D 服装与纹身预览器";
        Size = new Size(1480, 920);
        MinimumSize = new Size(1024, 680);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(17, 19, 24);
        ForeColor = Color.FromArgb(230, 233, 239);

        _statusLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "正在启动本地只读预览服务...",
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Regular),
            ForeColor = Color.FromArgb(180, 190, 210),
            BackColor = Color.FromArgb(17, 19, 24)
        };

        _webView = new WebView2
        {
            Dock = DockStyle.Fill,
            Visible = false,
            DefaultBackgroundColor = Color.FromArgb(17, 19, 24)
        };

        Controls.Add(_webView);
        Controls.Add(_statusLabel);

        Load += OnMainFormLoad;
        FormClosing += OnMainFormClosing;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            int dark = 1;
            DwmSetWindowAttribute(Handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        }
        catch
        {
            // Ignore on older Windows versions without dark titlebar attribute.
        }
    }

    private string? BrowseFolderOnUiThread(string? title, string? initialPath)
    {
        if (IsDisposed || Disposing) return null;

        string? Execute()
        {
            using var dlg = new FolderBrowserDialog
            {
                Description = string.IsNullOrWhiteSpace(title) ? "请选择文件夹" : title,
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
            {
                dlg.InitialDirectory = initialPath;
                dlg.SelectedPath = initialPath;
            }
            return dlg.ShowDialog(this) == DialogResult.OK ? dlg.SelectedPath : null;
        }

        return InvokeRequired ? Invoke(Execute) : Execute();
    }

    private async void OnMainFormLoad(object? sender, EventArgs e)
    {
        try
        {
            string appRoot = AppSettings.ResolveAppRootDir();
            string webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            bool hasEmbedded = PreviewServerHost.HasEmbeddedWebRoot(typeof(MainForm).Assembly);

            if (!hasEmbedded && !File.Exists(Path.Combine(webRoot, "index.html")))
            {
                webRoot = Path.Combine(appRoot, "backend", "SkyrimPreview.Server", "wwwroot");
            }

            if (!hasEmbedded && !File.Exists(Path.Combine(webRoot, "index.html")))
            {
                MessageBox.Show(
                    this,
                    $"未找到前端静态资源：{webRoot}\n请先运行前端构建（npm run build）。",
                    "启动失败",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Close();
                return;
            }

            _webApp = PreviewServerHost.BuildApp([], new PreviewServerHost.HostOptions(
                AppRootDir: appRoot,
                WebRootPath: webRoot,
                BindUrl: "http://127.0.0.1:0",
                BrowseFolder: BrowseFolderOnUiThread,
                EmbeddedWebRootAssembly: typeof(MainForm).Assembly));

            await _webApp.StartAsync();
            string localUrl = _webApp.Urls.FirstOrDefault() ?? throw new InvalidOperationException("本地服务未分配监听地址。");

            var settings = _webApp.Services.GetService(typeof(AppSettings)) as AppSettings ?? new AppSettings();
            string cacheDir = settings.ResolveCacheDir(appRoot);
            string webViewDataDir = Path.Combine(cacheDir, "webview2");
            Directory.CreateDirectory(webViewDataDir);

            CoreWebView2Environment env;
            try
            {
                env = await CoreWebView2Environment.CreateAsync(null, webViewDataDir);
            }
            catch (WebView2RuntimeNotFoundException)
            {
                MessageBox.Show(
                    this,
                    "当前系统未检测到 Microsoft Edge WebView2 Runtime。\n请先安装 Evergreen WebView2 Runtime，或使用浏览器版启动方式。",
                    "缺少 WebView2 运行时",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Close();
                return;
            }

            await _webView.EnsureCoreWebView2Async(env);
            _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
            _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;
            _webView.Source = new Uri(localUrl);
            _webView.Visible = true;
            _statusLabel.Visible = false;
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"启动失败：{ex.Message}",
                "Skyrim 3D 预览器",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
        }
    }

    private async void OnMainFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_shuttingDown || _webApp == null) return;
        _shuttingDown = true;
        e.Cancel = true;

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await _webApp.StopAsync(cts.Token);
            await _webApp.DisposeAsync();
        }
        catch
        {
            // Ignore shutdown exceptions during app exit.
        }
        finally
        {
            _webApp = null;
            Close();
        }
    }
}
