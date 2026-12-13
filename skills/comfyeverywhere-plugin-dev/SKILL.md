---
name: comfyeverywhere-plugin-dev
description: Develop, extend, debug, and package plugins and modules for ComfyEverywhere (Windows WPF + .NET 8, Android Jetpack Compose, ComfyUI custom nodes, and ComfyUI-Lora-Manager-Enhanced). Use whenever creating a ComfyUI plugin compatible with ComfyEverywhere, adding a Windows/Android tab or gallery provider, integrating with the WebView2/Android JS bridge, or extending trigger-word profiles and Auto Batch workflows.
---

# ComfyEverywhere Plugin & Extension Development Skill

This skill equips an AI coding agent with the architecture, API contracts, UI conventions, pitfalls, and build/verification commands required to build production-grade plugins and extensions for **ComfyEverywhere** (`https://github.com/Noctishi/ComfyEverywhere`) and **ComfyUI-Lora-Manager-Enhanced** (`https://github.com/Noctishi/ComfyUI-Lora-Manager-Enhanced`).

## 1. Repository Map & Architecture

- **Android Client (`./app/`)**: Kotlin 2.0 + Jetpack Compose (Material 3) + OkHttp 4 + Kotlinx Serialization + Coil 2 (memory-only, disk cache disabled).
  - `data/Models.kt`, `data/AutoBatchModels.kt` — App settings, server profiles, gallery configs, Auto Batch rules.
  - `network/ComfyApiClient.kt`, `network/LoraManagerApiClient.kt` — HTTP/WebSocket clients honoring Basic/Bearer auth, custom headers, and self-signed SSL.
  - `webview/ComfyWebViewController.kt` — Embedded ComfyUI workspace, App Mode auto-switch, mobile layout patches, JS bridge.
  - `ui/screens/` — Compose screens (`Workspace`, `LoraManager`, `AutoBatch`, `Gallery`, `Settings`).
- **Windows Desktop Client (`./windows-client/`)**: .NET 8 + WPF + WebView2 + SMBLibrary + FluentFTP.
  - `Models/AppModels.cs`, `Models/AutoBatchModels.cs`, `Models/BackendAndPluginModels.cs`
  - `Services/ConfigStore.cs` — JSON config persisted in `%APPDATA%\ComfyEverywhere\config.json`.
  - `Services/LocalBackendService.cs` — Local ComfyUI process tree lifecycle, port probe, managed `extra_model_paths.yaml`, venv interactive shell.
  - `Services/PluginManagerService.cs` — Git/Pip manager for ComfyUI core, installed `custom_nodes`, official ComfyUI-Manager market, workflow missing-node scanner, and 1-click Modded LoRA Manager installer.
  - `Services/RemoteGalleryService.cs` — Zero-disk-cache reader + full CRUD (`CreateDirectoryAsync`, `RenameItemAsync`, `MoveItemAsync`, `DeleteItemAsync`) for LocalFolder, SMB, FTP, and WebDAV.
  - `Services/WebViewScripts.cs` — Injected JS for graph performance acceleration, App Mode hooks, and Auto Batch queue trigger.
  - `Views/` — `BackendView`, `WorkspaceView`, `LoraManagerView`, `AutoBatchView`, `PluginManagerView`, `GalleryView`, `SettingsView` (3-column Miller-column hierarchy).
- **Modded LoRA Manager (`Noctishi/ComfyUI-Lora-Manager-Enhanced`)**: GPL-3.0 enhanced fork of `willmiao/ComfyUI-Lora-Manager` adding `trigger_word_profiles.py`, `/api/lm/loras/trigger-profiles`, `/api/lm/loras/trigger-previews`, `TriggerWordProfilesUI.js`, and upgraded `tags_widget.js` / `trigger_word_toggle.js`.

## 2. Step-by-Step Workflow for Building a Plugin or Extension

1. **Identify the Extension Target**:
   - **Target A (ComfyUI Custom Node / Frontend Extension)**: Implement standard `NODE_CLASS_MAPPINGS` + `WEB_DIRECTORY = "./web"`. Ensure responsive CSS (`max-width: min(94vw, 680px)`) for Android WebView and lightweight `onDrawForeground` for Windows Turbo performance mode.
   - **Target B (Windows Desktop Feature / Tab / Service)**: Add models in `Models/`, service in `Services/`, Fluent XAML view in `Views/`, and register in `MainWindow.xaml(.cs)` & `SettingsView` (Column 1/2/3 Miller layout).
   - **Target C (Gallery Protocol Provider)**: Extend `GallerySourceType`, `GallerySourceConfig`, and `RemoteGalleryService` (both read & write CRUD), strictly streaming image bytes into memory without writing disk cache files.
   - **Target D (Android Client Feature)**: Add `@Serializable` models in `data/`, suspend methods in `network/`, state in `MainViewModel.kt`, and Compose UI in `ui/screens/`.
2. **Consult Reference Contracts**:
   - Read `docs/plugin-development/API_REFERENCE.md` for exact REST endpoints, `trigger_word_profiles.json` schema, and WebView `postMessage` formats.
   - Read `docs/plugin-development/PLUGIN_TEMPLATE.md` for ready-to-adapt templates.
3. **Follow Non-Negotiable Design Invariants**:
   - **Theme Cohesion (Windows WPF)**: NEVER hardcode dark-only colors for surfaces or text. Always use `{DynamicResource BgDeepBrush}`, `BgSurfaceBrush`, `BgElevatedBrush`, `BorderSubtleBrush`, `TextPrimaryBrush`, `TextSecondaryBrush`, `TextMutedBrush`, `AccentPrimaryBrush`, `AccentSoftBrush`, `AccentCyanBrush`, `SuccessBrush`, `WarningBrush`, `DangerBrush`, and built-in styles (`PrimaryButtonStyle`, `SecondaryButtonStyle`, `DangerButtonStyle`, `PillButtonStyle`, `PillButtonActiveStyle`, `ModernTextBoxStyle`, `ModernComboBoxStyle`, `ToggleSwitchStyle`).
   - **Zero-Disk-Cache Gallery**: Never cache gallery thumbnails or full images to disk; decode via `MemoryImageLoader` / Coil memory-only pipeline.
   - **Responsive Viewport Scaling**: Never wrap a `Stretch="Uniform"` fullscreen `Image` inside an auto-scrolling `ScrollViewer` (infinite measure breaks resolution fitting). Use a finite `Grid` with `ClipToBounds="True"` + `RenderTransform` (`ScaleTransform` + `TranslateTransform`).
   - **WebView2 Async Bridge**: Never await JS `async` functions directly via `ExecuteScriptAsync` (returns `"{}"`). Always send a `reqId` and resolve via `WebMessageReceived` (`window.chrome.webview.postMessage`).
   - **Trigger Word Key Normalization**: Always normalize trigger word keys with `.trim()` (JS) / `.strip()` (Python) to prevent trailing-space mismatches.
   - **Privacy & Clean Packaging**: Never commit `settings.json`, `data/trigger_previews/`, `data/trigger_word_profiles.json`, `bin/`, `obj/`, `__pycache__/`, or personal tokens/credentials.
   - **Open-Source Attribution**: Any derivative of `willmiao/ComfyUI-Lora-Manager` MUST retain GPL-3.0 `LICENSE` and explicit upstream attribution.

## 3. Build & Verification Commands

### Windows Desktop Client (.NET 8)
```powershell
dotnet publish windows-client/ComfyEverywhere.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```
Verify:
- Exit code `0`, `0` errors.
- Launch `ComfyEverywhere.exe`, toggle Dark & Light themes, verify resizing across 1080p/2K/4K DPI scaling.

### Android Client (Gradle / Kotlin)
```bash
gradle assembleDebug --no-daemon
```
Verify:
- `BUILD SUCCESSFUL`, APK produced at `app/build/outputs/apk/debug/app-debug.apk`.

### ComfyUI Custom Node Validation
- Verify `python -m py_compile <your_node_files>.py` succeeds with exit code `0`.
- Verify `node --check web/<your_ext>.js` (if Node.js is installed) has zero syntax errors.
- Verify the plugin appears cleanly in ComfyEverywhere's **插件管理器** and loads in ComfyUI without console errors.
