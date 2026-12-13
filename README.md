# LCD Fusion

**A standalone Windows (x64) controller for AIO‑cooler LCD screens — drive them without the vendor software.**

LCD Fusion talks directly to the USB displays found on **Valkyrie** (Myth.Cool / MSDisplay & BoWei) and **Thermalright** (TRCC) all‑in‑one coolers, so you can show images, GIFs, **Wallpaper Engine dynamic wallpapers** (via an optional separate renderer), custom text, and **live CPU/GPU sensors** without keeping the vendor apps running.

> Unofficial, community project. Not affiliated with or endorsed by Valkyrie, BoWei, Thermalright, Myth.Cool, TRCC, or Wallpaper Engine.

## Screenshots

![LCD Fusion multi-screen overview gallery](docs/screenshot-overview.jpg)

![LCD Fusion focus edit mode with slide-in wallpaper drawer](docs/screenshot-focus-edit.jpg)

![LCD Fusion About and legal dialog](docs/screenshot-about-legal.jpg)

---

## Features

- **Multi‑screen gallery & Focus Edit Mode** — ultra‑minimalist dark gallery overview with live screen previews, green/red power LED dots, adaptive full‑stage card sizing for 1–2 screens, and vertical scrolling for 3+ screens. Click any screen to enter **Focus Edit Mode** with animated transitions, 90° rotation, circular waterblock mask preview, drag‑to‑pan / scroll‑to‑zoom, and a slide‑in right drawer.
- **Built‑in dashboards & rich backgrounds** — choose from **4 built‑in adaptive hardware telemetry dashboards** (*Glacier Dual Ring*, *Minimal Swiss Typography*, *Cyber HUD*, *Zen Clock*) with customizable accent colors, or use static images, animated GIFs, and **Wallpaper Engine dynamic wallpapers (`scene`, `video`, `web`)** with `Fit` / `Fill` / `Stretch` and live pan/zoom transforms.
- **Settings drawer & power / iGPU optimization** — slide‑in **Settings** drawer supporting **Render GPU selection** on multi‑GPU PCs (Vulkan / WebView2 / Media Foundation), **PC display‑off behavior** (`Run normally`, `Pause` closing the wallpaper renderer to 0% GPU/VRAM while keeping the last frozen frame on every LCD, or `Stop`, with auto‑resume on wake), and live‑applied **wallpaper FPS cap (`Default / 24 / 20 / 15 / 10 FPS`)** & **render resolution scaling (`100% / 75% / 60% / 50%`)**.
- **Unified driver pipeline** — all 19 supported USB, HID, and serial display protocols (including Valkyrie MS9132 multi-panel, BoWei `Vk-Copl-08` `480×480` with software brightness, and Thermalright Trofeo Vision) run through a single `ILcdDriver` + `AsyncDriverHost` pipeline with automatic resolution detection, hardware keepalive/refresh, and clean hot-plug lifecycle.
- **Live sensors, self‑contained & smoothed** — reads CPU/GPU/RAM metrics via the bundled [LibreHardwareMonitorLib](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) (with HWiNFO shared memory and WMI fallbacks); applies **3‑sample median + EMA smoothing** to eliminate instantaneous CPU boost spikes and pushes synchronized `1500 ms` snapshots to both built‑in dashboards and Wallpaper Engine `web` wallpapers (`window.lcdFusionSensors`).
- **Silent auto‑save & session restore** — all edits auto‑save seamlessly (debounced) to `%APPDATA%\LcdFusion\last-session.xml` and restore automatically on next launch.
- **Streaming on by default**, remembered per session.
- **Launch at Windows startup** (optional) and **minimize to a clean system tray menu** (pauses preview rendering while continuing to stream).
- **Multilingual UI** — Italiano / English / Deutsch / **简体中文**, switchable at runtime.
- **Refined obsidian dark UI**, native x64 build with zero extra UI NuGet bloat.

## Supported hardware

| Brand / app                       | Panel / Model                           | VID / PID   | Resolution                                                          | Transport                                       |
|-----------------------------------|-----------------------------------------|-------------|---------------------------------------------------------------------|-------------------------------------------------|
| Valkyrie / Myth.Cool              | Valkyrie / MSDisplay LCD                | `345F:9132` | Multi‑panel (`360×960`, `320×240`)                                  | HID init + bulk UYVY frames                     |
| Valkyrie / Myth.Cool (BoWei)      | Vk‑Copl‑08 Waterblock LCD               | `374A:A005` | `480 × 480`                                                         | WinUSB, raw BGR565‑LE frames (~30 fps) + brightness |
| Thermalright / TRCC               | Thermalright AIO LCD                    | `0416:5408` | `1920 × 462`                                                        | WinUSB, JPEG frames                             |

The registry of supported products and Valkyrie panel timings lives in [`LcdFusion/ProductCatalog.cs`](LcdFusion/ProductCatalog.cs) — see [Adding a new product](#adding-a-new-product).

## Wallpaper Engine dynamic wallpapers (optional)

LCD Fusion supports Wallpaper Engine **`scene`**, **`video`**, and **`web`** wallpapers from your local Steam Workshop (`431960`) or custom directories, including live custom property editing, audio spectrum reactivity, and hardware sensor forwarding.

To maintain strict **MIT / GPL‑2.0 license isolation** and privilege separation, dynamic wallpaper rendering is handled by a separate out‑of‑process renderer repository: **[YuukiNoa/LcdFusion-WpeRenderer](https://github.com/YuukiNoa/LcdFusion-WpeRenderer)** (GPL‑2.0, x64).

1. Obtain or build `wpe-renderer.exe` from [LcdFusion-WpeRenderer](https://github.com/YuukiNoa/LcdFusion-WpeRenderer).
2. Place it next to `LcdFusion.exe` at:
   ```text
   <LcdFusionDir>\renderer\wpe-renderer.exe
   ```
   (or select its path manually inside LCD Fusion's Wallpaper dialog).
3. Ensure Wallpaper Engine is installed via Steam on your PC; LCD Fusion reads your local Steam Workshop (`431960`) and `wallpaper_engine\assets` at runtime and **never bundles or distributes any Wallpaper Engine assets**.

When `LcdFusion.exe` runs elevated under UAC (High Integrity), it automatically de‑elevates `wpe-renderer.exe` to **Medium Integrity** using `explorer.exe`'s desktop token, binds it to a Windows Job Object for zero‑orphan cleanup, and communicates over scoped‑DACL named pipes (`--ipc-pipe`) and double‑buffered BGRA32 shared memory.

## Requirements

- Windows 10 / 11 (**x64**).
- **.NET 8 Desktop Runtime (x64)** — required for the default framework-dependent portable build (~6–10 MB); Windows displays an official one-click download prompt if it is not installed. Alternatively, build a self-contained portable package via `./pack.ps1 -SelfContained` (~70 MB, bundles the .NET 8 runtime with zero prerequisites).
- **Administrator rights & PawnIO driver**: the app requests elevation (UAC). LibreHardwareMonitorLib 0.9.6+ uses the signed [PawnIO](https://pawnio.eu/) kernel driver (replacing WinRing0 to avoid Windows Defender false positives) to read CPU temperatures/power (e.g., Ryzen Tctl/Tdie). Install PawnIO once if CPU temperature is missing; GPU temperature works without it.
- The display interface must be bound to a generic USB driver:
  - **BoWei** (`374A:A005`) uses in‑box **WinUSB**.
  - **Thermalright** (`0416:5408`) uses **WinUSB**.
  - **Valkyrie** (`345F:9132`) uses **libusb/WinUSB** on interface 3 (the display interface) plus a normal **HID** interface for control. If your panel isn’t detected, bind the display interface with [Zadig](https://zadig.akeo.ie/).
- Close the vendor software (Myth.Cool / TRCC) before streaming — they hold the USB device. The app has a **“Release devices”** button for this.
- *(Optional, for Wallpaper Engine `web` wallpapers)* Microsoft Edge WebView2 Runtime (built into Windows 10/11).

## Run

Build it (below) and run `LcdFusion\bin\Release\LcdFusion.exe` (or `Debug`). Keep the published runtime and dependency files next to the exe:

```text
LcdFusion.exe
LcdFusion.dll
LcdFusion.deps.json
LcdFusion.runtimeconfig.json
LibreHardwareMonitorLib.dll
HidSharp.dll
LibUsbDotNet.LibUsbDotNet.dll
System.Drawing.Common.dll
System.IO.Ports.dll
System.Management.dll
renderer\wpe-renderer.exe          # optional, from LcdFusion-WpeRenderer (GPL-2.0)
```

Profiles and settings are stored under `%APPDATA%\LcdFusion\` (`profiles\*.xml`, `last-session.xml`, `settings.xml`). Autostart is implemented as a Scheduled Task (`LCDFusionAutostart`) with highest privileges, so the elevated app starts at logon without a UAC prompt.

## Build from source

SDK‑style solution targeting **.NET 8** (`net8.0-windows`, WPF + Windows Forms, **x64**). With the [.NET 9+ SDK](https://dotnet.microsoft.com/download) (needed to parse `LcdFusion.slnx`) and the **.NET 8 Desktop Runtime (x64)** (needed to run `LcdFusion.Tests.exe`) installed:

```powershell
dotnet build LcdFusion.slnx -c Release
# Produce the default framework-dependent MIT portable zip (~6–10 MB, requires .NET 8 Desktop Runtime):
./pack.ps1 -Version 1.0.15
# Or produce a self-contained portable zip (~70 MB, bundles .NET 8 runtime):
./pack.ps1 -Version 1.0.15 -SelfContained
```

NuGet packages (`LibreHardwareMonitorLib`, `HidSharp`, `LibUsbDotNet`, `System.Drawing.Common`, `System.IO.Ports`, `System.Management`) are restored automatically. `pack.ps1` strictly excludes `.pdb` files, `dashboards\`, and any `wpe-renderer.exe` binary, and writes `renderer\README.txt` explaining how to install the optional GPL‑2.0 renderer separately.

---

## How it works

```text
MainWindow ──> ContentEngine ──> DeviceRegistry ──> AsyncDriverHost ──> 19x ILcdDriver
  (WPF UI)      (unified slots,  (19 factories:     (non-blocking       (UsbValkyrieMs9132Driver,
  + Wallpaper    renders scenes   USB/HID/Serial)    coalesced queue,    UsbBoWeiWinUsbDriver,
    Catalog      & overlays)                         IRefreshableDriver  UsbThermalrightTrofeoDriver,
                                                     keepalive, backoff) + 16 other panel drivers)
                             ├─> SensorService      (LibreHardwareMonitorLib / HWiNFO / WMI)
                             └─> WallpaperRendererIpc (Medium-Integrity named pipe + BGRA32 SHM)
                                   └─> wpe-renderer.exe (optional GPL-2.0 child process)
```

- **`ContentEngine`** holds a unified `ScreenSlot` per screen, composites the active `IBackgroundSource` (`StaticImageSource`, `GifState`, `WallpaperFrameSource`, or `DashboardRenderer`) at the panel’s native resolution on a worker thread, and dispatches frames through each slot’s `AsyncDriverHost`. It also drives the viewport‑aware multi‑screen preview pool and forwards smoothed sensor snapshots to dynamic `web` wallpapers.
- **`DashboardRenderer`** renders the built‑in adaptive hardware dashboards (pure GDI+, automatically adapting to square, circular, tall portrait, and ultra‑wide strip screens).
- **`Drivers/` (`DeviceRegistry`, `AsyncDriverHost`, `ILcdDriver`)** unifies all 19 display protocols — including the former legacy Valkyrie, BoWei, and Thermalright direct services (now `UsbValkyrieMs9132Driver`, `UsbBoWeiWinUsbDriver`, and `UsbThermalrightTrofeoDriver`) — into stateless `ILcdDriver` + `ILcdDriverFactory` implementations wrapped by `AsyncDriverHost` with `IRefreshableDriver` continuous refresh/heartbeat and exponential backoff.
- **`WallpaperCatalog` & `WallpaperRendererIpc`** discover Steam Workshop (`431960`) / local Wallpaper Engine projects, parse `project.json` user properties, manage the de‑elevated renderer child process (Shell token + Job Object + exponential‑backoff crash recovery), and read tear‑free frames from double‑buffered shared memory.
- **`SensorService`** reads CPU/GPU/RAM values (LibreHardwareMonitor first, then a running HWiNFO shared‑memory block or OHM/LHM WMI as fallbacks), applies Median‑of‑3 + EMA smoothing and sanity bounds, and serves synchronized `1500 ms` readings to both built‑in dashboards and `web` wallpapers.
- **`UI/` (`OverviewStageView`, `FocusStageView`, `EditDrawerView`, `SettingsDrawerView`, `UiIcons`)** implements the single‑window gallery + Focus Edit Mode + slide‑in drawer interface; **`Theme.cs`** is the obsidian dark design system; **`Loc.cs`** is the string table (`it` / `en` / `de` / `zh`); **`ProfileService.cs`** persists sessions, dashboard settings, circular masks, and wallpaper property overrides to XML.

### Protocol notes

- **Valkyrie (`345F:9132`)**: probes panel Flash/serial info (`ValkyrieHidInitializer`) to auto‑detect the active panel timing (or uses a user‑selected panel key from `ProductCatalog.ValkyriePanels`), sends the HID feature‑report init sequence, then streams UYVY frames over bulk endpoint `0x04` with periodic `B5 00 32` HID heartbeats (~250 ms).
- **BoWei (`374A:A005`)**: connects via in‑box WinUSB (interface GUID `{D6A0CF3F-3825-4BD5-BB19-AAE43828058C}`, bulk OUT `0x02` / IN `0x81`), performs handshake/info commands, streams `480×480` raw BGR565‑LE frames at ~30 fps with ZLP alignment and pipe‑reset recovery, and supports live brightness control (initializes `0x0002` to 100 and scales BGR565 pixels).
- **Thermalright (`0416:5408`)**: performs a `02 FF` handshake, then streams JPEG frames (quality 90, `1920×462`) split into 512‑byte packets over WinUSB, each frame ACKed, at a steady ~156 ms cadence.

---

## Contributing

Contributions are very welcome — bug fixes, translations, UI polish, and **new product support**.
Issues/PRs in English, Chinese, Italian, or German are all fine.

### Adding a translation

Add a dictionary to [`LcdFusion/Loc.cs`](LcdFusion/Loc.cs) and an entry to `Loc.Codes` / `Loc.Names`. Every UI string goes through `Loc.T("key")`, so a new language is just a copy of an existing dictionary with translated values.

### Adding a new product

Most AIO LCDs from these brands speak one of a handful of USB protocols. Adding one is usually:

1. **Identify the device.** Find its `VID:PID` (Device Manager → Details → Hardware Ids) and panel resolution. Add an entry to [`LcdFusion/ProductCatalog.cs`](LcdFusion/ProductCatalog.cs).
2. **Does it match an existing protocol?** If the framing/format matches an implemented panel (e.g., another MacroSilicon / Valkyrie panel timing or Thermalright JPEG panel at a different resolution), you can often reuse an existing `ILcdDriver` implementation (such as `UsbValkyrieMs9132Driver`, `UsbBoWeiWinUsbDriver`, or `UsbThermalrightTrofeoDriver`) with the new catalog entry.
3. **New protocol? Reverse it from a USB capture:**
   - Capture USB with [USBPcap](https://desowin.org/usbpcap/) / Wireshark while the vendor app drives the panel.
   - Analyze with the helpers in [`tools/`](tools): `parse-usbpcap.ps1` (summarize endpoints, dump control/bulk transfers) and `extract-valkyrie-init.ps1` (extract an ordered command sequence). They already understand the USBPcap link type.
   - Diff a working capture against a black/idle one to find the missing init/commit commands.
   - Implement a stateless `ILcdDriver` (optionally `IRefreshableDriver` / `IDynamicPanelDriver`) plus a matching `ILcdDriverFactory`, and register the factory in `DeviceRegistry`.
4. **Automatic engine & UI wiring.** Once registered in `DeviceRegistry`, `DeviceService` discovers the screen automatically and `ContentEngine` renders frames at the panel’s native resolution and pushes them via `AsyncDriverHost`.

If you have a panel but can’t capture it, open an issue with the `VID:PID`, a photo, and the vendor app name — someone with the hardware may help.

### Project layout

```text
LcdFusion/                        # main application (.NET 8 / net8.0-windows, x64)
  LcdFusion.csproj                # SDK-style project (net8.0-windows, x64, WPF + WinForms)
  app.manifest, app.ico           # UAC elevation manifest + icon
  MainWindow.cs                   # WPF window shell, stage transitions, tray host & auto-save orchestration
  TrayMenuWindow.cs               # minimal frameless system tray menu
  Theme.cs                        # obsidian dark design system (XAML resource dictionary)
  Loc.cs                          # i18n string tables (it / en / de / zh)
  DashboardRenderer.cs            # built-in adaptive hardware telemetry dashboards (pure GDI+)
  ContentEngine.cs                # unified multi-screen scene model, sensor loop, display-off & perf controls
  ContentEngine.Dynamic.cs        # unified driver slot management & viewport-aware multi-screen preview pool
  Drivers/                        # unified ILcdDriver + DeviceRegistry (19 factories) + AsyncDriverHost
    Common/                       # AsyncDriverHost, PixelEncoders, ImageEncoders, DesCrypto, DirtyRegionTracker
    Usb/                          # UsbValkyrieMs9132Driver, UsbBoWeiWinUsbDriver, UsbThermalrightTrofeoDriver, etc.
    Hid/                          # USB HID display drivers (NZXT, Thermaltake, AIGO, Thermalright HID)
    Serial/                       # USB-serial display drivers (Turing, XuanFang, Kipye, WeAct, Jonsbo, Hongtai)
  UI/                             # OverviewStageView, FocusStageView, EditDrawerView, SettingsDrawerView, UiIcons, ScreenViewModel
  BackgroundSource.cs             # IBackgroundSource (StaticImageSource, GifState)
  GpuCatalog.cs                   # DXGI GPU adapter enumeration & renderer GPU payload resolution
  WallpaperCatalog.cs             # Steam Workshop (431960) & project.json scanner (System.Text.Json)
  WallpaperRendererIpc.cs         # IPC v1 host (Shell de-elevation, SDDL SHM, named pipes, Job Object)
  SensorService.cs                # CPU/GPU/RAM sensors + Median-of-3/EMA smoother (LHM + HWiNFO/WMI)
  ProfileService.cs               # session + settings persistence (XML, embedded media, dashboard & wallpaper props)
  AutoStartService.cs             # launch-at-logon (Scheduled Task)
  ProductCatalog.cs               # supported hardware & Valkyrie panel catalog
  DeviceService.cs, VendorService.cs
  licenses/                       # third-party license texts
LcdFusion.Tests/                  # automated unit & WPF STA UI regression test suite (net8.0-windows)
protocol/
  ValkyrieHidInitializer.cs       # Valkyrie HID init & panel timing probe
tools/
  wpe-renderer-mock/              # 64-bit .NET 8 mock renderer for IPC v1 testing
  extract-valkyrie-init.ps1       # USB init sequence extractor
  parse-usbpcap.ps1               # USBPcap capture analyzer
```

## Third‑party

- **LibreHardwareMonitorLib** — MPL‑2.0. https://github.com/LibreHardwareMonitor/LibreHardwareMonitor
- **HidSharp** — Apache‑2.0 / MIT. https://www.zer7.com/software/hidsharp
- **LibUsbDotNet** — LGPL‑3.0. https://github.com/LibUsbDotNet/LibUsbDotNet
- **Microsoft .NET Packages (`System.Drawing.Common`, `System.IO.Ports`, `System.Management`)** — MIT. https://github.com/dotnet/runtime

License texts are in [`LcdFusion/licenses/`](LcdFusion/licenses) and [`THIRD_PARTY_NOTICES.md`](LcdFusion/THIRD_PARTY_NOTICES.md). These components are redistributed as binaries; their licenses apply to them.

## Legal & licensing

Short version: this project is lawful to build, use and publish.

- **Interoperability.** LCD Fusion was built by *observing* the USB traffic of the vendor apps (black‑box) and re‑implementing the display protocol to interoperate with hardware **you own**. In the EU this is explicitly permitted — Software Directive 2009/24/EC, Art. 5(3) (observe/study/test) and Art. 6 (decompilation for interoperability) — and EULA clauses forbidding it are unenforceable for that purpose (Art. 8). No vendor source code, binaries, firmware or assets are copied or redistributed. Protocols, interfaces and file formats are not themselves protected by copyright (cf. CJEU C‑406/10, *SAS Institute v World Programming*).
- **Trademarks.** “Valkyrie”, “BoWei”, “Thermalright”, “Myth.Cool”, “TRCC”, and “Wallpaper Engine” are used only descriptively to indicate compatibility (nominative/referential use). This is **not** an official product and is not affiliated with or endorsed by those vendors; no vendor logos are used.
- **MIT / GPL‑2.0 separation & zero bundled Wallpaper Engine assets.** LCD Fusion (MIT) communicates with the optional external renderer [LcdFusion-WpeRenderer](https://github.com/YuukiNoa/LcdFusion-WpeRenderer) (GPL‑2.0) solely as an independent child process over the public IPC protocol. Neither repository bundles or distributes Wallpaper Engine official assets or Workshop content.
- **No DRM is circumvented** and **no personal data is processed** (no telemetry, no network calls).
- **Bundled OSS** keeps its own licenses — LibreHardwareMonitor (MPL‑2.0), HidSharp (Apache‑2.0), LibUsbDotNet (LGPL‑3.0) — shipped as separate, replaceable DLLs; see [`THIRD_PARTY_NOTICES.md`](LcdFusion/THIRD_PARTY_NOTICES.md).
- **Use at your own risk.** Provided “as is” (MIT, no warranty). Driving the LCD directly may affect a device’s warranty.

*This is an informed summary, not legal advice.*

## License

Released under the [MIT License](LICENSE) © 2026 itsmylife44 (fork modifications © 2026 YuukiNoa). The bundled third‑party components keep their own licenses (listed above and under [`LcdFusion/licenses/`](LcdFusion/licenses)).
