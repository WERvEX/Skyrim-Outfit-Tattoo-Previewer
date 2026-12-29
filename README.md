# Skyrim Outfit & Tattoo Previewer

**上古卷轴 5 (Skyrim SE/AE) 3D 服装整套试穿与纹身实时预览器**

An offline desktop tool that lets you preview full outfits (clothing, shoes, accessories, TXST color variants, high heels) and **SlaveTats / RaceMenu Overlays** directly on your **CBBE 3BA** character and **RaceMenu CharGen** head preset — without launching Skyrim or Mod Organizer 2.

> **100% 本地离线 & 严格只读安全 / Offline & Read-Only**: No cloud services, no telemetry, no external network calls. All access to your MO2 instance, mods, BSAs, and game directory is strictly read-only (`FileAccess.Read`, `FileShare.ReadWrite`). User configuration (`user-config.json`) and decoded texture caches (`cache/`) stay strictly inside the application directory.

## 预览截图 / Screenshots

![Outfit Preview](docs/screenshots/outfit-preview.jpg)

![Tattoo Preview](docs/screenshots/tattoo-preview.jpg)

## 核心功能 / Features

- **整套服装 3D 试穿 / Full Outfit Try-On**: Scans enabled `.esp/.esm/.esl` plugins via Mutagen, folds TXST color variants, supports one-click full-set equip, single-piece mix-and-match, BOD2 slot mutex, auto-hiding covered body/hands/feet, pagination (`20/30/50/100` per page), and high-heel vertical lift (`HH_OFFSET` / `SDTA`).
- **lilToon 特殊服装兼容 / lilToon Fallback**: Automatically reads `AlphaMask` slot 5, falls back to `Main.dds`, and parses `SourceMaterial.json` (`_ZWrite`, `renderType`, `renderQueue`, and refraction lenses) to reduce sorting artifacts on Community Shaders / lilToon outfits.
- **CBBE 3BA 身形与捏脸 / Body & CharGen Head**: Loads BodySlide `.tri` (`PIRT`) morphs + XML presets + `_0/_1` weight interpolation, RaceMenu CharGen `*.nif` heads with background-normalized FaceGen `TintMask` makeup (with toggle), hair accessory hiding on replacement, hair tinting, and **independent face/body skin brightness sliders**.
- **纹身缩略图墙与实时叠加 / Tattoo Wall & Real-Time Compositing**: Indexes SlaveTats JSON packs and RaceMenu Overlays into an auto-cropped WebP thumbnail wall. Click to stack layers onto body/face/hands/feet in real time with color picker, `multiply` / `solid` tint modes, opacity, and layer reordering — works simultaneously with equipped outfits.
- **三栏工作台与棚拍灯光 / 3-Column Workbench & Studio Lighting**: Left sidebar for wardrobe/tattoos, center Three.js WebGL2 viewport (`RoomEnvironment` IBL, soft floor shadows, rotatable studio light rig, exposure/background themes, camera presets), right sidebar for active loadout, tattoo layers, body/face/hair controls, and one-click clear actions.
- **单窗口桌面版 & 初始化引导 / Desktop App & Setup Wizard**: Packaged as a standalone single-file `.exe` powered by .NET 10 + Microsoft Edge WebView2. First launch automatically opens the setup wizard, reads `ModOrganizer.ini` (including UTF-8 Chinese profile names), and detects your game `Data` folder.

## 使用方法 / How to Use

### 环境要求 / Prerequisites

- Windows 10 / 11 (x64)
- [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)
- Microsoft Edge WebView2 Runtime (pre-installed on Windows 11 and modern Windows 10)
- A Mod Organizer 2 (MO2) Skyrim SE/AE instance with CBBE 3BA meshes (Zeroed Sliders + `.tri` morphs recommended for BodySlide preset morphing)

### 快速开始 / Quick Start

1. Double-click **`SkyrimPreview.exe`** (build from source below, or download from Releases once available).
2. On first launch, the **初始化路径向导 (Setup Wizard)** opens automatically:
   - Click **浏览...** (or paste the path) to select your **MO2 root directory** (containing `mods/`, `profiles/`, and `ModOrganizer.ini`).
   - The app automatically detects your game `Data` directory (verifying `Skyrim.esm`) and pre-selects your active MO2 profile.
   - Optionally enter a default BodySlide preset name (leave blank to pick the first available preset).
   - Click **保存配置并进入预览**.
3. Use the **left sidebar** to browse outfits (`服装衣柜` with search, pagination, one-click `穿整套` / `脱本套`) or tattoos (`纹身图鉴`).
4. Use the **right sidebar** to clear/remove equipped items (`当前装配`), adjust tattoo colors/opacity/order, or switch face presets, hair, BodySlide presets, weight, and independent face/body skin brightness (`身形外观`).
5. Use the **bottom dock** in the 3D viewport to jump camera presets (`全身` / `半身` / `特写` / `背面`), toggle auto-rotate/wireframe, or open **灯光与环境** to rotate the studio light rig and change exposure/IBL/background theme.
6. Controls: **Left-drag** to orbit, **Right-drag** to pan, **Scroll** to zoom. Click the `⚙` icon (top-left) or **路径与初始化设置** (right sidebar) anytime to switch MO2 folders.

## 从源码构建 / Build from Source

Requires **Node.js 20+** and **.NET 10 SDK**.

```powershell
# 1. Build frontend into backend/SkyrimPreview.Server/wwwroot
cd frontend
npm install
npm run build
cd ..

# 2. Publish single-file desktop executable (embedded wwwroot + self-extracting native libs)
dotnet publish backend/SkyrimPreview.Desktop/SkyrimPreview.Desktop.csproj `
  -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:DebugType=none -p:DebugSymbols=false `
  -o publish
```

Run `publish\SkyrimPreview.exe`. (You can also run the headless web server directly via `dotnet run --project backend/SkyrimPreview.Server` at `http://127.0.0.1:5177`.)

## 项目结构 / Architecture

```text
backend/
  ├── SkyrimPreview.Server/   # .NET 10 ASP.NET Core local API, MO2 VFS, Mutagen, NiflySharp, DDS→WebP cache
  └── SkyrimPreview.Desktop/  # WinForms + WebView2 single-window host (embeds frontend wwwroot)
frontend/                   # Vite + React 19 + TypeScript + Three.js WebGL2 UI
docs/screenshots/           # README showcase screenshots
```

## 开源协议与致谢 / License & Credits

This project is licensed under the **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** because it links GPL-3.0 libraries (`Mutagen.Bethesda.Skyrim` and `NiflySharp`).

Key open-source dependencies:
- [Mutagen](https://github.com/Mutagen-Modding/Mutagen) (`GPL-3.0-only`) — Skyrim plugin & BSA reading
- [NiflySharp / niflyswig](https://github.com/SteveTownsend/niflyswig) (`GPL-3.0`) — NIF mesh/skinning parsing
- [BCnEncoder.Net](https://github.com/Nominom/BCnEncoder.NET) (`MIT OR Unlicense`) — BC1–BC7 DDS decoding
- [Pfim](https://github.com/nickbabcock/Pfim) (`MIT`) — legacy/uncompressed DDS fallback
- [SkiaSharp](https://github.com/mono/SkiaSharp) (`MIT`) — image resizing & WebP encoding
- [Three.js](https://threejs.org/), [React](https://react.dev/), [Vite](https://vite.dev/) (`MIT`), TypeScript (`Apache-2.0`)
- [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)
