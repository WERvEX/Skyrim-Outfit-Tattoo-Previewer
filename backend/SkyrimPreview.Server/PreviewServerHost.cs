using System.Reflection;
using Microsoft.AspNetCore.StaticFiles;
using SkyrimPreview.Server.Config;
using SkyrimPreview.Server.Models;
using SkyrimPreview.Server.Services;

namespace SkyrimPreview.Server;

public static class PreviewServerHost
{
    public sealed record PreviewSelection(string Root, string Profile, string Face, string Body, int Weight);

    public sealed record HostOptions(
        string AppRootDir,
        string WebRootPath,
        string? BindUrl = null,
        Func<string?, string?, string?>? BrowseFolder = null,
        Assembly? EmbeddedWebRootAssembly = null);

    public static bool HasEmbeddedWebRoot(Assembly? assembly)
    {
        var asm = assembly ?? Assembly.GetEntryAssembly();
        if (asm == null) return false;
        return asm.GetManifestResourceNames().Any(n =>
            string.Equals(n.Replace('\\', '/'), "wwwroot/index.html", StringComparison.OrdinalIgnoreCase));
    }

    public static WebApplication BuildApp(string[] args, HostOptions options)
    {
        string contentRoot = Directory.Exists(AppContext.BaseDirectory) ? AppContext.BaseDirectory : options.AppRootDir;
        bool useDiskWebRoot = !string.IsNullOrWhiteSpace(options.WebRootPath) &&
                              Directory.Exists(options.WebRootPath) &&
                              File.Exists(Path.Combine(options.WebRootPath, "index.html"));

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = contentRoot,
            WebRootPath = useDiskWebRoot ? options.WebRootPath : null
        });

        // Suppress verbose request logging when embedded in Desktop host.
        if (options.BindUrl == "http://127.0.0.1:0")
        {
            builder.Logging.SetMinimumLevel(LogLevel.Warning);
        }

        var settings = AppSettings.LoadEffective(builder.Configuration, options.AppRootDir);
        string cacheDir = settings.ResolveCacheDir(options.AppRootDir);
        Directory.CreateDirectory(cacheDir);
        Directory.CreateDirectory(Path.Combine(cacheDir, "textures"));
        Directory.CreateDirectory(Path.Combine(cacheDir, "tmp"));

        string? envUrls = Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
        if (!string.IsNullOrWhiteSpace(options.BindUrl))
        {
            builder.WebHost.UseUrls(options.BindUrl);
        }
        else if (string.IsNullOrWhiteSpace(envUrls))
        {
            builder.WebHost.UseUrls("http://127.0.0.1:5177");
        }

        builder.Services.AddCors(policyOptions =>
        {
            policyOptions.AddDefaultPolicy(policy =>
            {
                policy.WithOrigins("http://localhost:5173", "http://127.0.0.1:5173")
                      .AllowAnyHeader()
                      .AllowAnyMethod();
            });
        });

        var vfs = new Mo2VfsService(settings.Mo2Root, settings.GameDataDir, settings.DefaultProfile);
        var presets = new BodySlidePresetService(vfs, settings.DefaultPreset);
        var facePresets = new FacePresetService(vfs, settings.DefaultPreset);
        var armorCatalog = new ArmorCatalogService(vfs);
        var tattooCatalog = new TattooCatalogService(vfs);
        var triMorphs = new TriMorphService(vfs);
        var skeleton = new SkeletonService(vfs, cacheDir);
        var meshService = new NifMeshService(vfs, skeleton, triMorphs, presets, cacheDir);
        var textureCache = new TextureCacheService(vfs, cacheDir, settings.DefaultTextureMaxSize);

        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(vfs);
        builder.Services.AddSingleton(presets);
        builder.Services.AddSingleton(facePresets);
        builder.Services.AddSingleton(armorCatalog);
        builder.Services.AddSingleton(tattooCatalog);
        builder.Services.AddSingleton(triMorphs);
        builder.Services.AddSingleton(skeleton);
        builder.Services.AddSingleton(meshService);
        builder.Services.AddSingleton(textureCache);

        var app = builder.Build();
        app.UseCors();

        Dictionary<string, string>? embeddedAssets = null;
        Assembly? embeddedAsm = null;
        var contentTypes = new FileExtensionContentTypeProvider();

        if (useDiskWebRoot)
        {
            app.UseDefaultFiles();
            app.UseStaticFiles();
        }
        else
        {
            embeddedAsm = options.EmbeddedWebRootAssembly ?? Assembly.GetEntryAssembly();
            embeddedAssets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (embeddedAsm != null)
            {
                foreach (var resName in embeddedAsm.GetManifestResourceNames())
                {
                    string normalized = resName.Replace('\\', '/');
                    if (normalized.StartsWith("wwwroot/", StringComparison.OrdinalIgnoreCase))
                    {
                        string urlPath = "/" + normalized["wwwroot/".Length..];
                        embeddedAssets[urlPath] = resName;
                    }
                }
            }
        }

        StatusResponse BuildStatus()
        {
            var hairs = vfs.IsConfigured ? DiscoverHairOptions(vfs, maxCount: 25) : [];
            return new StatusResponse(
                NeedsSetup: !vfs.IsConfigured,
                CanBrowseFolder: options.BrowseFolder != null,
                ActiveProfile: vfs.ActiveProfile,
                AvailableProfiles: vfs.GetAvailableProfiles(),
                ActiveModCount: vfs.ActiveModCount,
                BsaCount: vfs.IsConfigured ? vfs.BsaCount : 0,
                DefaultPreset: presets.DefaultPresetId,
                PresetCount: presets.PresetCount,
                DefaultHairPath: hairs.FirstOrDefault()?.MeshPath,
                SkeletonPath: SkeletonService.FemaleSkeletonPath,
                Mo2Root: settings.Mo2Root,
                GameDataDir: settings.GameDataDir,
                CacheDir: cacheDir,
                ReadOnlyMode: true);
        }

        string SelectionPath()
        {
            var key = System.Text.Encoding.UTF8.GetBytes(vfs.Mo2Root + "\0" + vfs.ActiveProfile);
            var id = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(key));
            return Path.Combine(cacheDir, $"selection-{id}.json");
        }
        var selectionLock = new object();
        app.MapGet("/api/selection", () =>
        {
            var path = SelectionPath();
            lock (selectionLock)
                return Results.Text(File.Exists(path) ? File.ReadAllText(path) : "null", "application/json");
        });
        app.MapPost("/api/selection", (PreviewSelection selection) =>
        {
            if (selection.Profile != vfs.ActiveProfile || selection.Root != vfs.Mo2Root)
                return Results.Conflict();
            var path = SelectionPath();
            lock (selectionLock)
            {
                Directory.CreateDirectory(cacheDir);
                File.WriteAllText(path + ".tmp", System.Text.Json.JsonSerializer.Serialize(selection, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
                File.Move(path + ".tmp", path, true);
            }
            return Results.Ok();
        });

        app.MapGet("/api/status", () => Results.Ok(BuildStatus()));

        app.MapPost("/api/config/inspect", (ConfigInspectRequest req) =>
            Results.Ok(Mo2ConfigInspector.Inspect(req.Mo2Root, req.GameDataDir)));

        app.MapPost("/api/config/browse", (BrowseFolderRequest req) =>
        {
            if (options.BrowseFolder == null)
                return Results.Ok(new { supported = false, path = (string?)null });
            string? selected = options.BrowseFolder(req.Title, req.InitialPath);
            return Results.Ok(new { supported = true, path = selected });
        });

        app.MapPost("/api/config/apply", (ConfigApplyRequest req) =>
        {
            var inspect = Mo2ConfigInspector.Inspect(req.Mo2Root, req.GameDataDir);
            if (!inspect.Mo2RootValid)
                return Results.BadRequest(new { error = inspect.Message });
            if (!inspect.GameDataValid)
                return Results.BadRequest(new { error = "无效的游戏 Data 目录（未找到 Skyrim.esm）。" });

            string chosenProfile = !string.IsNullOrWhiteSpace(req.DefaultProfile) &&
                                   inspect.Profiles.Any(p => string.Equals(p, req.DefaultProfile.Trim(), StringComparison.OrdinalIgnoreCase))
                ? inspect.Profiles.First(p => string.Equals(p, req.DefaultProfile.Trim(), StringComparison.OrdinalIgnoreCase))
                : inspect.DetectedProfile;

            string chosenPreset = (req.DefaultPreset ?? "").Trim();

            settings.Mo2Root = inspect.Mo2Root;
            settings.GameDataDir = inspect.DetectedGameDataDir;
            settings.DefaultProfile = chosenProfile;
            settings.DefaultPreset = chosenPreset;

            AppSettings.SaveUserConfig(options.AppRootDir, settings);

            vfs.Reconfigure(settings.Mo2Root, settings.GameDataDir, settings.DefaultProfile);
            triMorphs.ClearCache();
            presets.Reload(chosenPreset);
            facePresets.Reload(chosenPreset);
            skeleton.Reload();
            meshService.ClearCache();
            armorCatalog.Reset();
            tattooCatalog.Reset();

            if (vfs.IsConfigured)
            {
                _ = Task.Run(() =>
                {
                    armorCatalog.EnsureIndexed();
                    var st = armorCatalog.GetStatus();
                    Console.WriteLine($"[SkyrimPreview] Armor catalog indexed | Plugins={st.PluginCount} | OutfitPlugins={st.OutfitPluginCount} | Armors={st.TotalArmors} | Time={st.ScanMs}ms");
                });
                _ = Task.Run(() =>
                {
                    tattooCatalog.EnsureIndexed();
                    var tst = tattooCatalog.GetStatus();
                    Console.WriteLine($"[SkyrimPreview] Tattoo catalog indexed | Packs={tst.PackCount} | Items={tst.TotalItems} | Time={tst.ScanMs}ms");
                });
            }

            return Results.Ok(BuildStatus());
        });

        app.MapPost("/api/profile", (SwitchProfileRequest req) =>
        {
            if (!vfs.IsConfigured)
                return Results.BadRequest(new { error = "请先完成初始化路径配置。" });
            if (string.IsNullOrWhiteSpace(req.Profile))
                return Results.BadRequest(new { error = "Profile name is required." });

            try
            {
                vfs.SwitchProfile(req.Profile);
                settings.DefaultProfile = vfs.ActiveProfile;
                AppSettings.SaveUserConfig(options.AppRootDir, settings);
                triMorphs.ClearCache();
                presets.Reload();
                facePresets.Reload();
                armorCatalog.Reset();
                tattooCatalog.Reset();
                skeleton.Reload();
                meshService.ClearCache();
                _ = Task.Run(() => armorCatalog.EnsureIndexed());
                _ = Task.Run(() => tattooCatalog.EnsureIndexed());
                return Results.Ok(new
                {
                    activeProfile = vfs.ActiveProfile,
                    activeModCount = vfs.ActiveModCount,
                    bsaCount = vfs.BsaCount,
                    defaultPreset = presets.DefaultPresetId,
                    presetCount = presets.PresetCount,
                    facePresetCount = facePresets.Count
                });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        app.MapGet("/api/presets", () => Results.Ok(presets.ListPresets()));

        app.MapGet("/api/face-presets", () => Results.Ok(facePresets.ListPresets()));

        app.MapGet("/api/armors/plugins", (string? filter, string? q, string? scope) =>
        {
            if (!vfs.IsConfigured)
                return Results.Ok(new ArmorPluginListResponse(new ArmorCatalogStatus(false, 0, 0, 0, 0, null), []));
            return Results.Ok(armorCatalog.ListPlugins(filter, q, scope));
        });

        app.MapGet("/api/armors/plugin/{pluginName}", (string pluginName) =>
        {
            if (!vfs.IsConfigured)
                return Results.BadRequest(new { error = "Not configured." });
            var detail = armorCatalog.GetPluginDetail(Uri.UnescapeDataString(pluginName));
            return detail == null ? Results.NotFound(new { error = $"Plugin not found: {pluginName}" }) : Results.Ok(detail);
        });

        app.MapGet("/api/armor/{formKey}/mesh", (string formKey, string? preset, float? weight) =>
        {
            string decodedKey = Uri.UnescapeDataString(formKey);
            var resolved = armorCatalog.GetResolvedArmo(decodedKey);
            if (resolved == null)
                return Results.NotFound(new { error = $"Armor FormKey not found: {decodedKey}" });

            try
            {
                byte[] packet = meshService.BuildOutfitMeshPacket(resolved.Value.Meshes, resolved.Value.SlotsMask, preset, weight ?? 100f);
                return Results.Bytes(packet, "application/octet-stream");
            }
            catch (FileNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.Problem(title: "Failed to build armor mesh", detail: ex.Message, statusCode: 500);
            }
        });

        app.MapGet("/api/character/base", () =>
        {
            if (!vfs.IsConfigured)
                return Results.Ok(new BaseCharacterResponse("", "", [], []));

            var parts = new List<CharacterPartInfo>();
            void AddIfExists(string id, string label, string category, string path, bool visible, string? fallbackDiffuse = null, string? tintHex = null, bool isHair = false)
            {
                if (vfs.Exists(path))
                    parts.Add(new CharacterPartInfo(id, label, category, path, visible, fallbackDiffuse, tintHex, isHair));
            }

            AddIfExists("body", "身体 (3BA)", "body", @"meshes\actors\character\character assets\femalebody_1.nif", true, @"textures\actors\character\female\femalebody_1.dds");
            AddIfExists("hands", "手部", "hands", @"meshes\actors\character\character assets\femalehands_1.nif", true, @"textures\actors\character\female\femalehands_1.dds");
            AddIfExists("feet", "脚部", "feet", @"meshes\actors\character\character assets\femalefeet_1.nif", true, @"textures\actors\character\female\femalebody_1.dds");
            AddIfExists("head", "头部", "head", @"meshes\actors\character\character assets\femalehead.nif", true, @"textures\actors\character\female\femalehead.dds");
            AddIfExists("eyes", "眼睛", "eyes", @"meshes\actors\character\character assets\eyesfemale.nif", true, @"textures\actors\character\eyes\eyebrown.dds");
            AddIfExists("mouth", "口腔", "mouth", @"meshes\actors\character\character assets\mouth\mouthhumanf.nif", true, @"textures\actors\character\mouth\mouthhuman.dds");
            AddIfExists("brows", "眉毛", "brows", @"meshes\actors\character\character assets\femalebrows.nif", true, @"textures\actors\character\femalebrows\femalebrow_01.dds");

            var hairs = DiscoverHairOptions(vfs, maxCount: 25);
            var defaultHair = hairs.FirstOrDefault();
            if (defaultHair != null)
            {
                parts.Add(new CharacterPartInfo(
                    Id: "hair",
                    Label: "发型",
                    Category: "hair",
                    MeshPath: defaultHair.MeshPath,
                    VisibleByDefault: true,
                    FallbackDiffusePath: null,
                    TintHex: null,
                    IsHair: true));
            }

            return Results.Ok(new BaseCharacterResponse(vfs.ActiveProfile, presets.DefaultPresetId, parts, hairs));
        });

        app.MapGet("/api/mesh", (
            string? path,
            string? preset,
            float? weight,
            string? fallbackDiffuse,
            string? tint,
            string? fallbackTintMask,
            bool? disableTintMask) =>
        {
            if (string.IsNullOrWhiteSpace(path))
                return Results.BadRequest(new { error = "Missing query parameter 'path'." });

            try
            {
                byte[] packet = meshService.BuildMeshPacket(path, preset, weight ?? 100f, fallbackDiffuse, tint, fallbackTintMask, disableTintMask ?? false);
                return Results.Bytes(packet, "application/octet-stream");
            }
            catch (FileNotFoundException ex)
            {
                return Results.NotFound(new { error = ex.Message });
            }
            catch (Exception ex)
            {
                return Results.Problem(title: "Failed to parse mesh", detail: ex.Message, statusCode: 500);
            }
        });

        app.MapGet("/api/texture", async (
            string? path,
            int? maxSize,
            string? tintMask,
            string? alphaMask,
            string? usage,
            HttpContext ctx,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(path))
                return Results.BadRequest(new { error = "Missing query parameter 'path'." });

            try
            {
                string? webpPath = await textureCache.GetOrCreateTextureAsync(path, maxSize, tintMask, alphaMask, usage, ct);
                if (webpPath == null)
                    return Results.NotFound(new { error = $"Texture not found in VFS: {path}" });

                ctx.Response.Headers.CacheControl = "public, max-age=86400";
                return Results.File(webpPath, webpPath.EndsWith(".png") ? "image/png" : "image/webp");
            }
            catch (Exception ex)
            {
                return Results.Problem(title: "Failed to decode texture", detail: ex.Message, statusCode: 500);
            }
        });

        app.MapGet("/api/tattoos/packs", (string? area, string? source, string? q, string? scope) =>
        {
            if (!vfs.IsConfigured)
                return Results.Ok(new TattooPackListResponse(new TattooCatalogStatus(false, 0, 0, 0, 0, 0, null), []));
            return Results.Ok(tattooCatalog.ListPacks(area, source, q, scope));
        });

        app.MapGet("/api/tattoos/items", (string? pack, string? area, string? source, string? q, string? scope, int? page, int? pageSize) =>
        {
            if (!vfs.IsConfigured)
                return Results.Ok(new TattooItemListResponse(new TattooCatalogStatus(false, 0, 0, 0, 0, 0, null), 0, 0, pageSize ?? 60, []));
            return Results.Ok(tattooCatalog.ListItems(pack, area, source, q, scope, page ?? 0, pageSize ?? 60));
        });

        app.MapGet("/api/tattoo/thumb", async (string? path, int? size, HttpContext ctx, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(path))
                return Results.BadRequest(new { error = "Missing query parameter 'path'." });

            try
            {
                string? webpPath = await textureCache.GetOrCreateTattooThumbAsync(path, size ?? 192, ct);
                if (webpPath == null)
                    return Results.NotFound(new { error = $"Tattoo texture not found: {path}" });

                ctx.Response.Headers.CacheControl = "public, max-age=86400";
                return Results.File(webpPath, "image/webp");
            }
            catch (Exception ex)
            {
                return Results.Problem(title: "Failed to build tattoo thumbnail", detail: ex.Message, statusCode: 500);
            }
        });

        if (useDiskWebRoot)
        {
            app.MapFallbackToFile("index.html");
        }
        else if (embeddedAsm != null && embeddedAssets != null)
        {
            var asmRef = embeddedAsm;
            var assetMap = embeddedAssets;
            // Use middleware instead of MapFallback so dotted paths (/assets/*.js, *.css) are served.
            app.Use(async (ctx, next) =>
            {
                string reqPath = ctx.Request.Path.Value ?? "/";
                if (reqPath.StartsWith("/api/", StringComparison.OrdinalIgnoreCase) ||
                    (!HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)))
                {
                    await next();
                    return;
                }

                if (reqPath == "/" || !assetMap.ContainsKey(reqPath))
                {
                    if (Path.HasExtension(reqPath))
                    {
                        ctx.Response.StatusCode = 404;
                        return;
                    }
                    reqPath = "/index.html";
                }

                if (!assetMap.TryGetValue(reqPath, out string? resName))
                {
                    ctx.Response.StatusCode = 404;
                    return;
                }

                if (!contentTypes.TryGetContentType(reqPath, out string? contentType))
                    contentType = "application/octet-stream";
                if (contentType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(contentType, "application/javascript", StringComparison.OrdinalIgnoreCase))
                {
                    contentType += "; charset=utf-8";
                }

                ctx.Response.ContentType = contentType;
                if (HttpMethods.IsHead(ctx.Request.Method))
                    return;

                using var stream = asmRef.GetManifestResourceStream(resName);
                if (stream == null)
                {
                    ctx.Response.StatusCode = 404;
                    return;
                }
                await stream.CopyToAsync(ctx.Response.Body, ctx.RequestAborted);
            });
        }

        app.Lifetime.ApplicationStarted.Register(() =>
        {
            Console.WriteLine($"[SkyrimPreview] Ready | Configured={vfs.IsConfigured} | Profile={vfs.ActiveProfile} | Mods={vfs.ActiveModCount} | Presets={presets.PresetCount} | Faces={facePresets.Count} | Bones={skeleton.BoneCount} | Cache={cacheDir} | ReadOnly=TRUE");
            if (vfs.IsConfigured)
            {
                _ = Task.Run(() =>
                {
                    armorCatalog.EnsureIndexed();
                    var st = armorCatalog.GetStatus();
                    Console.WriteLine($"[SkyrimPreview] Armor catalog indexed | Plugins={st.PluginCount} | OutfitPlugins={st.OutfitPluginCount} | Armors={st.TotalArmors} | Time={st.ScanMs}ms");
                });
                _ = Task.Run(() =>
                {
                    tattooCatalog.EnsureIndexed();
                    var tst = tattooCatalog.GetStatus();
                    Console.WriteLine($"[SkyrimPreview] Tattoo catalog indexed | Packs={tst.PackCount} | Items={tst.TotalItems} (SlaveTats={tst.SlaveTatsCount}, RaceMenu={tst.RaceMenuCount}) | Time={tst.ScanMs}ms");
                });
            }
        });

        return app;
    }

    private static List<HairOptionInfo> DiscoverHairOptions(Mo2VfsService vfsSvc, int maxCount)
    {
        var results = new List<HairOptionInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddCandidate(string name, string vpath, string sourceMod)
        {
            string norm = Mo2VfsService.NormalizePath(vpath);
            if (seen.Contains(norm)) return;
            seen.Add(norm);
            results.Add(new HairOptionInfo(name, norm, sourceMod));
        }

        string[] preferred =
        [
            @"meshes\actors\character\character assets\hair\hairfemale01.nif",
            @"meshes\actors\character\character assets\hair\hairfemale02.nif",
            @"meshes\actors\character\character assets\hair\hairfemale03.nif",
            @"meshes\KS Hairdo's\911.nif",
            @"meshes\KS Hairdo's\Abracadabra.nif",
            @"meshes\SGhairs\hair03.nif",
            @"meshes\SGhairs\hair09.nif",
            @"meshes\SGhairs\hair22.nif"
        ];

        foreach (var p in preferred)
        {
            if (vfsSvc.Exists(p))
            {
                string label = Path.GetFileNameWithoutExtension(p);
                string mod = vfsSvc.TryResolveLoose(p, out _, out string owner, out _) ? owner : "BSA";
                AddCandidate(label, p, mod);
            }
        }

        foreach (var dir in new[] { @"meshes\KS Hairdo's", @"meshes\SGhairs" })
        {
            foreach (var entry in vfsSvc.EnumerateLooseFiles(dir, "*.nif", recursive: false))
            {
                if (results.Count >= maxCount) break;
                string fn = Path.GetFileNameWithoutExtension(entry.FullPath);
                if (fn.Contains("hl", StringComparison.OrdinalIgnoreCase) ||
                    fn.Contains("hairline", StringComparison.OrdinalIgnoreCase) ||
                    fn.Contains("scalp", StringComparison.OrdinalIgnoreCase) ||
                    fn.Contains("cap", StringComparison.OrdinalIgnoreCase) ||
                    fn.Contains("phys", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                AddCandidate(fn, entry.VirtualPath, entry.ModName);
            }
            if (results.Count >= maxCount) break;
        }

        return results;
    }
}
