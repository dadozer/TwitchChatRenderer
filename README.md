# ChatRenderCLI & ChatRenderGUI

<div align="center">
  <h3>High-Performance Drop-In Twitch Chat Video Renderer (CLI & Windows GUI)</h3>
  <p>Render Twitch chat logs into smooth, transparent, or solid video overlays <strong>10x–20x faster</strong> than stock TwitchDownloader, with 100% drop-in CLI/JSON compatibility, parallel timeline partitioning, Giphy GIF support, and 60–120+ FPS hardware-direct YUV pipelines.</p>
</div>

---

## Overview

**ChatRender** is a specialized, ultra-fast extraction and architectural overhaul of the TwitchDownloader chat rendering engine, available as both:
- **`ChatRenderCLI.exe`** — A standalone, 100% drop-in compatible command-line renderer with fast static/video preview generation (`chatpreview`) and pause/resume/cancel IPC orchestration (`--ipc-control`) for scripts, automated VOD pipelines, and power users.
- **`ChatRenderGUI.exe`** — A streamlined, single-window Windows WPF desktop application focused exclusively on chat rendering, interactive static & 5-second animated render previewing, and direct multi-file batch rendering.

Built on **.NET 10**, **SkiaSharp**, and **FFmpeg**, the engine compiles raw `.json` / `.json.gz` chat archives into an immutable **`CanonicalTimeline`** IR (`TimelineCompiler`) and executes a unified `1..N` segment compositor pipeline (`AssetCatalog`, `TextLayoutEngine`, `MessageSectionRenderer`, `StickyOverlayRenderer`, `SegmentCompositor`, `FfmpegEncodeCoordinator`)—achieving **10x to 20x faster total render speeds** (and up to **30x+ faster** on high-framerate 60/120 FPS transparent WebM VP9 overlays) while maintaining pixel-accurate visual parity with upstream TwitchDownloader.

---

## 100% Drop-In TwitchDownloader Compatibility

`ChatRenderCLI.exe` is designed as a **zero-friction drop-in replacement** for `TwitchDownloaderCLI.exe chatrender`:

1. **Identical CLI Flags & Short Options**: Every standard `TwitchDownloaderCLI chatrender` option (`-i`, `-o`, `-w`, `-h`, `--framerate`, `--update-rate`, `--background-color`, `--outline`, `--bttv`, `--ffz`, `--stv`, `--badge-filter`, `--input-args`, `--output-args`, etc.) works without changing a single character in existing batch files, PowerShell scripts, or third-party integrations.
2. **Three Supported Invocation Syntaxes**:
   - **Standard Verb Syntax**: `ChatRenderCLI.exe chatrender -i chat.json -o chat.mp4 ...`
   - **Direct Utility Syntax (Verb Omitted)**: `ChatRenderCLI.exe -i chat.json -o chat.mp4 ...` *(automatically infers `chatrender` when the first argument is a flag)*
   - **Legacy Syntax**: `ChatRenderCLI.exe -m ChatRender -i chat.json -o chat.mp4 ...`
3. **Full Archive Compatibility**: Reads all `.json` and compressed `.json.gz` chat files produced by any version of TwitchDownloader (including embedded first-party/third-party emotes, badges, cheer bits, and user avatars).
4. **FFmpeg & Cache Subcommands Retained**: `ChatRenderCLI.exe ffmpeg -d` and `ChatRenderCLI.exe cache -c` / `--force-clear` work identically to upstream TwitchDownloaderCLI.

---

## Additions & Enhancements Over Upstream TwitchDownloader

### 1. Massive Rendering & Encoding Speedups (10x–20x+ Faster)
| Optimization Subsystem | Upstream TwitchDownloader | Enhanced ChatRender Engine |
| :--- | :--- | :--- |
| **Multi-Process Encoding (`-j` / `--jobs`)** | Single FFmpeg process; bottlenecked by single-encoder VP9 alpha / ProRes threading limits | **Parallel Timeline Partitioning**: Splits the render timeline into `N` concurrent segments across isolated worker instances and losslessly stitches them via `ffmpeg -f concat -c copy` |
| **Color Conversion & Pipe I/O** | Writes raw 4-byte/pixel `bgra` over `stdin`; forces FFmpeg to run single-threaded `swscale` on every frame | **Direct Planar YUV (`yuv420p` / `yuva420p`)**: Converts frames in C# via precomputed BT.601 LUTs and 64-bit uniform block fast-paths, cutting pipe bandwidth by **37.5%–62.5%** and eliminating `swscale` |
| **Animated Emote Composition** | Re-composites the entire canvas in `BGRA` and re-converts the full frame to YUV on every animation tick | **Multi-Background Planar YUV Cache (`EmoteSurfaceCache`) & Dirty-Rect Patching**: Pre-bakes emote/GIF frames per active row background (standard, alternating, highlighted user) with generation-safe LRU invalidation and blits directly into YUV memory |
| **High-FPS Idle & Animation Ticks** | Iterates through all active emotes and copies buffers on every tick | **O(1) Next-Transition Short-Circuiting (`AnimNextChangeTickMs`)**: Streams each unique frame once over a timestamped `-f nut` pipe (`FfmpegPipelineBuilder`, even when `--sharpening` is enabled) |
| **Chat Scrolling** | Redraws the entire visible comment stack on every scroll step | **Incremental Scroll Shifting**: Shifts existing canvas pixels upward in memory and rasterizes only newly revealed bottom rows |
| **Startup, Offline Purity & Emoji Loading** | Decodes all ~3,689 emoji PNGs upfront; mutates `ChatRoot` during render; leaks HTTP user lookups in JSON parser | **Immutable `TimelineCompiler` & In-Memory `ZipArchive` Emojis**: Pure single-pass streaming JSON load (`ChatJson`), non-mutating `CanonicalTimeline` IR (zero `Comment.Clone`), and zero-disk emoji indexing |
| **Lookahead Pre-Rendering & Render Preview** | Sequential main-thread layout; separate mock preview drawer in GUI | **Unified Production Pipeline & Render Preview (`ChatPreviewRenderer`)**: Background sliding-window lookahead per worker, dedicated `chatpreview` CLI verb, and interactive WPF GUI static/5s animated preview with Pop-Out Inspector |
| **Alpha Mask Generation (`--generate-mask`)** | Scalar byte-by-byte alpha extraction | **SIMD Vectorized Masking (`SimdPixelConverter`)**: `AVX-512BW`, `AVX2`, `SSSE3`, and ARM64 `AdvSimd` intrinsics processing up to 64 bytes per instruction |

### 2. New Features & Capabilities
- **Giphy GIF Chat Rendering (`--giphy`, `--gif-max-height-percent`)**:
  - Automatically detects bracketed Giphy GIFs posted in Twitch chat (e.g., `[Horse Stare GIF by Jan Metternich]`).
  - Resolves GIFs 8-at-a-time via Giphy search (cached globally in `giphy/resolved.json.gz`) or reads pre-embedded GIF data from the JSON archive, rendering them full-width on their own line below the username.
  - Configurable maximum height cap (`--gif-max-height-percent`, default `33%` of chat height).
- **Lazy Frame Decoding & LRU Memory Budget (`--image-cache-mb`)**:
  - Decodes emote and GIF frames lazily on first draw rather than upfront at startup.
  - Enforces a configurable off-screen LRU memory budget (`--image-cache-mb`, default `256` MB) that evicts off-screen frames while keeping active visible animations resident in RAM.
- **Multi-Gigabyte (`>2 GB`) Streaming Chat JSON Deserializer**:
  - Automatically uses streaming JSON deserialization for massive `.json` and `.json.gz` archives containing embedded GIFs/emotes without hitting .NET's 2 GB array limit.
- **Smart Embedded `"Inter"` Font Resolution**:
  - Bundles the complete **Inter** font family (`Inter Embedded`). Passing `--font Inter` automatically checks if `"Inter"` is installed in the host OS font catalog and seamlessly falls back to the embedded Inter typeface instead of defaulting to Arial or Segoe UI.
- **Automatic WebM VP9 Alpha Optimization & Opt-In VFR (`--vfr`)**:
  - Automatically detects `libvpx-vp9` with `yuva420p` and configures realtime non-RD multi-threading (`-deadline realtime`, `-cpu-used 8`, `-row-mt 1`, `-lag-in-frames 0`, `-auto-alt-ref 0`), width-aware tile columns (`-tile-columns 0/1/2` based on `<512px` / `<1024px` / `1024px+` panel widths), and timeline-friendly keyframe intervals (`-g <clamp(fps*8, 120, 600)>`) for smooth scrubbing in Premiere Pro, DaVinci Resolve, and Wondershare Filmora. Explicit `-auto-alt-ref 0` is always applied for `yuva420p` alpha (even when `-deadline good`/`best` is specified) to prevent VP9 alt-ref alpha corruption.
  - Supports opt-in variable framerate output (`--vfr`, default `false`) via `-fps_mode passthrough` and `-g 120`, emitting only unique chat/emote frames for fast direct FFmpeg downstream compositing while keeping constant framerate (CFR) as the default for NLEs.
- **Render Preview Engine (`chatpreview` CLI Verb & WPF Preview Studio)**:
  - **CLI Static Image & Short Video Previews (`ChatRenderCLI.exe chatpreview`)**: Shares 100% of `chatrender` styling, layout, overlay, trim (`-b`/`-e`), and encoding flags. Defaults to a 5-second video clip (or static PNG/WebP/JPG image inferred from output extension) at the **25%** mark of the effective output render span (`--at 25%`, `--duration 5s`), and also supports exact timestamps (`12m30s`, `00:12:30`, `450s`) or `--at auto` (automatic active-chat moment detection).
  - **Fast Non-Mutating Timeline Slicing & Built-In Sample Chat**: Slices massive VOD JSONs to just the preview window plus ~200 backfill messages and active overlays for ~1–2s preview generation. When `-i` is omitted (or no JSON is loaded in GUI), automatically renders a self-contained ~48-second **Sample Chat** with embedded synthetic badges, emotes, replies, subs, highlights, moderation, and sticky overlays (zero network calls).
  - **Alpha-Aware Dark Checkerboard & Machine-Parseable Metadata**: Composites a neutral dark checkerboard (`#1E1E22` / `#2A2A30`) behind transparent static previews and the GUI viewport *only* when alpha settings are enabled (or pass `--raw-alpha` on CLI for raw transparent PNG/WebP compositing). Emits a structured `[PREVIEW] type=... start=... end=... duration=... percent=... total=... alpha=... checkerboard=... source=...` stdout line for upstream tools (see [`docs/CLI_CHAT_PREVIEW_SPEC.md`](docs/CLI_CHAT_PREVIEW_SPEC.md)).
- **Orchestrator IPC Pause / Resume / Cancel Protocol (`--ipc-control`)**:
  - Opt-in line-oriented `stdin`/`stdout` control protocol (`PAUSE`, `RESUME`, `CANCEL`, `STATUS`) for external process orchestrators (e.g., VOD Automator), emitting `[CTRL] READY capabilities=pause,resume,cancel` and `[CTRL] STATE ...` updates.
  - Enforces deadlock-free pause/resume ordering across C# frame-producer threads and child FFmpeg worker processes (`NtSuspendProcess`/`NtResumeProcess` on Windows; `SIGSTOP`/`SIGCONT` on Linux/macOS), with clean process-tree termination and temp/output file cleanup on cancel (exit code `130`).
- **Extended Chat & Broadcast Event Schema (`v2.0-extended`)**:
  - Full support for live EventSub/IRC enriched `comments[]` and timeline `events[]` alongside 100% backward compatibility with standard TwitchDownloader `.json` files.
  - **Top Overlay Widgets (`StickyTop` | `ChatScroll` | `Off`)**: Render Predictions (with locked multi-option `> 2` predictions automatically compacting into a 2-column grid in original outcome order), Polls (with full-width vertical choice progress rows), Pinned Chat, and Hype Trains either as compact Twitch-authentic sticky headers (coexisting up to 25% of canvas height with priority ordering: *Open/Resolved Prediction > Poll > Pinned Chat > Locked Prediction > Hype Train*, lingering 15s on resolution) or as 1-line scrolling chat notifications.
  - **Compact 1-Line Sub, Gift Sub & Watch Streak Headers**:
    - **Subscriptions & Resubs**: Compacted to a single auto-fitted header row (`(Crown) [Username •] Prime/Tier X Sub • # Months • # Month Streak`) above the chat message, omitting the duplicate header username whenever a chat message follows.
    - **Gift Subscriptions**: Compacted to a single auto-fitted row (`(Gift) Gifter • Gifted # Tier X Subs • # Total` for community mystery gifts, `(Gift) Gifter → Recipient • Tier X Gift Sub` with a vector right-arrow for single-recipient gifts, and `Gifter • Continuing Gift Sub` for continuing gifts).
    - **Watch Streaks**: Compacted to a single auto-fitted header row (`(Flame) [Username •] # Stream Watch Streak!`).
  - **Dynamic Timestamp-Accurate Moderation (`clearchat` & `clearmsg`)**: Messages appear normally when sent and dynamically transition to dimmed + strikethrough (`Strikethrough`, default) or `<message deleted>` (`ReplaceDeleted`) at the exact moderation timestamp, accompanied by optional 1-line moderation notices (`"user was timed out for 600s."`).
  - **Unified Left Accent Bars & Rich Chat Elements**: Consistent left accent bar thickness (`AccentStrokeWidth`), indentation (`AccentIndentWidth`), and subtle `28`-alpha (~11% opacity) row tints across `/announce` banners (`BLUE`, `GREEN`, `ORANGE`, `PURPLE`, `PRIMARY`), Channel Point Highlighted Messages (gray-green `#6B9E82`), First-Time Chatters (gold `#FFB800`), Returning Chatters (sky blue `#00C8FF`), Paid Hype Chat inline currency pills, compact single-line threaded replies (`↱ @Parent: ...`), raid notices, channel point redemptions, gigantified `2.0x` emotes, baseline-aware roomstate mode notices, and inline Shared Chat badges.
- **Streamlined `ChatRenderGUI.exe` (Windows WPF Desktop App)**:
  - Launches directly into the **Chat Render** workspace with an interactive **Render Preview** studio driven by the full production pipeline (`ChatPreviewRenderer`)—supporting timeline scrubbing, Jump-To timestamp/`%` input, `Auto` busy-moment jump, `Static` vs. `5s Clip` looping playback, **Save Image** / **Save 5s Video** exports, a full-size **Pop-Out Preview Inspector** (`Fit` / `100% Native` zoom), alpha-aware dark checkerboard preview, and automatic **Sample Chat** fallback when no JSON is loaded.
  - Includes a dedicated **Events & Overlays** configuration tab to customize or disable every `v2.0-extended` widget, moderation behavior, and chat enrichment.
  - Shares canonical `FfmpegCodecPresets` with the CLI, stores custom FFmpeg preset overrides cleanly in `%AppData%\ChatRenderGUI\ffmpeg-presets.json`, adds a **Parallel Segments (`0 = Auto`)** control on the Encoding tab, and supports **Direct Multi-File Batch Rendering** when selecting multiple `.json` / `.json.gz` files via **Browse**.

---

## New CLI Flags Summary (In Addition to Standard TwitchDownloader Flags)

| Flag | Default | Description |
| :--- | :--- | :--- |
| `-j`, `--jobs <int>` | `0` (Auto) | Number of parallel FFmpeg encoding segments (`0` = auto-scale by CPU cores, codec, and duration; `1` = single-stream; `2`–`16` = explicit parallel segments stitched losslessly via `ffmpeg -f concat -c copy`). |
| `--vfr <bool>` | `false` | Opt-in variable framerate output (`-fps_mode passthrough`). Encodes only unique chat/emote frames for fast direct FFmpeg compositing (`overlay` / `overlay_cuda`) while preserving `--framerate` tick precision; leave `false` for NLEs. |
| `--progress-format <mode>` | `default` | Aggregated FFmpeg-tracked progress output (`default` for smoothed `[STATUS]` percentage, `ffmpeg` for classic FFmpeg stats lines on stderr, `ffmpeg-stdout` for classic FFmpeg stats on stdout, or `ffmpeg-progress` for FFmpeg `-progress pipe:1` key=value blocks on stdout). |
| `--ipc-control <bool>` | `false` | Enables line-oriented `stdin`/`stdout` IPC orchestration (`PAUSE`, `RESUME`, `CANCEL`, `STATUS`) with `[CTRL]` status handshake and deadlock-free worker/FFmpeg suspension. |
| `chatpreview --type <mode>` | `auto` | *(Verb: `chatpreview`)* Output type: `auto` (inferred from `-o` extension, default `video`), `image` (`.png`/`.webp`/`.jpg`), or `video` (`.webm`/`.mp4`/`.mkv`/`.mov`). |
| `chatpreview --at <pos>` | `25%` | *(Verb: `chatpreview`)* Position within effective render bounds: percentage (`25%`), timestamp (`12m30s`, `00:12:30`, `450s`), or `auto` (scans for an active chat moment). |
| `chatpreview --duration <dur>` | `5s` | *(Verb: `chatpreview`)* Video preview clip duration (e.g., `5s`, `3500ms`, `0:05`). Ignored for static images. |
| `chatpreview --raw-alpha` | `false` | *(Verb: `chatpreview`)* Preserves raw alpha transparency on static image previews instead of compositing the dark alpha preview checkerboard. |
| `chatpreview --image-quality <int>` | `95` | *(Verb: `chatpreview`)* Encoding quality (`1`–`100`) for JPEG or WebP static image previews. |
| `--giphy <bool>` | `true` | Render bracketed Giphy GIFs (`[Title GIF by Author]`) posted in chat. |
| `--gif-max-height-percent <int>` | `33` | Maximum height of a rendered GIF as a percentage of total chat height (`1`–`100`). |
| `--image-cache-mb <int>` | `256` | Memory budget in MB for off-screen decoded emote/GIF frames before LRU eviction. |
| `--prediction-mode <mode>` | `StickyTop` | How to render Twitch Predictions (`StickyTop`, `ChatScroll`, `Off`). |
| `--poll-mode <mode>` | `StickyTop` | How to render Twitch Polls (`StickyTop`, `ChatScroll`, `Off`). |
| `--pinned-chat-mode <mode>` | `StickyTop` | How to render Pinned Chat messages (`StickyTop`, `ChatScroll`, `Off`). |
| `--hype-train-mode <mode>` | `ChatScroll` | How to render Hype Train events (`StickyTop`, `ChatScroll`, `Off`). |
| `--moderation-mode <mode>` | `Strikethrough` | How moderated messages are rendered (`Strikethrough`, `ReplaceDeleted`, `Hide`, `Off`). |
| `--moderation-notices <bool>` | `true` | Insert 1-line moderation notices in chat scroll when a user is timed out, banned, or has a message deleted. |
| `--clear-all <bool>` | `false` | Apply moderation mode to all prior messages when a moderator clears the entire chat (`clear_all`). |
| `--roomstate-notices <bool>` | `true` | Show 1-line notices when chat room modes change (Slow, Sub-Only, Emote-Only, Follower-Only, R9K). |
| `--replies <bool>` | `true` | Render compact 1-line threaded reply headers (`↱ @Parent: ...`) above reply messages. |
| `--first-chatter <bool>` | `true` | Highlight first-time and returning chatter messages with a subtle left accent bar. |
| `--announcements <bool>` | `true` | Render `/announce` moderator banners with Twitch colored accent bars. |
| `--raids <bool>` | `true` | Render incoming raid system notifications in chat scroll. |
| `--channel-points <bool>` | `true` | Render channel point custom reward redemptions with reward background highlights. |
| `--hype-chat <bool>` | `true` | Render paid Hype Chat inline currency pills and subtle row tints. |
| `--power-ups <bool>` | `true` | Render Bits Power-Up effects such as `2.0x` gigantified emotes. |
| `--shared-chat-badge <bool>` | `true` | Render a small inline badge on messages originating from a partner channel during Shared Chat. |

---

## Quickstart

### 1. Build Both Executables (`ChatRenderCLI.exe` & `ChatRenderGUI.exe`)
Run either of the included one-click build scripts on Windows (requires [.NET 10.0 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)):
- **Command Prompt / Explorer**: Double-click or run `build-win-x64.bat`
- **PowerShell**: `./build-win-x64.ps1`

This produces standalone, self-contained single-file executables in `dist\win-x64\`:
- `dist\win-x64\ChatRenderCLI.exe`
- `dist\win-x64\ChatRenderGUI.exe`

### 2. Ensure FFmpeg is Available
If `ffmpeg.exe` is not already on your system PATH or next to the executable, download a modern, hardware-capable portable FFmpeg release build via the CLI (`gyan.dev` on Windows x64, BtbN on Windows ARM64/Linux, `martin-riedl.de` on macOS):
```cmd
ChatRenderCLI.exe ffmpeg -d
```

### 3. Render via GUI or CLI
- **Desktop GUI**: Launch `ChatRenderGUI.exe`, select one or more `.json` / `.json.gz` chat files, preview your layout in real time, and click **Render**.
- **Command Line**:
  ```cmd
  ChatRenderCLI.exe -i chat.json -o chat.mp4 -w 420 -h 1080 --framerate 60
  ```

---

## Common CLI Workflows & Examples

### 1. High-Speed Transparent WebM Video (Filmora, Premiere Pro, DaVinci Resolve, OBS)
Renders a 60 FPS transparent VP9 alpha overlay using parallel timeline partitioning and direct `yuva420p` planar pipes:
```cmd
ChatRenderCLI.exe -i chat.json -o chat.webm -w 420 -h 1080 --framerate 60 --background-color "#00000000" --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
```

### 2. Explicit Parallel Segment Encoding (`-j 4`) & Opt-In VFR (`--vfr`)
Force 4 concurrent encoding segments on high-core-count CPUs (e.g. Ryzen 9 / Ryzen 7 9800X3D / Core i9):
```cmd
ChatRenderCLI.exe -i chat.json -o chat.webm -w 420 -h 1080 --framerate 60 -j 4 --background-color "#00000000" --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
```
If compositing downstream directly in FFmpeg rather than an NLE, add `--vfr` to skip static-frame CFR expansion and dramatically reduce encode time and file size:
```cmd
ChatRenderCLI.exe -i chat.json -o chat.webm -w 420 -h 1080 --framerate 60 -j 4 --vfr --background-color "#00000000" --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
```

### 3. Solid 60 FPS MP4 (H.264) with Outlines
```cmd
ChatRenderCLI.exe -i chat.json -o chat.mp4 -w 420 -h 1080 --framerate 60 --update-rate 0.2 --outline
```

### 4. Dual-Output H.264 + Synchronized Alpha Mask (`--generate-mask`)
For editors that do not support WebM or ProRes alpha channels, generate `chat.mp4` and `chat_mask.mp4` simultaneously:
```cmd
ChatRenderCLI.exe -i chat.json -o chat.mp4 -w 400 -h 900 --generate-mask
```

### 5. Custom Styling & Giphy Memory Tuning
```cmd
ChatRenderCLI.exe -i chat.json -o chat.mp4 -w 450 -h 1080 --background-color "#121214" --alt-background-color "#18181b" --alternate-backgrounds --font "Inter" --font-size 15 --framerate 60 --giphy true --gif-max-height-percent 50 --image-cache-mb 512
```

### 6. Static Image & 5-Second Video Previews (`chatpreview`)
Generate a quick static PNG preview at the default 25% mark (with automatic dark checkerboard for transparent backgrounds, no FFmpeg required), or a 5-second transparent WebM clip:
```cmd
ChatRenderCLI.exe chatpreview -i chat.json -o preview.png -w 640 -h 1008 --background-color "#33000000" --font Inter --font-size 24 --outline
ChatRenderCLI.exe chatpreview -i chat.json -o preview_5s.webm --at auto --duration 5s -w 640 -h 1008 --framerate 60 --background-color "#33000000" --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
```
*(Omit `-i` to preview styling against the built-in Sample Chat dataset, or add `--raw-alpha` on static PNG/WebP previews to preserve raw transparency for compositing over a VOD frame.)*

---

## Documentation Links

- **[Full CLI Reference Manual (`TwitchDownloaderCLI/README.md`)](TwitchDownloaderCLI/README.md)** — Complete documentation for every `chatrender`, `chatpreview`, `ffmpeg`, and `cache` CLI flag, IPC control protocol, bitmask, and production preset.
- **[Upstream `chatpreview` Integration Spec (`docs/CLI_CHAT_PREVIEW_SPEC.md`)](docs/CLI_CHAT_PREVIEW_SPEC.md)** — Machine-parseable `[PREVIEW]` stdout contract, feature detection probe, alpha/checkerboard behavior, and integration examples for automation tools.
- **[Desktop GUI Guide (`TwitchDownloaderWPF/README.md`)](TwitchDownloaderWPF/README.md)** — Guide to `ChatRenderGUI.exe`, the interactive Render Preview studio & Pop-Out Inspector, parallel segment settings, and multi-file batch rendering.
- **[Build & Compilation Guide (`BUILD_GUIDE.md`)](BUILD_GUIDE.md)** — Instructions for building `ChatRenderCLI.exe` and `ChatRenderGUI.exe` locally or via GitHub Actions.
- **[Architecture & Optimization Plan (`OPTIMIZATION_PLAN.md`)](OPTIMIZATION_PLAN.md)** — Deep-dive technical reference on the multi-phase rendering and encoding optimizations.

---

## Third-Party Credits & Licenses

- **Upstream TwitchDownloader** (© lay295 and contributors) — Original chat rendering architecture and models.
- **SkiaSharp & HarfBuzzSharp** (© Microsoft Corporation, Google LLC) — 2D rasterization and complex text shaping.
- **FFmpeg** (© The FFmpeg developers) — Video muxing, concatenation, and codec encoding.
- **Noto Color Emoji & Twemoji** — Vector and color emoji assets.
- **Inter Font Family** (© Rasmus Andersson) — Modern UI typeface bundled directly into the binaries.
- **HandyControl** — WPF controls for `ChatRenderGUI.exe`.

Full license texts are available in [LICENSE.txt](LICENSE.txt) and `TwitchDownloaderCore/Resources/THIRD-PARTY-LICENSES.txt`.
