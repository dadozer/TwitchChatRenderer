# ChatRenderCLI & ChatRenderGUI — Build & Compilation Guide

This repository contains the standalone, hardware-accelerated Twitch Chat Renderer extracted and enhanced from TwitchDownloader (`u/pgeneva/giphy_emotes_v1`), providing both:

1. **`ChatRenderCLI.exe`** (`TwitchDownloaderCLI`) — A **100% drop-in compatible** command-line replacement for `TwitchDownloaderCLI.exe chatrender`, `ffmpeg`, and `cache`, plus dedicated `chatpreview` static/video preview generation and `--ipc-control` pause/resume/cancel orchestration.
2. **`ChatRenderGUI.exe`** (`TwitchDownloaderWPF`) — A streamlined Windows WPF desktop GUI focused exclusively on Chat Rendering, interactive static & 5-second animated render previewing (with Pop-Out Inspector), and direct multi-file batch rendering.

Non-render subsystems (`videodownload`, `clipdownload`, `chatdownload`, `chatupdate`, `info`, `mergets`, `update`, task queues, and theme/localization bloat) have been stripped out, while the core rendering engine (`TwitchDownloaderCore`) has been upgraded to deliver **10x–20x+ faster rendering speeds**.

---

## Drop-In TwitchDownloader Compatibility & New Capabilities

### 100% Drop-In Compatibility
- **CLI Drop-In**: Accepts all standard `TwitchDownloaderCLI chatrender` arguments, legacy `-m ChatRender` flags, or direct option invocation without a verb (`ChatRenderCLI.exe -i chat.json -o chat.mp4 ...`).
- **JSON Archive Compatibility**: Reads all `.json` and `.json.gz` chat logs exported by any version of TwitchDownloader.

### Major Additions Over Upstream TwitchDownloader
- **Immutable `CanonicalTimeline` Compiler & Unified `1..N` Segment Compositor (`-j` / `--jobs`)**:
  - Compiles `ChatRoot` into a non-mutating `CanonicalTimeline` IR (`TimelineCompiler`) and partitions dense chat/emote bursts across `1..N` concurrent `SegmentCompositor` workers (`SegmentPartitioner`) and FFmpeg processes, losslessly stitching multi-segment renders via `ffmpeg -f concat -c copy`.
- **Direct Planar YUV (`yuv420p` / `yuva420p`) & Timestamped NUT (`-f nut`) VFR Pipe**:
  - Converts frames in C# via `SimdPixelConverter` (`Avx2` `8x2` / `Vector128` `4x2` BT.601 kernel + zero-division reciprocal LUTs) and streams unique frames once with exact PTS via `NutPipeMuxer` (`-analyzeduration 1 -probesize 4096`) on dedicated `LongRunning` worker and pipe-writer threads (`FfmpegPipelineBuilder`, preserving NUT/YUV fast paths even when `--sharpening` is enabled). Supports opt-in VFR output (`--vfr` / `-fps_mode passthrough`) with explicit per-segment `duration` directives in `-f concat -c copy` manifests.
- **Multi-Background Planar YUV Emote Cache (`EmoteSurfaceCache`) & Dirty-Rect Blitting**:
  - Pre-bakes animated emote/GIF frames per active row background (standard, alternating, highlighted user) with `DecodeGeneration` invalidation on LRU eviction, blitting advancing emotes directly into YUV planes without touching BGRA.
- **O(1) Next-Transition Short-Circuiting, Incremental Scroll & `SKTextBlob` Batching**:
  - Skips stationary high-FPS ticks via `AnimNextChangeTickMs` in `< 0.001 ms`, shifts BGRA and YUV planes upward in-place on scroll steps, batches plain-text runs into single `SKTextBlob` draws (`TextLayoutEngine`), and decodes emojis from an in-memory `ZipArchive` (`AssetCatalog`).
- **Giphy GIF Rendering (`--giphy`, `--gif-max-height-percent`, `--image-cache-mb`)**:
  - Detects bracketed Giphy titles in chat comments (e.g. `[Horse Stare GIF by Jan Metternich]`), resolves them 8-at-a-time or reads embedded GIF data, and manages decoded frame RAM with an off-screen LRU memory budget (`--image-cache-mb`, default `256` MB).
- **Smart `"Inter"` Font Resolution & Unified Render Preview (`chatpreview` & `ChatPreviewRenderer`)**:
  - Resolves `--font Inter` to the bundled `Inter Embedded` typeface when `"Inter"` is not installed on the host OS, adds the dedicated `chatpreview` CLI verb (static PNG/WebP/JPG or 5s video clips at `--at 25%`, exact timestamp, or `--at auto`, optional `-i` with built-in Sample Chat, dark alpha checkerboard when transparent, and `[PREVIEW]` stdout metadata — see [`docs/CLI_CHAT_PREVIEW_SPEC.md`](docs/CLI_CHAT_PREVIEW_SPEC.md)), and drives the WPF Render Preview studio & Pop-Out Inspector through the full production pipeline.
- **Process Orchestrator IPC Control (`--ipc-control`)**:
  - Supports line-oriented `stdin`/`stdout` `PAUSE`, `RESUME`, `CANCEL`, and `STATUS` commands (`RenderExecutionController`) with deadlock-free worker/FFmpeg suspension (`NtSuspendProcess`/`NtResumeProcess` on Windows, `SIGSTOP`/`SIGCONT` on Unix) and clean process-tree teardown on cancel (exit code `130`).
- **Single-Pass Source-Generated Streaming JSON (`ChatJson`)**:
  - Streams multi-gigabyte `.json`, `.json.gz`, and UTF-8/16/32 BOM archives in one pass with zero intermediate `JsonDocument` DOM and strict `--offline` purity.
- **Extended Chat & Broadcast Event Schema (`v2.0-extended`) & Compact Notices**:
  - Supports sticky top overlays (`StickyOverlayRenderer`: Predictions with 2-column compacting for locked `> 2`-outcome predictions, vertically stacked Poll bars, Pinned Chat, Hype Trains), dynamic timestamp-accurate moderation (`Strikethrough` / `ReplaceDeleted`), compact 1-line Sub, Gift Sub (`Gifter → Recipient`), and Watch Streak headers, unified left accent bars with `28`-alpha row tints, and baseline-aware roomstate notices.

---

## Prerequisites (Local Compilation)

- **.NET 10.0 SDK** (`10.0.100` or newer)
  - Download from: https://dotnet.microsoft.com/download/dotnet/10.0
  - Verify installation in a terminal with: `dotnet --version`

*(Note: Both `ChatRenderCLI.exe` and `ChatRenderGUI.exe` are **self-contained** — end users running the compiled `.exe` files do **not** need .NET installed on their machines.)*

---

## Option 1: One-Click Local Build Scripts (Windows)

From the root of the repository, run either of the included build scripts:

### A. Command Prompt / File Explorer (`build-win-x64.bat`)
Double-click `build-win-x64.bat` in Windows Explorer, or run in Command Prompt:
```cmd
build-win-x64.bat
```

### B. PowerShell (`build-win-x64.ps1`)
Run in PowerShell:
```powershell
./build-win-x64.ps1
```

Both scripts build and publish standalone, self-contained single-file executables into `./dist/win-x64/`:
```text
./dist/win-x64/ChatRenderCLI.exe
./dist/win-x64/ChatRenderGUI.exe
```

---

## Option 2: Direct `.NET CLI` Commands

### 1. Build `ChatRenderCLI.exe` (Command-Line Interface)
```bash
dotnet publish TwitchDownloaderCLI/TwitchDownloaderCLI.csproj \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:DebugType=none \
  -p:DebugSymbols=false \
  -o ./dist/win-x64
```

### 2. Build `ChatRenderGUI.exe` (Windows WPF Desktop App)
```bash
dotnet publish TwitchDownloaderWPF/TwitchDownloaderWPF.csproj \
  -c Release \
  -r win-x64 \
  --self-contained true \
  -p:PublishSingleFile=true \
  -p:IncludeNativeLibrariesForSelfExtract=true \
  -p:IncludeAllContentForSelfExtract=true \
  -p:DebugType=none \
  -p:DebugSymbols=false \
  -o ./dist/win-x64
```

### 3. Run Unit & Architecture Tests
```bash
dotnet test TwitchDownloaderCore.Tests/TwitchDownloaderCore.Tests.csproj
dotnet test TwitchDownloaderCLI.Tests/TwitchDownloaderCLI.Tests.csproj
```

---

## Option 3: Automated GitHub Actions Build (No Local SDK Needed)

1. Push this repository to GitHub.
2. Open the **Actions** tab in your GitHub repository.
3. Select the **Build ChatRenderCLI & ChatRenderGUI** workflow (`.github/workflows/build-chatrender.yml`), which runs automatically on every `push` or manually via **Run workflow** (`workflow_dispatch`).
4. Download the **`ChatRender-win-x64`** artifact containing both `ChatRenderCLI.exe` and `ChatRenderGUI.exe`.

---

## Usage Examples

### 1. Drop-In Replacement Mode (with `chatrender` verb, Parallel Jobs & Giphy options)
```powershell
ChatRenderCLI.exe chatrender -i chat.json -o chat.mp4 -h 1080 -w 420 --framerate 60 --update-rate 0.2 -j 0 --giphy true --gif-max-height-percent 50 --image-cache-mb 256
```

### 2. Direct Utility Mode (verb omitted — `chatrender` is prepended automatically)
```powershell
ChatRenderCLI.exe -i chat.json -o chat.mp4 -h 1080 -w 420 --framerate 60 --giphy true --image-cache-mb 512
```

### 3. Legacy Syntax Mode (automatic `-m` / `--mode` conversion)
```powershell
ChatRenderCLI.exe -m ChatRender -i chat.json -o chat.mp4
```

### 4. Transparent WebM VP9 Alpha (Video Editors / Overlays)
```powershell
ChatRenderCLI.exe -i chat.json -o chat.webm -w 420 -h 1080 --framerate 60 -j 4 --background-color "#00000000" --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
```

### 5. Generate Static Image & 5-Second Video Previews (`chatpreview`)
Generate a static PNG preview (no FFmpeg required) or a 5-second WebM clip at the default 25% mark or an auto-selected active moment (omit `-i` to preview against the built-in Sample Chat):
```powershell
ChatRenderCLI.exe chatpreview -i chat.json -o preview.png -w 640 -h 1008 --background-color "#33000000" --font Inter --font-size 24 --outline --collision Overwrite
ChatRenderCLI.exe chatpreview -i chat.json -o preview_5s.webm --at auto --duration 5s -w 640 -h 1008 --framerate 60 --background-color "#33000000" --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\"" --collision Overwrite
```

### 6. Manage Standalone FFmpeg & Cache
Downloads a modern, hardware-capable portable FFmpeg release build (`gyan.dev` on Windows x64, BtbN on Windows ARM64/Linux, `martin-riedl.de` on macOS) or clears the local asset cache:
```powershell
ChatRenderCLI.exe ffmpeg -d
ChatRenderCLI.exe cache -c
ChatRenderCLI.exe cache --force-clear
```
