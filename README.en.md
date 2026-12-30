# Skyrim Outfit & Tattoo Previewer

[简体中文](README.md) | **English**

An offline desktop tool for *The Elder Scrolls V: Skyrim SE/AE* that lets you preview full outfits (armor, shoes, accessories, TXST color variants, high heels) and **SlaveTats / RaceMenu Overlays** directly on your **CBBE 3BA** character and **RaceMenu CharGen** head preset — without launching Skyrim or Mod Organizer 2.

> **100% Offline & Strictly Read-Only**: No cloud services, no telemetry, and no external network requests. All access to your MO2 instance, mods, BSAs, and game directory is strictly read-only (`FileAccess.Read` / `FileShare.ReadWrite`). User configuration (`user-config.json`) and decoded texture caches (`cache/`) are stored solely inside the application directory.

## Screenshots

![Outfit Preview](docs/screenshots/outfit-preview.jpg)

![Tattoo Preview](docs/screenshots/tattoo-preview.jpg)

## Features

- **Full Outfit 3D Try-On**: Scans enabled `.esp/.esm/.esl` plugins and BSAs via Mutagen, folds TXST color variants, and supports one-click full-set equip/unequip, single-piece mix-and-match, BOD2 slot mutex, auto-hiding covered base body/hands/feet, pagination (`20 / 30 / 50 / 100` per page), and high-heel vertical lift (`HH_OFFSET` / `SDTA`).
- **lilToon Material Compatibility**: Automatically reads `AlphaMask` slot 5, falls back to `Main.dds`, and parses sibling `SourceMaterial.json` hints (`_ZWrite`, `renderType`, `renderQueue`, and refraction lenses) to eliminate disappearing straps and sorting artifacts on Community Shaders / lilToon outfits.
- **CBBE 3BA Body & RaceMenu CharGen**: Loads BodySlide `.tri` (`PIRT`) morphs + XML presets + `_0/_1` weight interpolation, RaceMenu CharGen `*.nif` heads with background-normalized FaceGen `TintMask` makeup (toggleable), automatic hiding of preset hair accessories when switching hair, hair tinting, and **independent face/body skin brightness sliders**.
- **Tattoo Thumbnail Wall & Real-Time Compositing**: Indexes SlaveTats JSON packs and RaceMenu Overlays into an auto-cropped WebP thumbnail wall. Click to stack multiple layers on body/face/hands/feet in real time with color picker, `multiply` / `solid` tint modes, opacity, and layer reordering — works simultaneously with equipped outfits.
- **3-Column Workbench & Studio Lighting**: Left sidebar for wardrobe and tattoos, center Three.js WebGL2 viewport (`RoomEnvironment` IBL reflections, soft ground shadows, rotatable studio light rig, exposure/IBL/background themes, camera presets), and a persistent right sidebar for active loadout, tattoo layers, body/face/hair controls, and one-click clear actions.
- **Single-File Desktop App & Setup Wizard**: Packaged as a standalone single-file `SkyrimPreview.exe` using .NET 10 + Microsoft Edge WebView2. On first launch, the setup wizard automatically parses `ModOrganizer.ini` (including UTF-8 non-ASCII profile names) and detects your game `Data` folder.

## How to Use

### Prerequisites

- Windows 10 / 11 (x64)
- **Choose a download package**:
  - **Standalone (Recommended, Ready to Run)** — `Skyrim-Outfit-Tattoo-Previewer-v*-win-x64-standalone.zip`: Bundles the complete .NET 10 runtimes. No `.NET` installation required—just extract and run.
  - **Standard (Smaller Download)** — `Skyrim-Outfit-Tattoo-Previewer-v*-win-x64.zip`: Requires **both** [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) **and** [ASP.NET Core 10.0 Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) (the desktop app hosts an embedded local ASP.NET Core server).
- **Microsoft Visual C++ 2015–2022 Redistributable (x64)** (usually already installed for Skyrim/MO2; checked automatically at startup with a prompt to the [official download](https://aka.ms/vs/17/release/vc_redist.x64.exe) if missing)
- **Microsoft Edge WebView2 Runtime** (pre-installed on Windows 11 and modern Windows 10; if missing or initialization fails, the app offers to open directly in your default browser, and also supports `--browser`)
- A Mod Organizer 2 (MO2) Skyrim SE/AE instance with CBBE 3BA meshes (Zeroed Sliders + `.tri` morphs recommended for BodySlide preset morphing)

> If extracted to a read-only folder (e.g., `C:\Program Files\...`), `user-config.json` and `cache/` automatically fall back to `%LocalAppData%\SkyrimOutfitTattooPreviewer`.

### Quick Start
The interface defaults to English unless the system language is Chinese. Switch languages in the setup wizard or the top-left corner without losing your loadout.


1. Download a ZIP archive from [Releases](https://github.com/WERvEX/Skyrim-Outfit-Tattoo-Previewer/releases) or [Nexus Mods](https://www.nexusmods.com/skyrimspecialedition/mods/206653) (pick **`*-standalone.zip`** if unsure) and extract it to any local folder (or build from source below).
   > **Note**: Do **not** use GitHub's **`Code → Download ZIP`** button unless you want to build from source — that archive only contains source code and does not include `SkyrimPreview.exe`.
2. Double-click **`SkyrimPreview.exe`** (or run `SkyrimPreview.exe --browser` to force default-browser mode).
3. On first launch, the **Setup Wizard** opens automatically:
   - Click **Browse** (or paste the path) to choose your **MO2 root directory** (containing `mods/`, `profiles/`, and `ModOrganizer.ini`).
   - The app automatically detects your game `Data` directory (verifying `Skyrim.esm`) and pre-selects your active MO2 profile.
   - Optionally enter a default BodySlide preset name (leave blank to pick the first available preset).
   - Click **Save & Enter Preview**.
4. Use the **left sidebar** to browse/search outfits (one-click equip/unequip full sets, pagination) or tattoos.
5. Use the **right sidebar** to remove or clear equipped items and tattoo layers, adjust tattoo color/opacity/order, or switch face presets, hair, BodySlide presets, weight, and independent face/body skin brightness.
   - Open **Settings** in the right sidebar to switch MO2 profiles, edit paths and defaults, change session quality, or expand diagnostics to inspect rendering statistics and release unused textures.
6. Use the **bottom viewport dock** for camera presets, auto-rotate, wireframe mode, and studio lighting/environment settings (light azimuth, exposure, IBL intensity, background themes).
7. **Controls**: Left-drag to orbit, Right-drag to pan, Scroll to zoom. Click the `⚙` icon (top-left) or the setup button in the right sidebar anytime to reconfigure MO2 paths.

## Build from Source

Requires **Node.js 20+** and **.NET 10 SDK**.

```powershell
# 1. Build frontend into backend/SkyrimPreview.Server/wwwroot
cd frontend
npm install
npm run build
cd ..

# 2A. Publish Standard package (portable folder, avoids single-file AV false positives; requires .NET 10 Desktop + ASP.NET Core Runtime)
dotnet publish backend/SkyrimPreview.Desktop/SkyrimPreview.Desktop.csproj `
  -c Release -r win-x64 --self-contained false `
  -p:PublishSingleFile=false `
  -p:DebugType=none -p:DebugSymbols=false `
  -o publish/normal

# 2B. Publish Standalone package (bundles full .NET 10 runtimes, ready to run)
dotnet publish backend/SkyrimPreview.Desktop/SkyrimPreview.Desktop.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -p:DebugType=none -p:DebugSymbols=false `
  -o publish/standalone

# Or build, verify, and package both ZIPs + SHA256 in one command:
.\scripts\package-release.ps1 -Version 0.2.2
```

Run `SkyrimPreview.exe` (add `--browser` to force default-browser mode, or run the headless local API server via `dotnet run --project backend/SkyrimPreview.Server` at `http://127.0.0.1:5177`).

## Architecture

```text
backend/
  ├── SkyrimPreview.Server/   # .NET 10 ASP.NET Core local API, MO2 VFS, Mutagen, NiflySharp, DDS→WebP cache
  └── SkyrimPreview.Desktop/  # WinForms + WebView2 single-window host (embeds frontend wwwroot)
frontend/                   # Vite + React 19 + TypeScript + Three.js WebGL2 UI
docs/screenshots/           # README showcase screenshots
```

## License & Credits

This project is licensed under the **[GNU General Public License v3.0 (GPL-3.0)](LICENSE)** because it links GPL-3.0 libraries (`Mutagen.Bethesda.Skyrim` and `NiflySharp`).

Key open-source dependencies:
- [Mutagen](https://github.com/Mutagen-Modding/Mutagen) (`GPL-3.0-only`) — Skyrim plugin & BSA reading
- [NiflySharp / niflyswig](https://github.com/SteveTownsend/niflyswig) (`GPL-3.0`) — NIF mesh/skinning parsing
- [BCnEncoder.Net](https://github.com/Nominom/BCnEncoder.NET) (`MIT OR Unlicense`) — BC1–BC7 DDS decoding
- [Pfim](https://github.com/nickbabcock/Pfim) (`MIT`) — legacy/uncompressed DDS fallback
- [SkiaSharp](https://github.com/mono/SkiaSharp) (`MIT`) — image resizing & WebP encoding
- [Three.js](https://threejs.org/), [React](https://react.dev/), [Vite](https://vite.dev/) (`MIT`), TypeScript (`Apache-2.0`)
- [Microsoft Edge WebView2](https://developer.microsoft.com/en-us/microsoft-edge/webview2/)
