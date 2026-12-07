# ChatRenderCLI Reference Manual

A high-performance, 100% drop-in compatible command-line tool engineered to render Twitch chat logs (`.json` or `.json.gz`) into video files (`.mp4`, `.webm`, `.mov`, etc.) with full animated emote support, Giphy GIFs, native emoji rendering, parallel timeline partitioning, and hardware-direct 60–120+ FPS planar YUV pipelines.

---

## Table of Contents

- [Drop-In TwitchDownloader Compatibility](#drop-in-twitchdownloader-compatibility)
- [New Capabilities & Additions Over Upstream TwitchDownloader](#new-capabilities--additions-over-upstream-twitchdownloader)
- [Overview & Invocation Syntax](#overview--invocation-syntax)
- [Global Arguments](#global-arguments)
- [Mode: `chatrender`](#mode-chatrender)
  - [Input & Output](#input--output)
  - [Dimensions & Trimming](#dimensions--trimming)
  - [Framerate, Animation Timing & Parallel Jobs](#framerate-animation-timing--parallel-jobs)
  - [Colors & Appearance](#colors--appearance)
  - [Typography & Fonts](#typography--fonts)
  - [Emotes, Badges & Giphy GIFs](#emotes-badges--giphy-gifs)
  - [Fine-Grained Layout & Element Scaling](#fine-grained-layout--element-scaling)
  - [Chat Moderation & Filtering](#chat-moderation--filtering)
  - [Events, Overlays & Extended Schema (`v2.0-extended`)](#events-overlays--extended-schema-v20-extended)
  - [FFmpeg & Video Encoding Arguments](#ffmpeg--video-encoding-arguments)
  - [System & Temporary Paths](#system--temporary-paths)
- [Mode: `chatpreview`](#mode-chatpreview)
- [Mode: `ffmpeg`](#mode-ffmpeg)
- [Mode: `cache`](#mode-cache)
- [Video Production Guides](#video-production-guides)
  - [1. Transparent WebM VP9 Alpha (Filmora, Premiere, DaVinci, OBS)](#1-transparent-webm-vp9-alpha-filmora-premiere-davinci-obs)
  - [2. Apple ProRes 4444 Transparent MOV](#2-apple-prores-4444-transparent-mov)
  - [3. Dual-Stream Alpha Masking (--generate-mask)](#3-dual-stream-alpha-masking---generate-mask)
  - [4. High Frame Rate (60 & 120 FPS) & Parallel Timeline Partitioning](#4-high-frame-rate-60--120-fps--parallel-timeline-partitioning)
  - [5. Embedded Giphy GIFs & Memory Management](#5-embedded-giphy-gifs--memory-management)
- [Example Commands](#example-commands)
- [Technical Reference](#technical-reference)
  - [Time Duration Syntax](#time-duration-syntax)
  - [Color Hex Formats](#color-hex-formats)
  - [Badge Filter Bitmask](#badge-filter-bitmask)
  - [Log Level Flags](#log-level-flags)
  - [File Collision Modes](#file-collision-modes)

---

## Drop-In TwitchDownloader Compatibility

`ChatRenderCLI.exe` is 100% command-line and file-format compatible with `TwitchDownloaderCLI.exe`:

- **Zero Script Changes Required**: You can alias or rename `ChatRenderCLI.exe` to `TwitchDownloaderCLI.exe` in any existing workflow that calls `chatrender`, `ffmpeg`, or `cache`. All flag names, short aliases, default values, and FFmpeg template placeholders (`{fps}`, `{width}`, `{height}`, `{pix_fmt}`, `{save_path}`, `{max_int}`) behave identically.
- **Three Invocation Syntaxes Supported**:
  1. **Standard Verb**: `ChatRenderCLI.exe chatrender -i chat.json -o chat.mp4 ...`
  2. **Direct Flag Invocation (No Verb Required)**: `ChatRenderCLI.exe -i chat.json -o chat.mp4 ...`
  3. **Legacy `-m` / `--mode` Syntax**: `ChatRenderCLI.exe -m ChatRender -i chat.json -o chat.mp4 ...`
- **Full `.json` & `.json.gz` Archive Support**: Reads any chat JSON produced by TwitchDownloader (including embedded first-party/third-party emotes, badges, cheer bits, avatars, and Giphy payloads).

---

## New Capabilities & Additions Over Upstream TwitchDownloader

In addition to 100% compatibility with upstream `TwitchDownloaderCLI chatrender`, `ChatRenderCLI` introduces major functional and performance upgrades:

1. **Cost-Weighted Parallel Segment Partitioning (`-j` / `--jobs`)**:
   - Partitions the render timeline into `N` cost-balanced slices (`SegmentPartitioner.ComputeCostWeightedSegments`, concentrating workers on dense chat/emote bursts rather than naive equal-duration splits) across isolated `RenderWorkerState` instances, encoding each segment with its own FFmpeg process and stitching them losslessly via `ffmpeg -f concat -c copy`.
   - Overcomes single-process encoder bottlenecks (especially narrow-panel `libvpx-vp9` alpha and `prores_ks`) for **2x–4x+ additional speedup** on multi-core CPUs.
2. **Direct Planar YUV (`yuv420p` & `yuva420p`) & Timestamped NUT (`-f nut`) VFR Pipe**:
   - Converts frames directly in C# using an `Avx2` `8x2` / `Vector128` `4x2` BT.601 kernel, zero-division reciprocal LUTs, and uniform-block skips, cutting pipe bandwidth by **37.5%–62.5%** and eliminating FFmpeg's single-threaded `bgra -> yuva420p` `swscale` conversion.
   - Streams each unique frame **once** with exact PTS over a lightweight `-f nut` container (`NutPipeMuxer`) into FFmpeg's `-vf fps={fps}` filter, eliminating duplicate multi-megabyte pipe writes across stationary ticks.
3. **Multi-Background Planar YUV Emote Cache (`EmoteSurfaceCache`) & Dirty-Rect Blitting**:
   - Animated emotes and Giphy GIF frames are pre-composited into planar YUV + Alpha per active row background (standard, alternating row, highlighted user) with generation-safe invalidation on LRU eviction. On animation-only ticks, advancing emotes are blitted directly into the YUV planes or updated strictly inside coalesced 2D `DirtyRect` regions.
4. **O(1) Next-Transition Short-Circuiting, Incremental Scroll & `SKTextBlob` Batching**:
   - Tracks `AnimNextChangeTickMs` across visible animated emotes to coalesce unchanged high-FPS ticks in `< 0.001 ms`, shifts existing BGRA and YUV planes upward in-place (`ShiftYuvPlanesUp`) on scroll steps, batches same-line plain text into single `SKTextBlob` horizontal runs, and pre-renders upcoming sections on background lookahead threads.
5. **Giphy GIF Chat Support (`--giphy`, `--gif-max-height-percent`)**:
   - Detects bracketed Giphy GIFs in chat comments (e.g., `[Horse Stare GIF by Jan Metternich]`), resolves them 8-at-a-time via Giphy search (cached in `giphy/resolved.json.gz`) or reads embedded GIF data from the JSON, and renders them full-width below the username.
6. **Immutable `CanonicalTimeline` IR, LRU Memory Budget (`--image-cache-mb`), & Single-Pass Streaming JSON**:
   - Streams `.json` / `.json.gz` / UTF-8/16/32 BOM archives in a single pass via source-generated `ChatJsonContext` (with strict `--offline` purity and zero intermediate `JsonDocument` DOM), compiles an immutable `CanonicalTimeline` (`TimelineCompiler`) with zero render-time `Comment.Clone()` calls, decodes emojis from an in-memory `ZipArchive`, and evicts off-screen frames via `--image-cache-mb` (default `256` MB).
7. **Smart `"Inter"` Font Resolution**:
   - Passing `--font Inter` automatically uses the built-in `Inter Embedded` typeface when `"Inter"` is not installed in the OS font catalog, avoiding unintended fallback to system defaults.
8. **Dedicated Render Preview Subcommand (`chatpreview`)**:
   - Generates static image previews (`.png`, `.webp`, `.jpg` — no FFmpeg required) or short video clips (default `5s` at `25%` of effective render length) using the full production pipeline over a non-mutating sliced timeline (~200 backfill messages + active overlays) or a built-in ~48s **Sample Chat** when `-i` is omitted. Emits machine-parseable `[PREVIEW]` metadata to stdout (see [`../docs/CLI_CHAT_PREVIEW_SPEC.md`](../docs/CLI_CHAT_PREVIEW_SPEC.md)).
9. **Process Orchestrator IPC Control (`--ipc-control`)**:
   - Opt-in line-oriented `stdin`/`stdout` control protocol (`PAUSE`, `RESUME`, `CANCEL`, `STATUS`) with `[CTRL]` handshake lines and deadlock-free worker/FFmpeg suspension (`NtSuspendProcess`/`NtResumeProcess` on Windows, `SIGSTOP`/`SIGCONT` on Unix) plus clean process-tree teardown on cancel (exit code `130`).

---

## Overview & Invocation Syntax

ChatRenderCLI supports four execution verbs:
1. **`chatrender`**: Renders chat logs into video.
2. **`chatpreview`**: Generates a static image or short video preview of rendered chat (using a chat JSON or the built-in Sample Chat).
3. **`ffmpeg`**: Downloads or verifies standalone FFmpeg.
4. **`cache`**: Manages and clears cached emotes, badges, and GIF resolutions.

### Direct Invocation (No Verb Required)
Because rendering is the primary operation, ChatRenderCLI automatically assumes `chatrender` if the first argument starts with `-`. All three of the following commands are completely equivalent:

```cmd
ChatRenderCLI.exe chatrender -i chat.json -o chat.mp4 -w 420 -h 1080 --framerate 60
ChatRenderCLI.exe -i chat.json -o chat.mp4 -w 420 -h 1080 --framerate 60
ChatRenderCLI.exe -m ChatRender -i chat.json -o chat.mp4 -w 420 -h 1080 --framerate 60
```

---

## Global Arguments
Arguments available across all modes.

#### `--banner`
- **Type**: `bool` (Default: `true`)
- Displays application version, copyright, and target runtime info at startup. Disable with `--banner=false`.

#### `--log-level`
- **Type**: `EnumFlags` (Default: `Status,Info,Warning,Error`)
- Controls terminal output verbosity. Applicable values: `None`, `Status`, `Verbose`, `Info`, `Warning`, `Error`, `Ffmpeg`.
- Passing `None` suppresses all logging and implies `--banner=false`. See [Log Level Flags](#log-level-flags) for combining flags.

---

## Mode: `chatrender`

### Input & Output

#### `-i` / `--input` *(REQUIRED)*
- **Type**: `string`
- Absolute or relative path to the source chat log.
- Accepts standard `.json` files or gzip-compressed `.json.gz` archives. Large chat logs (>2 GB) automatically use the streaming deserializer.

#### `-o` / `--output` *(REQUIRED)*
- **Type**: `string`
- Destination path for the rendered video (e.g., `chat.mp4`, `chat.webm`, `chat.mov`).

#### `--collision`
- **Type**: `enum` (Default: `Prompt`)
- Action to take if the output file already exists. Valid values:
  - `Prompt`: Ask user via terminal whether to overwrite.
  - `Overwrite`: Replace the existing file without asking.
  - `Rename`: Append an incremental number (e.g., `chat (1).mp4`).
  - `Exit`: Immediately terminate without overwriting.

---

### Dimensions & Trimming

#### `-w` / `--chat-width`
- **Type**: `int` (Default: `350`)
- Width of the rendered video frame in pixels. Must be an even number when using `yuv420p` / `yuva420p` codecs.

#### `-h` / `--chat-height`
- **Type**: `int` (Default: `600`)
- Height of the rendered video frame in pixels. Must be an even number when using `yuv420p` / `yuva420p` codecs.

#### `-b` / `--beginning`
- **Type**: `TimeDuration` (Default: `-1`, no trim)
- Trims the render to start at a specified offset relative to the beginning of the chat log. See [Time Duration Syntax](#time-duration-syntax).

#### `-e` / `--ending`
- **Type**: `TimeDuration` (Default: `-1`, no trim)
- Trims the render to stop at a specified offset relative to the beginning of the chat log. See [Time Duration Syntax](#time-duration-syntax).

#### `--dispersion`
- **Type**: `bool` (Default: `false`)
- Disperses whole-second bucketed chat messages evenly across the 1-second window `[S, S + 1.0)` so 1s-chunked VOD backfill logs and truncated-timestamp archives scroll smoothly at sub-second intervals (works automatically with the default `--update-rate 0.2`).

---

### Framerate, Animation Timing & Parallel Jobs

#### `--framerate`
- **Type**: `int` (Default: `30`)
- Video output framerate in frames per second (FPS). Common values: `30`, `60`, `120`.
- At high framerates (60+ FPS), the engine's zero-allocation repeat counting, direct YUV dirty-region emote blitting, and O(1) next-transition short-circuiting prevent CPU waste on unchanged ticks.

#### `--vfr`
- **Type**: `bool` (Default: `false`)
- Outputs a variable framerate (VFR) video (`-fps_mode passthrough`) containing only unique chat/emote frames instead of expanding static stretches to constant framerate via `-vf fps={fps}`.
- Significantly reduces encode time and output file size when compositing downstream directly with FFmpeg (e.g., `overlay` / `overlay_cuda`), while preserving `--framerate` tick precision for animations and timestamps. Leave disabled (`false`) when importing into NLEs like Premiere Pro or DaVinci Resolve that prefer constant framerate media.

#### `--progress-format`
- **Type**: `string` (Default: `default`)
- Controls how aggregated, smoothed render progress (measured from actual FFmpeg worker encode time across all parallel segments on a steady 500ms cadence) is emitted:
  - `default`: Standard `[STATUS] - Rendering Video X% (Elapsed | Remaining)` on `stdout`, now backed by real FFmpeg encode time and sliding-window EMA ETA smoothing.
  - `ffmpeg` (aliases: `ffmpeg-stderr`, `stderr`): Emits unified FFmpeg-identical single-line stats (`frame=... fps=... q=-0.0 size=...KiB time=HH:MM:SS.cc bitrate=...kbits/s speed=...x`) on `stderr` (while keeping `[STATUS]` on `stdout`).
  - `ffmpeg-stdout`: Emits the same unified FFmpeg single-line stats on `stdout` instead of `[STATUS]` percentage overwrites.
  - `ffmpeg-progress` (aliases: `pipe`, `keyvalue`, `kv`): Emits FFmpeg `-progress pipe:1` key=value blocks (`frame=`, `fps=`, `total_size=`, `out_time_us=`, `out_time_ms=`, `out_time=`, `speed=`, `progress=continue|end`) on `stdout`. Combine with `--log-level Error` for a pure telemetry stream on `stdout`.

#### `--ipc-control` *(NEW)*
- **Type**: `bool` (Default: `false`)
- Enables the line-oriented UTF-8 `stdin`/`stdout` IPC control protocol for external orchestrators (supported on both `chatrender` and `chatpreview`).
- On startup, immediately flushes `[CTRL] READY capabilities=pause,resume,cancel` to `stdout`.
- Accepts newline-terminated commands on `stdin` (case-insensitive):
  - `PAUSE`: Parks C# frame-producer threads at a safe frame boundary, suspends active child FFmpeg processes (`NtSuspendProcess` on Windows; `SIGSTOP` on Linux/macOS), pauses internal stall watchdogs, and emits `[CTRL] STATE PAUSED phase=<phase> workers=<count>` (or `[CTRL] STATE PAUSING reason=<phase>` while transitioning to a safe boundary).
  - `RESUME`: Resumes child FFmpeg processes first (`NtResumeProcess` / `SIGCONT`), re-anchors ETA/watchdog timestamps, unblocks C# worker threads, and emits `[CTRL] STATE RUNNING`.
  - `CANCEL`: Triggers clean cancellation even while paused, kills all child FFmpeg process trees, deletes temporary segment/partial output files, and exits cleanly with exit code `130`.
  - `STATUS`: Re-emits the current `[CTRL] STATE ...` line for state reconciliation.

#### `--update-rate`
- **Type**: `double` (Default: `0.2`)
- Time interval in seconds between chat scroll updates. For example, `0.2` updates the chat scroll position every 200 milliseconds (every 12 ticks at 60 FPS).
- Lower values result in smoother, more continuous chat scrolling; higher values create stepping/chunked scrolling.

#### `-j` / `--jobs` *(NEW)*
- **Type**: `int` (Default: `0`, auto-scale)
- Number of parallel FFmpeg encoding segments to run concurrently.
- **`0` (Auto)**: Automatically scales based on CPU core count, chat panel width, codec class, and timeline duration (`ResolveAutoParallelJobs` — up to `8` workers on narrow `<512px` VP9 where tile parallelism is constrained, up to `6` on wide VP9 / ProRes / QTRLE, `1–3` on NVENC/AMF hardware session limits, and up to `4` on CPU x264/x265, with an 8-second minimum auto segment floor).
- **`1`**: Forces single-stream sequential encoding (no temporary segment files).
- **`2`–`16`**: Partitions the timeline into `N` cost-weighted segments (`ComputeCostWeightedSegments`, concentrating workers on dense chat/emote bursts and snapping boundaries to `--update-rate`) encoded concurrently and stitched losslessly via `ffmpeg -f concat -c copy`.

#### `--sharpening`
- **Type**: `bool` (Default: `false`)
- Applies FFmpeg `smartblur` sharpening (`smartblur=lr=1:ls=-1.0`) to the primary video stream (automatically omitted on `--generate-mask` streams). Composed directly into `-vf` *before* `fps={fps}` (or without `fps={fps}` when `--vfr` is enabled) by `FfmpegPipelineBuilder` so sharpening executes once per unique frame while preserving direct planar `yuv420p`/`yuva420p` and `-f nut` VFR piping. Recommended primarily for high-resolution renders (`--font-size` 24+).

#### `--generate-mask`
- **Type**: `bool` (Default: `false`)
- In addition to the primary video output, generates a synchronized black-and-white alpha mask video (`<name>_mask.<ext>`). White pixels represent chat content; black pixels represent transparency. Vectorized via `AVX-512BW` / `AVX2` / `SSSE3` / `AdvSimd` SIMD intrinsics.

#### `--skip-drive-waiting`
- **Type**: `bool` (Default: `false`)
- Disables output drive synchronization waits between frame dispatches. Can increase render speed by 1–5% on NVMe SSDs and fast local drives.

---

### Colors & Appearance

#### `--background-color`
- **Type**: `string` (Default: `#111111`)
- Base background color in `#RRGGBB` or `#AARRGGBB` hex format.
- Set to `#00000000` for fully transparent video backgrounds.

#### `--alt-background-color`
- **Type**: `string` (Default: `#191919`)
- Alternate message background color when `--alternate-backgrounds` is enabled. Accepts `#RRGGBB` or `#AARRGGBB`.

#### `--highlight-user-color`
- **Type**: `string` (Default: `#C8FF0059`)
- Background tint color applied behind messages sent by users specified in `--highlight-users`. Accepts `#RRGGBB` or `#AARRGGBB`.

#### `--message-color`
- **Type**: `string` (Default: `#ffffff`)
- Default text color for chat message text in `#RRGGBB` or `#AARRGGBB`.

#### `--alternate-backgrounds`
- **Type**: `bool` (Default: `false`)
- Alternates the background color of every other chat comment using `--alt-background-color` to enhance readability.

#### `--readable-colors`
- **Type**: `bool` (Default: `true`)
- Automatically adjusts username contrast against dark/light backgrounds to ensure readability.

#### `--outline`
- **Type**: `bool` (Default: `false`)
- Draws a distinct solid outline around rendered text and messages, ideal for transparent overlays placed on bright or complex video backgrounds.

#### `--outline-size`
- **Type**: `double` (Default: `4`)
- Stroke thickness in pixels when `--outline` is enabled.

---

### Typography & Fonts

#### `-f` / `--font`
- **Type**: `string` (Default: `Inter Embedded`)
- Font family to use for rendering chat text.
- **Smart Embedded Inter Mapping**: ChatRenderCLI bundles the complete **Inter** font family internally. Specifying `--font Inter` or `--font "Inter Embedded"` will automatically use the high-legibility embedded Inter typeface unless a local `"Inter"` font family is installed on the host operating system.

#### `--font-size`
- **Type**: `double` (Default: `12`)
- Base font size in points for chat messages.

#### `--message-fontstyle`
- **Type**: `string` (Default: `normal`)
- Font weight/style for message text. Options: `normal`, `bold`, `italic`, `bolditalic`.

#### `--username-fontstyle`
- **Type**: `string` (Default: `bold`)
- Font weight/style for chat usernames. Options: `normal`, `bold`, `italic`, `bolditalic`.

#### `--scale-username`
- **Type**: `double` (Default: `1.0`)
- Multiplier to scale username font size relative to the base `--font-size`.

---

### Emotes, Badges & Giphy GIFs

#### `--bttv`
- **Type**: `bool` (Default: `true`)
- Enables BetterTTV (BTTV) static and animated emotes. Disable with `--bttv=false`.

#### `--ffz`
- **Type**: `bool` (Default: `true`)
- Enables FrankerFaceZ (FFZ) static and animated emotes. Disable with `--ffz=false`.

#### `--stv`
- **Type**: `bool` (Default: `true`)
- Enables 7TV static and animated emotes. Disable with `--stv=false`.

#### `--allow-unlisted-emotes`
- **Type**: `bool` (Default: `true`)
- Allows unlisted 7TV emotes to be fetched and rendered.

#### `--giphy` *(NEW)*
- **Type**: `bool` (Default: `true`)
- Enables rendering of embedded or linked Giphy GIFs posted in Twitch chat (e.g., `[Horse Stare GIF by Jan Metternich]`). GIFs are displayed full-width below the username.

#### `--gif-max-height-percent` *(NEW)*
- **Type**: `int` (Default: `33`)
- Caps the rendered height of a GIF as a percentage of the total `--chat-height`. A value of `33` ensures a GIF never occupies more than a third of the visible chat window; `100` allows full-height GIFs.

#### `--image-cache-mb` *(NEW)*
- **Type**: `int` (Default: `256`)
- Memory budget in megabytes for caching decoded off-screen emote and GIF frames. Active on-screen frames are always retained. Off-screen frames are evicted via an LRU policy when the budget is reached.

#### `--sub-messages`
- **Type**: `bool` (Default: `true`)
- Enables rendering of compact 1-line subscription, resubscription, gift subscription, and watch streak headers with left accent bars:
  - **Subs & Resubs**: `(Crown Icon) [Username •] Prime/Tier X Sub • # Months • # Month Streak` (omits the header username when a chat message follows on the next line).
  - **Mystery / Community Gift Subs**: `(Gift Box Icon) Gifter • Gifted # Tier X Subs • # Total`
  - **Single-Recipient Gift Subs**: `(Gift Icon) Gifter → Recipient • Tier X Gift Sub`
  - **Watch Streaks**: `(Flame Icon) [Username •] # Stream Watch Streak!`

#### `--badges`
- **Type**: `bool` (Default: `true`)
- Enables rendering of user badges (Subscriber, Moderator, VIP, Turbo, Bits, etc.).

#### `--badge-filter`
- **Type**: `int` (Default: `0`)
- Bitmask integer to filter out specific badge types. See [Badge Filter Bitmask](#badge-filter-bitmask) for calculation details.

#### `--avatars`
- **Type**: `bool` (Default: `false`)
- Renders user profile avatars to the left of badges and usernames.

#### `--emoji-vendor`
- **Type**: `string` (Default: `notocolor`)
- Color emoji vendor font. Options:
  - `notocolor` / `google`: Bundled Google Noto Color Emoji.
  - `twemoji` / `twitter`: Bundled Twitter Twemoji.
  - `system` / `none`: Fall back to host operating system emoji font.

#### `--offline`
- **Type**: `bool` (Default: `false`)
- Disables all external HTTP network requests. Renders strictly from assets pre-embedded inside the chat JSON archive.

---

### Fine-Grained Layout & Element Scaling

Customize visual spacing, padding, and proportions with multiplier floats (Default `1.0`):

| Option | Default | Description |
| :--- | :--- | :--- |
| `--scale-emote` | `1.0` | Multiplier for emote image size. |
| `--scale-badge` | `1.0` | Multiplier for badge icon size. |
| `--scale-emoji` | `1.0` | Multiplier for emoji icon size. |
| `--scale-avatar` | `1.0` | Multiplier for user avatar icon size. |
| `--scale-vertical` | `1.0` | Multiplier for vertical line spacing between messages. |
| `--scale-side-padding` | `1.0` | Multiplier for left/right margin padding inside the canvas. |
| `--scale-section-height` | `1.0` | Multiplier for overall comment section vertical bounding box. |
| `--scale-word-space` | `1.0` | Spacing between individual words. |
| `--scale-emote-space` | `1.0` | Spacing between consecutive emotes. |
| `--scale-highlight-stroke` | `1.0` | Thickness of the subscription accent highlight line. |
| `--scale-highlight-indent` | `1.0` | Indentation margin for subscription accent highlight blocks. |

---

### Chat Moderation & Filtering

#### `--ignore-users`
- **Type**: `string` (Default: `""`)
- Comma-separated list of usernames to omit completely from the render (case-insensitive).
- Example: `--ignore-users "Nightbot,StreamElements,Moobot"`

#### `--ban-words`
- **Type**: `string` (Default: `""`)
- Comma-separated list of words or phrases to filter. Any message containing a banned word will be omitted (case-insensitive).
- Example: `--ban-words "free followers,buy viewers"`

#### `--highlight-users`
- **Type**: `string` (Default: `""`)
- Comma-separated list of usernames whose comments will be rendered with the `--highlight-user-color` background.
- Example: `--highlight-users "Broadcaster,VIPUser"`

---

### Events, Overlays & Extended Schema (`v2.0-extended`)

Supports the **VOD Automator Extended Chat & Broadcast Event Schema (`v2.0-extended`)** while maintaining 100% compatibility with standard TwitchDownloader `.json` files. Every extended feature can be individually configured or disabled.

#### Top Overlay Widgets (`StickyTop` | `ChatScroll` | `Off`)

Top overlay widgets can be rendered as sticky headers at the top of the video frame (`StickyTop`), injected as compact 1-line state-transition messages into the scrolling chat feed (`ChatScroll`), or disabled entirely (`Off`).
- **Coexistence & Priority Rule**: Multiple `StickyTop` widgets can coexist stacked at the top of the canvas if their combined height is **$\le 25\%$ of `--chat-height`**. If they exceed 25% of the frame height, higher-priority widgets are shown first in this exact order:
  1. **Open (`ACTIVE`) or Resolved (`RESOLVED` / `CANCELED`) Prediction**
  2. **Poll (`ACTIVE` or `COMPLETED` / `TERMINATED`)**
  3. **Pinned Chat (`pin-message` / `update-message`)**
  4. **Closed / Pending (`LOCKED`) Prediction**
  5. **Hype Train**
- **Linger Duration**: Resolved predictions and completed polls remain visible in the sticky overlay for **15 seconds** (highlighting the winning outcome) before automatically dismissing.

##### `--prediction-mode`
- **Type**: `OverlayWidgetMode` (Default: `StickyTop`)
- Controls how Twitch Predictions (`events[]` with `type == "prediction"`) are displayed. Valid values: `StickyTop`, `ChatScroll`, `Off`. When a prediction with more than 2 outcomes locks (`LOCKED`), `StickyTop` mode automatically compacts its outcomes into a space-saving 2-column grid (preserving original outcome order) so tall multi-option predictions stay concise.

##### `--poll-mode`
- **Type**: `OverlayWidgetMode` (Default: `StickyTop`)
- Controls how Twitch Polls (`events[]` with `type == "poll"`) are displayed. Valid values: `StickyTop`, `ChatScroll`, `Off`. In `StickyTop` mode, each poll choice is stacked vertically on its own full-width progress bar row so option titles and percentages remain completely readable.

##### `--pinned-chat-mode`
- **Type**: `OverlayWidgetMode` (Default: `StickyTop`)
- Controls how moderator Pinned Chat messages (`events[]` with `type == "pinned_chat"`) are displayed. Valid values: `StickyTop`, `ChatScroll`, `Off`.

##### `--hype-train-mode`
- **Type**: `OverlayWidgetMode` (Default: `ChatScroll`)
- Controls how Hype Train events (`events[]` with `type == "hype_train"`) are displayed. Valid values: `StickyTop`, `ChatScroll`, `Off`.

#### Dynamic Moderation & Roomstate Notices

##### `--moderation-mode`
- **Type**: `ModerationDisplayMode` (Default: `Strikethrough`)
- Controls how messages targeted by `clearchat` (ban/timeout) or `clearmsg` (single message deletion) events are rendered:
  - `Strikethrough` (**Default**): Renders the message normally when originally sent, then dynamically dims (~45% opacity) and draws a horizontal strikethrough across the message at the exact `content_offset_seconds` when the moderation action occurred.
  - `ReplaceDeleted`: Renders the message normally when sent, then dynamically replaces its body with `<message deleted>` at the moderation event's timestamp.
  - `Hide`: Omits moderated messages from the render entirely.
  - `Off`: Ignores moderation dimming/deletion and leaves messages untouched.

##### `--moderation-notices`
- **Type**: `bool` (Default: `true`)
- Inserts a compact 1-line gray notice into the chat scroll when a moderation event occurs (e.g., `"toxicuser was timed out for 600s."`, `"toxicuser was permanently banned."`, `"A message from chattername was deleted."`).

##### `--clear-all`
- **Type**: `bool` (Default: `false`)
- When enabled, a `clearchat` event with `action == "clear_all"` applies `--moderation-mode` to all messages sent at or before that timestamp and logs `"Chat was cleared by a moderator."` if `--moderation-notices` is enabled.

##### `--roomstate-notices`
- **Type**: `bool` (Default: `true`)
- Inserts compact 1-line gray notices into the chat scroll when roomstate modes change (`emote_only`, `subs_only`, `slow_seconds`, `followers_only_minutes`, `r9k`). The initial channel-join `ROOMSTATE` baseline snapshot (at stream or segment start) and partial-packet default flags are automatically suppressed so only genuine mid-stream mode changes appear.

#### Enriched Chat Message Features

All accented message types share a unified left accent bar thickness (`AccentStrokeWidth`), consistent text indentation (`AccentIndentWidth`), and subtle `28`-alpha (~11% opacity) row background tints:
- **Subscriptions, Gift Subs, Watch Streaks, Raids & `PRIMARY` Announcements**: Twitch Purple (`#7B2CF2` / `#9146FF`) bar + 11% tint.
- **Channel Point Highlighted Messages (`channel-points-highlighted`)**: Sage Gray-Green (`#6B9E82`) bar + 11% tint.
- **First-Time Chatter (`first_msg`)**: Gold (`#FFB800`) bar + 11% tint.
- **Returning Chatter (`returning_chatter`)**: Sky Blue (`#00C8FF`) bar + 11% tint.
- **Moderator `/announce` Banners**: `BLUE` (`#0099FF`), `GREEN` (`#00DB84`), `ORANGE` (`#FFB31A`), `PURPLE` (`#9146FF`), or `PRIMARY` (`#7B2CF2`) bar + 11% tint.

##### `--replies`
- **Type**: `bool` (Default: `true`)
- Renders a compact, single-line truncated reply header with a vector reply turn-arrow (`↱ @ParentDisplayName: parent message...`) directly above the username of threaded reply comments (`event_data.reply`), indented cleanly past any left accent bar.

##### `--first-chatter`
- **Type**: `bool` (Default: `true`)
- Highlights messages from first-time chatters (`first_msg == true`, gold `#FFB800` accent) and returning chatters (sky blue `#00C8FF` accent) with a full-thickness left accent bar and 11% row tint (`0px` extra vertical height).

##### `--announcements`
- **Type**: `bool` (Default: `true`)
- Renders moderator `/announce` notices (`event_type == "announcement"`) with their corresponding Twitch accent bar (`BLUE`, `GREEN`, `ORANGE`, `PURPLE`, or `PRIMARY`).

##### `--raids`
- **Type**: `bool` (Default: `true`)
- Renders incoming raid notifications (`event_type == "raid"` or `events[]` with `type == "raid"`) as accented system rows in the chat scroll.

##### `--channel-points`
- **Type**: `bool` (Default: `true`)
- Renders channel point custom reward redemptions (`channel_points_custom_reward_redemption` or `custom-reward-id`) with a compact reward title header and custom `reward_background_color` tint, and renders `"Highlight My Message"` redemptions with a sage gray-green (`#6B9E82`) left accent bar and 11% tint.

##### `--hype-chat`
- **Type**: `bool` (Default: `true`)
- Renders paid Hype Chat messages (`event_data.hype_chat`) with a tier-colored left accent bar, inline currency pill (`$5.00`, `¥500`, etc.), and 11% row tint (`0px` extra vertical height).

##### `--power-ups`
- **Type**: `bool` (Default: `true`)
- Renders Bits Power-Up effects (`event_data.power_up`), including scaling the target emote in `"gigantified-emote-message"` comments to `2.0x` size across multiple vertical sections while keeping normal emotes inline.

##### `--shared-chat-badge`
- **Type**: `bool` (Default: `true`)
- Renders a small inline Shared Chat badge (`⇄`) next to the user's badges when a message originates from a partner channel during a Twitch Shared Chat session (`0px` extra vertical height).

---

### FFmpeg & Video Encoding Arguments

#### `--input-args`
- **Type**: `string`
- Arguments passed to FFmpeg before `-i -`.
- Default: `-framerate {fps} -f rawvideo -analyzeduration {max_int} -probesize {max_int} -pix_fmt {pix_fmt} -video_size {width}x{height} -i -`
- Supported template tokens: `{fps}`, `{max_int}`, `{pix_fmt}`, `{width}`, `{height}`.
- **Automatic Planar YUV & NUT VFR Negotiation**: When standard `-f rawvideo ... -i -` input args are used without custom user `-vf` / `-filter_complex` filters, `FfmpegPipelineBuilder` automatically negotiates `yuva420p` or `yuv420p` for `{pix_fmt}` and upgrades the pipe to timestamped `-f nut` with fast stream probing (`-analyzeduration 1 -probesize 4096`) so stationary ticks require zero duplicate pipe writes. By default (`--vfr false`), FFmpeg expands timestamps to constant framerate via `-vf fps={fps}`; when `--vfr` is enabled, `fps={fps}` is omitted and `-fps_mode passthrough` emits VFR frames directly. Passing custom video filters seamlessly falls back to standard CFR `rawvideo`.

#### `--output-args`
- **Type**: `string`
- Arguments passed to FFmpeg after the input stream to configure video encoding.
- Default: `-c:v libx264 -preset veryfast -crf 18 -pix_fmt yuv420p "{save_path}"`
- Supported template tokens: `{fps}`, `{width}`, `{height}`, `{max_int}`, `{save_path}`.
- **Automatic VP9 Tuning**: Unless `-deadline best`/`good` is explicitly specified, `FfmpegPipelineBuilder` optimizes `libvpx-vp9` output flags with `-deadline realtime -cpu-used 8 -row-mt 1 -lag-in-frames 0 -static-thresh 1000 -aq-mode 3 -undershoot-pct 100`, per-worker `-threads`, width-aware `-tile-columns 0/1/2 -tile-rows 1` (`0` for `<512px`, `1` for `<1024px`, `2` for `1024px+`), and `-g <clamp(fps*8, 120, 600)>` (or `-g 120` when `--vfr` is enabled). When `yuva420p` alpha is requested, `-auto-alt-ref 0` is always applied (including `-deadline best`/`good` modes) to prevent VP9 alt-ref alpha corruption.

---

### System & Temporary Paths

#### `--ffmpeg-path`
- **Type**: `string` (Default: auto-detected from PATH or working directory)
- Explicit file path to a standalone `ffmpeg` executable.

#### `--temp-path`
- **Type**: `string` (Default: system temporary directory)
- Path to temporary folder used for caching downloaded emotes, badges, and GIF files.

---

## Mode: `chatpreview`

Generates a fast static image preview or short video preview clip using the exact same rendering engine, layout, overlays, and encoding arguments as `chatrender`. For the full upstream automation contract and TypeScript parser snippet, see [`../docs/CLI_CHAT_PREVIEW_SPEC.md`](../docs/CLI_CHAT_PREVIEW_SPEC.md).

- **100% Shared Flag Compatibility**: Accepts every rendering, styling, font, emote, overlay, trim (`-b`/`-e`), FFmpeg, and `--ipc-control` flag from `chatrender`.
- **Optional `-i` / `--input`**:
  - When `-i <chat.json>` is provided, slices only the preview window plus ~200 preceding backfill messages and active sticky overlays for fast ~1–2s asset loading even on 10-hour VODs.
  - When `-i` is omitted, renders the built-in self-contained **Sample Chat** (~48s with synthetic badges, emotes, replies, subs, highlights, moderation, and overlays; zero network requests).
- **No FFmpeg Needed for Static Images**: Static image previews (`.png`, `.webp`, `.jpg`, `.jpeg`) render directly via SkiaSharp without invoking FFmpeg. Video previews encode via single-worker FFmpeg (`-j 1` internally).

### Preview-Specific Options

| Option | Default | Description |
| :--- | :--- | :--- |
| `-i`, `--input <path>` | *(optional)* | Path to `.json` / `.json.gz` chat file. Omit to render the built-in Sample Chat. |
| `-o`, `--output <path>` | *(required)* | Output image (`.png`, `.webp`, `.jpg`) or video (`.webm`, `.mp4`, `.mkv`, `.mov`) file path. |
| `--type <mode>` | `auto` | Preview output type: `auto` (infers image from `.png`/`.webp`/`.jpg`/`.jpeg`, otherwise `video`), `image`, or `video`. *(Do not use `-m`/`--mode`, which is reserved for legacy CLI verb syntax.)* |
| `--at <position>` | `25%` | Position within the effective output render range (respecting `-b`/`-e`): percentage (`25%`, `62.5%`), exact timestamp (`450s`, `12m30s`, `00:12:30`, `500ms`), or `auto` (scans for an active, visually representative chat moment). |
| `--duration <duration>` | `5s` | Duration of video preview clips (e.g., `5s`, `3500ms`, `0:05`). Clamped to remaining render length; ignored for static images. |
| `--raw-alpha` | `false` | For static image previews with transparent settings (`BackgroundColor.Alpha < 255` or alternating background alpha `< 255`), preserves raw alpha pixels instead of compositing the dark alpha preview checkerboard (`#1E1E22` / `#2A2A30`). |
| `--image-quality <int>` | `95` | Encoding quality (`1`–`100`) for JPEG or WebP static image previews. |

### Machine-Parseable Stdout Metadata (`[PREVIEW]`)
Whenever `Status` logging is active (unless `--log-level None` is set), `chatpreview` flushes one structured line to `stdout` upon completion:
```text
[PREVIEW] type=video start=1500.000 end=1505.000 duration=5.000 percent=25.00 total=6000.000 alpha=true checkerboard=false source=file
```
Upstream programs can read `start=` and `end=` to sync VOD preview frames or clips to the exact instant rendered (especially when using `--at auto` or `-b`/`-e` bounds).

---

## Mode: `ffmpeg`

Manage standalone FFmpeg executables without needing manual installations.

#### `-d` / `--download`
- **Type**: `bool` (Default: `false`)
- Downloads a modern, hardware-capable portable FFmpeg release binary matching your operating system and architecture directly into the working directory (`gyan.dev` essentials on Windows x64, BtbN GPL builds on Windows ARM64 and Linux, `martin-riedl.de` builds on macOS, with automatic fallback).

```cmd
ChatRenderCLI.exe ffmpeg -d
```

---

## Mode: `cache`

Manage the local asset cache containing downloaded emotes, badges, avatars, and resolved Giphy titles.

#### `-c` / `--clear`
- Prompts for confirmation and deletes all cached assets in the temporary directory.

#### `--force-clear`
- Deletes all cached assets immediately without prompting for confirmation.

```cmd
ChatRenderCLI.exe cache -c
ChatRenderCLI.exe cache --force-clear
```

---

## Video Production Guides

### 1. Transparent WebM VP9 Alpha (Filmora, Premiere, DaVinci, OBS)
To render a chat overlay with true alpha transparency for seamless compositing onto your video track:

```cmd
ChatRenderCLI.exe -i chat.json -o chat.webm -w 420 -h 1080 --framerate 60 --background-color "#00000000" --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
```

#### Why This Is Fast:
- **Planar `yuva420p` + `-f nut` VFR Pipe**: ChatRenderCLI automatically detects `-pix_fmt yuva420p`, converts frames in C# via `Avx2` `8x2` SIMD, and streams each unique frame once with exact PTS over `-f nut` (`-analyzeduration 1 -probesize 4096`), cutting pipe bandwidth and eliminating redundant stationary-frame writes.
- **Multi-Background Planar YUV Emote Blitting**: Animated emotes are pre-baked into `EmoteSurfaceCache` planes per row background and blitted directly into the YUV canvas on animation ticks without touching BGRA.
- **Zero Redundant Swscale & Safe Alpha**: FFmpeg receives native `yuva420p` frames without executing CPU-heavy `swscale` filters on every tick, and `-auto-alt-ref 0` is enforced automatically to keep WebM alpha side-data intact across all deadlines.
- **Dynamic GOP Scaling & Opt-In `--vfr`**: In default CFR mode, ChatRenderCLI sets `-g` to `clamp(framerate * 8, 120, 600)` (e.g. `-g 480` at 60 FPS) for fast timeline scrubbing in Wondershare Filmora 15, Premiere Pro, and DaVinci Resolve. For direct FFmpeg downstream compositing, passing `--vfr` switches to `-fps_mode passthrough` with `-g 120` and explicit per-segment `duration` directives in `-f concat -c copy`, encoding only unique chat/emote frames.
- **Width-Aware Tile Columns & Parallel Segments (`-j`)**: Automatically configures `-row-mt 1`, `-cpu-used 8`, and `-tile-columns 0` on narrow `<512px` chat panels while partitioning dense chat bursts across parallel FFmpeg workers (`-j` / `--jobs`) to saturate all CPU cores.

---

### 2. Apple ProRes 4444 Transparent MOV
For editing on macOS or workflows requiring lossless intra-frame compression with alpha:

```bash
ChatRenderCLI -i chat.json -o chat.mov -w 420 -h 1080 --framerate 60 --background-color "#00000000" --output-args "-c:v prores_ks -profile:v 4 -pix_fmt yuva444p10le \"{save_path}\""
```

---

### 3. Dual-Stream Alpha Masking (`--generate-mask`)
If your video editing suite does not support WebM VP9 or ProRes alpha channels, use standard H.264 with `--generate-mask`:

```cmd
ChatRenderCLI.exe -i chat.json -o chat.mp4 -w 400 -h 1000 --generate-mask
```

This outputs two synchronized files:
1. `chat.mp4`: The chat video with solid background.
2. `chat_mask.mp4`: High-contrast grayscale mask video (white = text/emotes, black = background).

In your video editor, place `chat.mp4` on track 2, `chat_mask.mp4` on track 3, and set the composite track matte mode to **Luma Matte**.

---

### 4. High Frame Rate (60 & 120 FPS) & Parallel Timeline Partitioning
Doubling framerate from 30 FPS to 60 FPS doubles tick counts, but **does not** double chat updates. ChatRenderCLI uses several specialized optimizations:

1. **O(1) Next-Transition Short-Circuiting & NUT VFR Coalescing**: ChatRenderCLI tracks `AnimNextChangeTickMs` across active animated emotes. When no emote changes frame on the current tick, composition is bypassed in `< 0.001 ms` and `NutPipeMuxer` advances the frame timestamp without re-sending pixel bytes over the pipe.
2. **Multi-Background Planar YUV Emote Blitting**: On ticks where an animated emote advances, its pre-composited `EmoteSurfaceCache` planes for that row's background color are copied directly into the Y, U, V, and A planes of the frame buffer.
3. **Cost-Weighted Parallel Timeline Partitioning (`-j` / `--jobs`)**: Multi-segment renders weight chat and active-emote density across concurrent workers and independent FFmpeg processes, then losslessly concatenate via `ffmpeg -f concat -c copy`.

---

### 5. Embedded Giphy GIFs & Memory Management
When chat contains Giphy GIFs, ChatRenderCLI handles them with zero extra user intervention:
- Giphy titles are resolved concurrently (8 at a time) and cached in `giphy/resolved.json.gz`.
- When rendering huge 8-hour archives with hundreds of unique GIFs, `--image-cache-mb 256` prevents out-of-memory errors by retaining active visible GIFs and automatically evicting old off-screen frames from RAM.

---

## Example Commands

#### Standard High-Quality MP4
```cmd
ChatRenderCLI.exe -i chat.json -o chat.mp4 -w 420 -h 1080 --framerate 60 --update-rate 0.2
```

#### Transparent WebM with Outlines & 4 Parallel Jobs
```cmd
ChatRenderCLI.exe -i chat.json -o chat.webm -w 400 -h 1080 --framerate 60 -j 4 --background-color "#00000000" --outline --outline-size 3 --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\""
```

#### Clean Dark Mode with Alternating Rows
```cmd
ChatRenderCLI.exe -i chat.json -o chat.mp4 -w 450 -h 900 --background-color "#0E0E10" --alt-background-color "#18181B" --alternate-backgrounds --font "Inter" --font-size 14
```

#### Moderated Chat (Hiding Bots, Stream Elements, and Moderator Badges)
```cmd
ChatRenderCLI.exe -i chat.json -o chat.mp4 --ignore-users "StreamElements,Nightbot,Moobot" --badge-filter 4
```

#### Segment Render (Render 15 Minutes Only)
```cmd
ChatRenderCLI.exe -i chat.json -o highlight_chat.mp4 -b 00:15:00 -e 00:30:00
```

#### Fully Offline Render from Archived JSON
```cmd
ChatRenderCLI.exe -i archived_chat.json.gz -o chat.mp4 --offline
```

#### Static PNG Preview at Default 25% (Dark Alpha Checkerboard, No FFmpeg Needed)
```cmd
ChatRenderCLI.exe chatpreview -i chat.json -o preview.png -w 640 -h 1008 --background-color "#33000000" --font Inter --font-size 24 --outline --collision Overwrite
```

#### Raw-Alpha PNG Preview at Exact Timestamp (For Compositing Over a VOD Frame)
```cmd
ChatRenderCLI.exe chatpreview -i chat.json -o preview_raw.png --at 01:14:22 --raw-alpha -w 640 -h 1008 --background-color "#33000000" --font Inter --font-size 24 --collision Overwrite
```

#### 5-Second Transparent WebM Preview at Auto-Detected Active Moment
```cmd
ChatRenderCLI.exe chatpreview -i chat.json -o preview_5s.webm --at auto --duration 5s -w 640 -h 1008 --framerate 60 --background-color "#33000000" --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\"" --collision Overwrite
```

#### Theme Preview Without a Chat JSON (Built-In Sample Chat)
```cmd
ChatRenderCLI.exe chatpreview -o sample_theme.png -w 480 -h 720 --background-color "#33000000" --font Inter --font-size 20 --highlight-users "my_channel" --collision Overwrite
```

---

## Technical Reference

### Time Duration Syntax
Trimming arguments (`-b` / `--beginning` and `-e` / `--ending`) accept:
- **Seconds**: `45` or `45s`
- **Milliseconds**: `500ms`
- **Minutes**: `10m`
- **Hours**: `2h`
- **Timestamp Strings**: `mm:ss` (e.g., `04:30`) or `hh:mm:ss` (e.g., `01:15:30.500`)

### Color Hex Formats
Color arguments (`--background-color`, `--alt-background-color`, `--highlight-user-color`, `--message-color`) accept:
- 6-digit RGB: `#RRGGBB` (e.g., `#111111`, `#FFFFFF`)
- 8-digit ARGB: `#AARRGGBB` (e.g., `#00000000` for 100% transparent, `#80000000` for 50% semi-transparent black)

### Badge Filter Bitmask
To hide multiple badge categories, sum their corresponding integer values and pass the result to `--badge-filter`:

| Category | Value |
| :--- | :--- |
| Other | `1` |
| Broadcaster | `2` |
| Moderator | `4` |
| VIP | `8` |
| Subscriber | `16` |
| Predictions | `32` |
| NoAudio / NoVideo | `64` |
| Prime Gaming | `128` |

*Example*: To filter Broadcaster (`2`) and Moderator (`4`), pass `--badge-filter 6`.

### Log Level Flags
Combine flags with commas:
`--log-level Status,Info,Warning,Error`
Valid flags: `None`, `Status`, `Verbose`, `Info`, `Warning`, `Error`, `Ffmpeg`.

### File Collision Modes
`--collision Overwrite` | `--collision Exit` | `--collision Rename` | `--collision Prompt`