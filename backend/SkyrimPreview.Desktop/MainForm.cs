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
    private readonly bool _forceBrowserMode;
    private Panel? _browserHostPanel;
    private WebApplication? _webApp;
    private bool _shuttingDown;

    private static bool Chinese => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
    private static string UiFontName => Chinese ? "Microsoft YaHei UI" : "Segoe UI";

    public MainForm(bool forceBrowserMode = false)
    {
        _forceBrowserMode = forceBrowserMode;
        Text = (Chinese ? "Skyrim 3D 服装与纹身预览器" : "Skyrim Outfit & Tattoo Previewer");
        Size = new Size(1480, 920);
        MinimumSize = new Size(1024, 680);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(17, 19, 24);
        ForeColor = Color.FromArgb(230, 233, 239);

        _statusLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = (Chinese ? "正在启动本地只读预览服务..." : "Starting local preview service..."),
            TextAlign = ContentAlignment.MiddleCenter,
            Font = new Font(UiFontName, 11f, FontStyle.Regular),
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
                Description = string.IsNullOrWhiteSpace(title) ? (Chinese ? "请选择文件夹" : "Select a folder") : title,
                UseDescriptionForTitle = true,
                ShowNewFolderButton = false
            };
            if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
            {
                dlg.InitialDirectory = initialPath;
                dlg.SelectedPath = initialPath;
            }
            Activate();
            return dlg.ShowDialog(this) == DialogResult.OK ? dlg.SelectedPath : null;
        }

        return InvokeRequired ? Invoke(Execute) : Execute();
    }

    private async void OnMainFormLoad(object? sender, EventArgs e)
    {
        try
        {
            var niflyCheck = DependencyCheck.CheckNifly();
            if (!niflyCheck.Ok)
            {
                string message = Chinese
                    ? $"无法加载 NIF 解析核心组件（niflycpp.dll）。\n\n这通常是由于缺少 Microsoft Visual C++ 2015–2022 Redistributable (x64) 运行库导致的。\n\n技术信息：{niflyCheck.ErrorDetail}\n\n是否现在在浏览器中打开微软官方下载页面？"
                    : $"Failed to load the NIF parsing library (niflycpp.dll).\n\nThis usually means Microsoft Visual C++ 2015–2022 Redistributable (x64) is missing.\n\nDetails: {niflyCheck.ErrorDetail}\n\nOpen the official Microsoft download page in your browser now?";

                var choice = MessageBox.Show(
                    this,
                    message,
                    Chinese ? "缺少运行库组件" : "Missing Runtime Library",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Error);
                if (choice == DialogResult.Yes)
                {
                    DependencyCheck.OpenUrlInDefaultBrowser(DependencyCheck.VcRedistX64Url);
                }
                Close();
                return;
            }

            var skiaCheck = DependencyCheck.CheckSkiaSharp();
            if (!skiaCheck.Ok)
            {
                MessageBox.Show(
                    this,
                    Chinese
                        ? $"无法初始化图像处理组件（SkiaSharp / libSkiaSharp.dll）。\n请重新完整解压发布压缩包后再试。\n\n技术信息：{skiaCheck.ErrorDetail}"
                        : $"Failed to initialize the image processing library (SkiaSharp / libSkiaSharp.dll).\nPlease re-extract the complete release archive and try again.\n\nDetails: {skiaCheck.ErrorDetail}",
                    Chinese ? "启动失败" : "Startup Failed",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Close();
                return;
            }

            string appRoot = AppSettings.ResolveAppRootDir();
            string dataRoot = AppSettings.ResolveDataRootDir(appRoot);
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
                    (Chinese ? $"未找到前端静态资源：{webRoot}\n请先运行前端构建（npm run build）。" : $"Frontend assets missing at {webRoot}. Run npm run build first."),
                    (Chinese ? "启动失败" : "Startup failed"),
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Error);
                Close();
                return;
            }

            _webApp = PreviewServerHost.BuildApp([], new PreviewServerHost.HostOptions(
                AppRootDir: dataRoot,
                WebRootPath: webRoot,
                BindUrl: "http://127.0.0.1:0",
                BrowseFolder: BrowseFolderOnUiThread,
                EmbeddedWebRootAssembly: typeof(MainForm).Assembly));

            await _webApp.StartAsync();
            string localUrl = _webApp.Urls.FirstOrDefault() ?? throw new InvalidOperationException((Chinese ? "本地服务未分配监听地址。" : "The local server has no listening address."));

            if (_forceBrowserMode)
            {
                SwitchToBrowserHostMode(localUrl, isFallback: false);
                return;
            }

            var settings = _webApp.Services.GetService(typeof(AppSettings)) as AppSettings ?? new AppSettings();
            string cacheDir = settings.ResolveCacheDir(dataRoot);
            string webViewDataDir = Path.Combine(cacheDir, "webview2");
            Directory.CreateDirectory(webViewDataDir);

            try
            {
                CoreWebView2Environment env = await CoreWebView2Environment.CreateAsync(null, webViewDataDir);
                await _webView.EnsureCoreWebView2Async(env);
                _webView.CoreWebView2.Settings.IsStatusBarEnabled = false;
                _webView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = true;
                _webView.CoreWebView2.Settings.IsZoomControlEnabled = false;
                _webView.CoreWebView2.DocumentTitleChanged += (_, _) => Text = _webView.CoreWebView2.DocumentTitle;
                _webView.Source = new Uri(localUrl);
                _webView.Visible = true;
                _statusLabel.Visible = false;
            }
            catch (WebView2RuntimeNotFoundException ex)
            {
                HandleWebView2Fallback(localUrl, ex, isNotFound: true);
            }
            catch (Exception ex)
            {
                HandleWebView2Fallback(localUrl, ex, isNotFound: false);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                (Chinese ? $"启动失败：{ex.Message}" : $"Startup failed: {ex.Message}"),
                (Chinese ? "Skyrim 3D 预览器" : "Skyrim Preview"),
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            Close();
        }
    }

    private void HandleWebView2Fallback(string localUrl, Exception ex, bool isNotFound)
    {
        string message = Chinese
            ? (isNotFound
                ? "当前系统未检测到 Microsoft Edge WebView2 Runtime。\n\n[是] 立即用系统默认浏览器打开（无需安装 WebView2）\n[否] 打开 WebView2 Evergreen 官方下载页面\n[取消] 退出程序"
                : $"内置 WebView2 视图初始化失败：\n{ex.Message}\n\n[是] 立即用系统默认浏览器打开\n[否] 打开 WebView2 Evergreen 官方下载页面\n[取消] 退出程序")
            : (isNotFound
                ? "Microsoft Edge WebView2 Runtime was not found on this system.\n\n[Yes] Open immediately in your default browser (no WebView2 required)\n[No] Open the official WebView2 Evergreen download page\n[Cancel] Exit"
                : $"Failed to initialize the embedded WebView2 view:\n{ex.Message}\n\n[Yes] Open immediately in your default browser\n[No] Open the official WebView2 Evergreen download page\n[Cancel] Exit");

        var choice = MessageBox.Show(
            this,
            message,
            Chinese ? "WebView2 不可用" : "WebView2 Unavailable",
            MessageBoxButtons.YesNoCancel,
            MessageBoxIcon.Warning);

        if (choice == DialogResult.Yes)
        {
            SwitchToBrowserHostMode(localUrl, isFallback: true);
        }
        else if (choice == DialogResult.No)
        {
            DependencyCheck.OpenUrlInDefaultBrowser(DependencyCheck.WebView2EvergreenUrl);
            Close();
        }
        else
        {
            Close();
        }
    }

    private void SwitchToBrowserHostMode(string localUrl, bool isFallback)
    {
        _webView.Visible = false;
        _statusLabel.Visible = false;

        if (_browserHostPanel != null)
        {
            Controls.Remove(_browserHostPanel);
            _browserHostPanel.Dispose();
        }

        MinimumSize = new Size(520, 280);
        Size = new Size(640, 340);
        CenterToScreen();

        var panel = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Color.FromArgb(17, 19, 24),
            Padding = new Padding(24)
        };

        var titleLabel = new Label
        {
            Dock = DockStyle.Top,
            Height = 36,
            Text = Chinese ? "本地预览服务已启动（浏览器模式）" : "Local Preview Server Running (Browser Mode)",
            Font = new Font(UiFontName, 13f, FontStyle.Bold),
            ForeColor = Color.FromArgb(240, 243, 248)
        };

        var descLabel = new Label
        {
            Dock = DockStyle.Top,
            Height = 64,
            Text = Chinese
                ? "预览界面将在系统默认浏览器中打开。\n本程序以纯本地离线、严格只读模式运行；关闭此窗口将停止本地预览服务。"
                : "The preview interface opens in your default browser.\nThis tool runs 100% offline in strictly read-only mode. Closing this window stops the local server.",
            Font = new Font(UiFontName, 9.5f, FontStyle.Regular),
            ForeColor = Color.FromArgb(180, 190, 210),
            Padding = new Padding(0, 6, 0, 6)
        };

        var urlBox = new TextBox
        {
            Dock = DockStyle.Top,
            ReadOnly = true,
            Text = localUrl,
            Font = new Font("Consolas", 10f, FontStyle.Regular),
            BackColor = Color.FromArgb(26, 30, 38),
            ForeColor = Color.FromArgb(148, 210, 255),
            BorderStyle = BorderStyle.FixedSingle
        };

        var copyStatus = new Label
        {
            Dock = DockStyle.Top,
            Height = 24,
            Text = "",
            Font = new Font(UiFontName, 8.5f, FontStyle.Regular),
            ForeColor = Color.FromArgb(134, 214, 152),
            Padding = new Padding(0, 6, 0, 0)
        };

        var buttonFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom,
            Height = 44,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            Padding = new Padding(0, 6, 0, 0)
        };

        Button CreateButton(string text, bool primary) => new()
        {
            Text = text,
            AutoSize = true,
            MinimumSize = new Size(116, 32),
            Margin = new Padding(0, 0, 10, 0),
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Color.FromArgb(56, 118, 214) : Color.FromArgb(38, 43, 54),
            ForeColor = Color.FromArgb(240, 243, 248),
            Font = new Font(UiFontName, 9f, FontStyle.Regular),
            Cursor = Cursors.Hand
        };

        var openBtn = CreateButton(Chinese ? "在浏览器打开" : "Open in Browser", primary: true);
        openBtn.FlatAppearance.BorderColor = Color.FromArgb(80, 140, 232);
        openBtn.Click += (_, _) => DependencyCheck.OpenUrlInDefaultBrowser(localUrl);

        var copyBtn = CreateButton(Chinese ? "复制地址" : "Copy URL", primary: false);
        copyBtn.FlatAppearance.BorderColor = Color.FromArgb(66, 74, 92);
        copyBtn.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(localUrl);
                copyStatus.Text = Chinese ? "已复制本地地址到剪贴板。" : "Local URL copied to clipboard.";
            }
            catch
            {
                copyStatus.Text = Chinese ? "复制失败，请手动选中复制。" : "Failed to copy. Please copy the URL manually.";
            }
        };

        buttonFlow.Controls.Add(openBtn);
        buttonFlow.Controls.Add(copyBtn);

        if (isFallback)
        {
            var wv2Btn = CreateButton(Chinese ? "下载 WebView2" : "Download WebView2", primary: false);
            wv2Btn.FlatAppearance.BorderColor = Color.FromArgb(66, 74, 92);
            wv2Btn.Click += (_, _) => DependencyCheck.OpenUrlInDefaultBrowser(DependencyCheck.WebView2EvergreenUrl);
            buttonFlow.Controls.Add(wv2Btn);
        }

        // Add in reverse DockStyle.Top stacking order so top-most control renders first.
        panel.Controls.Add(buttonFlow);
        panel.Controls.Add(copyStatus);
        panel.Controls.Add(urlBox);
        panel.Controls.Add(descLabel);
        panel.Controls.Add(titleLabel);

        _browserHostPanel = panel;
        Controls.Add(panel);
        panel.BringToFront();

        DependencyCheck.OpenUrlInDefaultBrowser(localUrl);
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
