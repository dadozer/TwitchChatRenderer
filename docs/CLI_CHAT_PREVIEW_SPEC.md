# ChatRenderCLI — `chatpreview` Integration Specification

A concise contract for upstream automation tools (such as **VOD Automator**) integrating static image previews and short (~5-second) video previews via `ChatRenderCLI`.

---

## 1. Backward-Compatible Feature Detection

Before invoking `chatpreview`, upstream programs should run a one-time probe on the configured `ChatRenderCLI` executable and cache the result:

```text
ChatRenderCLI.exe --help
```

Check whether `chatpreview` appears in the verb list (or run `ChatRenderCLI.exe help chatpreview` and check exit code `0`). Older builds without `chatpreview` will not list the verb.

---

## 2. Command Syntax & Drop-In Flag Compatibility

`chatpreview` accepts **every styling, layout, font, emote, overlay, trim (`-b` / `-e`), FFmpeg, and IPC flag** accepted by `chatrender`. To generate a preview matching a full render, swap the verb from `chatrender` to `chatpreview`, point `-o` to your preview output file, and optionally add preview-specific flags.

```text
ChatRenderCLI.exe chatpreview [-i <chat.json>] -o <output_file> [preview flags] [chatrender flags...]
```

- **`-i` / `--input` is optional on `chatpreview`**:
  - When `-i <chat.json>` is provided, `chatpreview` slices only the target window plus preceding scrollback backfill (~200 messages) and active sticky overlays (Predictions, Polls, Pinned Chat, Hype Train), keeping asset fetching fast (~1–2s) even on 10-hour VOD JSONs.
  - When `-i` is **omitted**, `chatpreview` renders using the built-in self-contained **Sample Chat** dataset (~48s with embedded synthetic badges, emotes, replies, subs, highlights, moderation, and sticky overlays, zero network requests). Ideal for theme/style previews before a VOD JSON is available.
- **FFmpeg requirement**:
  - **Static image previews** (`.png`, `.webp`, `.jpg`, `.jpeg`) do **not** require FFmpeg at all.
  - **Video previews** (`.webm`, `.mp4`, `.mkv`, `.mov`) encode via single-worker FFmpeg (`-j 1` internally) using the configured `--input-args` and `--output-args` (and `--ffmpeg-path` if specified).

---

## 3. Preview-Specific CLI Flags

| Flag | Default | Accepted Values | Notes |
| --- | --- | --- | --- |
| `--type` | `auto` | `auto`, `image`, `video` | `auto` infers from `-o` extension: `.png`, `.webp`, `.jpg`, `.jpeg` → `image`; `.webm`, `.mp4`, `.mkv`, `.mov`, `.avi` → `video` (fallback: `video`). Avoid `-m`/`--mode`, which is reserved for legacy CLI syntax. |
| `--at` | `25%` | `<N>%`, timestamp, or `auto` | Position within the **effective output render range** (after applying `-b` / `-e`). Percentages (`25%`, `62.5%`) and timestamps (`450s`, `12m30s`, `1h05m10s`, `00:12:30`, `12:30`, `500ms`) always render at the **exact** requested timestamp for predictable 1:1 VOD sync. `auto` scans the timeline to pick an active, representative chat moment. |
| `--duration` | `5s` | Duration (`5s`, `3500ms`, `0:05`, `5`) | Length of video preview clip. Clamped to the remaining output render range. Ignored for static images. |
| `--raw-alpha` | `false` | Boolean switch | Only affects static image previews when settings use transparency (`BackgroundColor.Alpha < 255` or alternating row alpha `< 255`). By default (`false`), transparent static images are composited over a dark neutral checkerboard (`#1E1E22` / `#2A2A30`) so semi-transparent tinting and outlines are clearly visible. Pass `--raw-alpha` to preserve raw transparent PNG/WebP pixels for compositing over a VOD frame in your own UI. |
| `--image-quality` | `95` | `1`–`100` | Encoder quality for `.jpg`/`.jpeg` or `.webp` static images. |

### Alpha Transparency & Checkerboard Behavior Summary

| Render Settings | Output Type | `--raw-alpha` | Result |
| --- | --- | --- | --- |
| Opaque (`#111111`) | `image` | any | Opaque image (no checkerboard) |
| Transparent (`#33000000`, `#00000000`) | `image` | `false` (default) | Dark checkerboard composited behind transparent chat |
| Transparent (`#33000000`, `#00000000`) | `image` | `true` | Raw alpha channel preserved (ideal for compositing on top of a VOD screenshot) |
| Transparent (`#33000000`) | `video` | n/a | Native video alpha per `--output-args` (e.g., `libvpx-vp9` + `yuva420p` WebM) |

---

## 4. Machine-Parseable Stdout Metadata (`[PREVIEW]`)

Whenever `Status` logging is active (including `--log-level Status,Warning,Error`, and unless `--log-level None` is set), `chatpreview` flushes a single structured metadata line to **stdout** upon completion:

```text
[PREVIEW] type=video start=1500.000 end=1505.000 duration=5.000 percent=25.00 total=6000.000 alpha=true checkerboard=false source=file
```

### Field Reference

| Key | Type | Meaning |
| --- | --- | --- |
| `type` | `image` \| `video` | Resolved output type written to `-o`. |
| `start` | float (seconds, invariant `.`) | Exact VOD-relative start timestamp rendered (use this to seek your VOD preview frame/clip to the exact matching instant—especially useful with `--at auto` or `-b`/`-e` bounds). |
| `end` | float (seconds) | Exact end timestamp rendered (`start == end` for static images). |
| `duration` | float (seconds) | Actual preview clip duration (`0.000` for static images). |
| `percent` | float (`0.00`–`100.00`) | Resolved percentage within the effective output render span. |
| `total` | float (seconds) | Total effective output render length (`effectiveEnd - effectiveStart`). |
| `alpha` | `true` \| `false` | Whether the render settings use alpha transparency. |
| `checkerboard` | `true` \| `false` | Whether the dark alpha checkerboard was composited into the output image. |
| `source` | `file` \| `dummy` | Whether a JSON input file or the built-in sample chat was rendered. |

### Example Parser (TypeScript / JavaScript)

```ts
export interface ChatPreviewMetadata {
  type: 'image' | 'video';
  start: number;
  end: number;
  duration: number;
  percent: number;
  total: number;
  alpha: boolean;
  checkerboard: boolean;
  source: 'file' | 'dummy';
}

export function parsePreviewLine(line: string): ChatPreviewMetadata | null {
  if (!line.startsWith('[PREVIEW] ')) return null;
  const map: Record<string, string> = {};
  for (const token of line.slice('[PREVIEW] '.length).trim().split(/\s+/)) {
    const eq = token.indexOf('=');
    if (eq > 0) map[token.slice(0, eq)] = token.slice(eq + 1);
  }
  return {
    type: map.type === 'image' ? 'image' : 'video',
    start: Number(map.start),
    end: Number(map.end),
    duration: Number(map.duration),
    percent: Number(map.percent),
    total: Number(map.total),
    alpha: map.alpha === 'true',
    checkerboard: map.checkerboard === 'true',
    source: map.source === 'dummy' ? 'dummy' : 'file',
  };
}
```

---

## 5. Practical Examples

### A. Static PNG Preview at Default 25% (with Dark Alpha Checkerboard)

```bash
ChatRenderCLI.exe chatpreview \
  -i chat.json \
  -o preview.png \
  --chat-width 640 --chat-height 1008 \
  --background-color "#33000000" --message-color "#ffffff" \
  --font Inter --font-size 24 --outline --outline-size 4 \
  --collision Overwrite --log-level Status,Warning,Error
```

### B. Raw-Alpha Static PNG for Compositing Over a Live VOD Frame

```bash
ChatRenderCLI.exe chatpreview \
  -i chat.json \
  -o preview_overlay.png \
  --at 01:14:22 \
  --raw-alpha \
  --chat-width 640 --chat-height 1008 \
  --background-color "#33000000" --font Inter --font-size 24 \
  --collision Overwrite --log-level Status,Warning,Error
```

### C. 5-Second Transparent WebM Video Preview (VP9 Alpha) at 25% of `-e` Render Length

```bash
ChatRenderCLI.exe chatpreview \
  -i chat.json \
  -o preview_5s.webm \
  -e 9266.384s \
  --at 25% --duration 5s \
  --chat-width 640 --chat-height 1008 \
  --background-color "#33000000" --message-color "#ffffff" \
  --font Inter --font-size 24 --framerate 60 \
  --output-args "-c:v libvpx-vp9 -crf 18 -b:v 0 -pix_fmt yuva420p \"{save_path}\"" \
  --ffmpeg-path ffmpeg.exe \
  --collision Overwrite --log-level Status,Warning,Error
```

### D. Auto-Selected Active Chat Moment (Sync VOD Preview to Reported `start=`)

```bash
ChatRenderCLI.exe chatpreview \
  -i chat.json \
  -o preview_auto.webm \
  --at auto --duration 5s \
  --collision Overwrite --log-level Status,Warning,Error
```

Read `[PREVIEW] ... start=2814.500 end=2819.500 ...` from stdout, then extract the matching 5-second VOD segment from `2814.500s` for side-by-side or composited preview.

### E. Theme / Preset Preview Without Any Chat JSON (Built-In Sample Chat)

```bash
ChatRenderCLI.exe chatpreview \
  -o theme_preview.png \
  --chat-width 480 --chat-height 720 \
  --background-color "#33000000" --font Inter --font-size 22 \
  --highlight-users "my_channel" --highlight-user-color "#C8FF0059" \
  --collision Overwrite --log-level Status,Warning,Error
```

---

## 6. Cancellation & Exit Codes

- `0`: Preview succeeded and output file is flushed to disk.
- `1`: Argument validation error, missing FFmpeg (video mode), or render failure (details printed to stderr / log).
- `130`: Clean cancellation via Ctrl+C (`SIGINT`) or `--ipc-control` (`CANCEL` on stdin); any partial output file is cleaned up automatically.
