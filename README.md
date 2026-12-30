# Skyrim Outfit & Tattoo Previewer

**简体中文** | [English](README.en.md)

《上古卷轴 5 (Skyrim SE/AE)》本地离线 3D 服装整套试穿与纹身实时预览器。无需打开游戏或 Mod Organizer 2，即可直接在你的 **CBBE 3BA** 素体和 **RaceMenu CharGen** 捏脸头模上预览整套服装（含高跟抬升、TXST 换色）及 **SlaveTats / RaceMenu Overlays** 纹身上身效果。

> **100% 纯本地离线 & 严格只读安全**：无云端解析、无遥测、无外部联网请求。程序对 MO2 实例、Mod 目录、BSA 及游戏目录均为严格只读（`FileAccess.Read` / `FileShare.ReadWrite`）；用户配置（`user-config.json`）与解码贴图缓存（`cache/`）仅保存在程序本地目录。

## 预览截图

![服装整套试穿预览](docs/screenshots/outfit-preview.jpg)

![纹身实时叠加预览](docs/screenshots/tattoo-preview.jpg)

## 核心功能

- **整套服装 3D 试穿**：通过 Mutagen 扫描已启用的 `.esp/.esm/.esl` 插件与 BSA，自动折叠 TXST 同款换色，支持一键「穿整套」/「脱本套」、单件混搭、BOD2 槽位互斥、自动隐藏被遮挡素体、列表翻页（`20 / 30 / 50 / 100` 每页）及高跟高度抬升（`HH_OFFSET` / `SDTA`）。
- **lilToon 特殊服装兼容**：自动读取 `AlphaMask` 第 5 贴图槽与 `Main.dds` 回退，并解析同目录 `SourceMaterial.json` 中的 `_ZWrite`、`renderType`、`renderQueue` 与折射镜片参数，显著改善 Community Shaders / lilToon 服装转动视角时的消失与排序错乱问题。
- **CBBE 3BA 身形与 RaceMenu 捏脸**：支持 BodySlide `.tri`（`PIRT`）形变预设与 `_0/_1` 体重插值、CharGen `*.nif` 捏脸头模与底色归一化 `TintMask` 妆容（可开关）、替换发型时自动隐藏附属头饰，以及独立的**面部/身体肤色提亮滑条**。
- **纹身缩略图墙与实时叠加**：自动扫描 SlaveTats JSON 纹身包与 RaceMenu Overlays，生成智能裁剪的 WebP 缩略图墙。点击即可实时叠加至身体/脸部/手部/脚部，支持多层叠加、改色、`叠色`/`纯色`模式切换、透明度与图层排序，可与服装同时穿戴查看露出效果。
- **三栏工作台与棚拍灯光**：左栏专注服装衣柜与纹身图鉴，中栏为 Three.js WebGL2 3D 视口（`RoomEnvironment` IBL 环境反射、地面软阴影、可旋转棚拍灯光、曝光/环境反射/背景主题与镜头预设），右栏常驻当前装配、纹身图层、身形外观控制与一键清空操作。
- **单文件桌面版与初始化引导**：基于 .NET 10 + Microsoft Edge WebView2 封装为单个独立 `SkyrimPreview.exe`，首次启动自动弹出路径向导，只读解析 `ModOrganizer.ini`（含中文 Profile 名）并自动识别游戏 `Data` 目录。

## 使用方法

### 运行环境要求

- Windows 10 / 11 (x64)
- **选择下载版本**：
  - **独立完整版（推荐，解压即用）** — `Skyrim-Outfit-Tattoo-Previewer-v*-win-x64-standalone.zip`：已内置完整的 .NET 10 运行环境，无需额外安装 `.NET`，解压后直接双击运行。
  - **标准轻量版（体积更小）** — `Skyrim-Outfit-Tattoo-Previewer-v*-win-x64.zip`：需提前安装 **[.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)** **和** **[ASP.NET Core 10.0 Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)**（桌面端内嵌本地 ASP.NET Core 服务，两者缺一不可）。
- **Microsoft Visual C++ 2015–2022 Redistributable (x64)**（绝大多数 Skyrim / MO2 用户已安装；若缺失，启动时会自动检测并提示[官方下载链接](https://aka.ms/vs/17/release/vc_redist.x64.exe)）
- **Microsoft Edge WebView2 Runtime**（Windows 11 及新版 Windows 10 已内置；若缺失或初始化失败，启动时会自动提示切换为系统默认浏览器打开，也可手动带 `--browser` 参数启动浏览器模式）
- 使用 Mod Organizer 2 (MO2) 管理的 Skyrim SE/AE 整合包（使用 CBBE 3BA 素体并推荐在 BodySlide 中勾选 Build Morphs 生成 `.tri`）

> 若解压到只读目录（例如 `C:\Program Files\...`），`user-config.json` 与 `cache/` 会自动回退保存至 `%LocalAppData%\SkyrimOutfitTattooPreviewer`。

### 快速开始
首次启动跟随系统语言，中文以外默认使用英文。可在设置向导或左上角切换中英文，当前装配会保留。


1. 前往 [Releases](https://github.com/WERvEX/Skyrim-Outfit-Tattoo-Previewer/releases) 或 [Nexus Mods](https://www.nexusmods.com/skyrimspecialedition/mods/206653) 下载对应压缩包（不确定选哪个请直接下载 **`*-standalone.zip`** 独立完整版）并解压到任意本地目录（或按下方步骤从源码构建）。
   > **提示**：普通玩家请**不要**点击 GitHub 仓库右上角的 **`Code → Download ZIP`**——那个只是纯源代码，不包含可直接运行的 `SkyrimPreview.exe`。
2. 双击运行 **`SkyrimPreview.exe`**（如需强制在系统默认浏览器中打开，可执行 `SkyrimPreview.exe --browser`）。
3. 首次启动会自动打开 **初始化路径向导**：
   - 点击 **浏览...**（或粘贴路径）选择你的 **MO2 根目录**（需包含 `mods/`、`profiles/` 及 `ModOrganizer.ini`）。
   - 程序会自动识别游戏 `Data` 目录（校验 `Skyrim.esm`）并默认选中当前 Profile。
   - 可选填写默认 BodySlide 预设名（留空则自动选用首个可用预设）。
   - 点击 **保存配置并进入预览**。
4. **左栏**浏览并搜索服装（一键 `穿整套` / `脱本套`、翻页）或纹身图鉴。
5. **右栏**随时脱下/清空已穿戴服装与纹身，调整纹身颜色、透明度与图层顺序，或切换捏脸预设、发型、BodySlide 预设、体重及独立的面部/身体肤色提亮。
   - 右栏「设置」可切换 MO2 配置、修改路径和默认预设、调整本次会话的画质，并展开诊断信息查看渲染统计或释放闲置贴图。
6. **视口底部浮动栏**可快速切换视角（`全身` / `半身` / `特写` / `背面`）、开关自动旋转与线框，或在 **灯光与环境** 中调整光源角度、曝光、IBL 反射强度和背景主题。
7. **鼠标操作**：左键拖动旋转 · 右键拖动平移 · 滚轮缩放。随时可点击左上角 `⚙` 或右栏 **路径与初始化设置** 重新配置 MO2 路径。

## 从源码构建

需要 **Node.js 20+** 与 **.NET 10 SDK**。

```powershell
# 1. 构建前端并输出到 backend/SkyrimPreview.Server/wwwroot
cd frontend
npm install
npm run build
cd ..

# 2A. 发布标准轻量版（便携目录包，避免单文件自解压误报；依赖 .NET 10 Desktop + ASP.NET Core Runtime）
dotnet publish backend/SkyrimPreview.Desktop/SkyrimPreview.Desktop.csproj `
  -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=false `
  -p:DebugType=none -p:DebugSymbols=false `
  -o publish/normal

# 2B. 发布独立完整版（内置完整 .NET 10 运行环境，解压即用）
dotnet publish backend/SkyrimPreview.Desktop/SkyrimPreview.Desktop.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -p:DebugSymbols=false `
  -o publish/standalone

# 或者一键构建、自检并打包双版本 ZIP + SHA256：
.\scripts\package-release.ps1 -Version 0.2.2
```

运行 `SkyrimPreview.exe` 即可（加 `--browser` 参数可强制使用系统浏览器打开；也可通过 `dotnet run --project backend/SkyrimPreview.Server` 以无窗口本地 Web 服务模式启动，默认地址 `http://127.0.0.1:5177`）。

## 项目结构

```text
backend/
  ├── SkyrimPreview.Server/   # .NET 10 ASP.NET Core 本地 API、MO2 VFS、Mutagen、NiflySharp、DDS→WebP 缓存
  └── SkyrimPreview.Desktop/  # WinForms + WebView2 单窗口桌面宿主（内嵌前端 wwwroot）
frontend/                   # Vite + React 19 + TypeScript + Three.js WebGL2 前端界面
docs/screenshots/           # README 展示截图
```

## 开源协议与致谢

本项目因链接 `Mutagen.Bethesda.Skyrim` 与 `NiflySharp`（均为 GPL-3.0），整体采用 **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** 协议开源。

主要开源依赖：
- [Mutagen](https://github.com/Mutagen-Modding/Mutagen)（`GPL-3.0-only`）— Skyrim 插件与 BSA 读取
- [NiflySharp / niflyswig](https://github.com/SteveTownsend/niflyswig)（`GPL-3.0`）— NIF 网格与蒙皮解析
- [BCnEncoder.Net](https://github.com/Nominom/BCnEncoder.NET)（`MIT OR Unlicense`）— BC1–BC7 DDS 解码
- [Pfim](https://github.com/nickbabcock/Pfim)（`MIT`）— 未压缩/旧版 DDS 解码回退
- [SkiaSharp](https://github.com/mono/SkiaSharp)（`MIT`）— 图像缩放与 WebP 编码
- [Three.js](https://threejs.org/)、[React](https://react.dev/)、[Vite](https://vite.dev/)（`MIT`）、TypeScript（`Apache-2.0`）
- [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)
