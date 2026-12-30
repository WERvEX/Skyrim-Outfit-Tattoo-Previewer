using SkyrimPreview.Server;
using SkyrimPreview.Server.Config;

string appRoot = AppSettings.ResolveAppRootDir();
string dataRoot = AppSettings.ResolveDataRootDir(appRoot);
string webRoot = Path.Combine(appRoot, "backend", "SkyrimPreview.Server", "wwwroot");
if (!Directory.Exists(webRoot))
    webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");

var app = PreviewServerHost.BuildApp(args, new PreviewServerHost.HostOptions(
    AppRootDir: dataRoot,
    WebRootPath: webRoot,
    BindUrl: null,
    BrowseFolder: null));

app.Run();
