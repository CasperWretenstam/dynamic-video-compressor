# Dvc.Core

The compression engine shared by the apps (`Dvc.Api` and `Dvc.Desktop`). See the root `CLAUDE.md` for the repo as a whole: commands, git workflow and shared conventions. Paths below are relative to `src/Dvc.Core/`.

## What this is

A plain class library holding the lookup tables (`Dvc.Core.Definitions`) and probing, planning and encoding (`Dvc.Core.Compression`). It has no ASP.NET, EF Core or configuration references and knows nothing of jobs: its only packages are FFMpegCore and `Microsoft.Extensions.Logging.Abstractions`, and every setting reaches it already resolved, in a `CompressionRequest`. The API's `JobProcessingWorker` builds that request from a job and its config; the desktop app will build it from the user's choices.

## Compression

`Compression/` runs in three steps, split so every decision is testable without ffmpeg:

- `VideoCompressionService.ProbeAsync` — `FFProbe.AnalyseAsync` into a `SourceInfo`: duration, dimensions (rotation-corrected via `DisplayDimensions`, since phones store portrait video as rotated landscape frames), framerate, audio presence and bitrate, and the source video bitrate (the stream's own, else the container's total minus the audio it'll be encoded at).
- `CompressionPlanner` — pure. `PlanOutput` resolves the output dimensions, fps, audio bitrate and preset (`OutputSettings`; see "Parameter philosophy" below). `PlanEncode` picks the `EncodeMode` — `ConstantQualityEncode` (CRF, the tier it came from or null when set directly, and maxrate or null for none) or `TargetSizeEncode` (bitrate, capped at the source's, plus that cap's warning) — and throws `CompressionFailedException` for a CRF out of range or a target size it can't encode (unknown duration, no room for video), or for a start and end time that don't fit the source. Two steps so the caller has the output even when the second throws. `PlanEncode` returns a `CompressionPlan` (input path, source, trim, output, mode, warnings).
- `VideoCompressionService.EncodeAsync` — runs the plan, returning a `CompressionResult` (warnings, output size, and for a file-size encode the video bitrate it finally used, after any corrective re-encodes). The preset is passed as `-preset`; `-r` only when `OutputSettings.ForceFps` is set, so variable-framerate sources keep their own timing otherwise. Every run is forced to 8-bit 4:2:0 (`-pix_fmt yuv420p`), since otherwise ffmpeg keeps the source's pixel format whenever libx264 can encode it. A 10-bit, 4:2:2, 4:4:4 or RGB source (an iPhone's HDR video, ProRes, a screen recording) would then give a High 10, High 4:2:2 or High 4:4:4 stream, which browsers, phones and Windows' own players can't decode. HDR isn't tone mapped: an HDR source comes out 8-bit with its colour tags (BT.2020, HLG or PQ) kept, so it looks right only in players that read them. A libx264 + AAC encode in one of two modes depending on what drives the compression (see "Target size, quality tier or CRF" below):
  - **`QualityPreference` or `Crf` → CRF.** A single constant-quality pass. A tier encodes at its CRF (`QualityPreferenceDefinitions.ResolveCrf`), with a VBV `-maxrate`/`-bufsize` ceiling from `VideoEncodingCalculator.CrfMaxRateBps` that only bounds the worst case on unusually complex content. A CRF set directly is encoded exactly as given, with no ceiling. No bitrate clamping, no size correction, no two-pass — there's no requested bitrate or size to hit, and output size is deliberately content-dependent.
  - **`TargetSizeBytes` → ABR.** Everything below applies to this mode only. Two-pass (pass 1 analysis-only to a null muxer, pass 2 does the real encode against the same passlog) vs one-pass (single ABR encode) is controlled by `CompressionRequest.TwoPass`, which the API fills from its `Encoding:TwoPass` config setting (default `true`) — an operator-level tradeoff, not a per-compression option, since it trades encode time (two-pass measured roughly 1.7-1.8x slower on test clips) for the encoder having a full-clip complexity profile up front rather than only a running average. VBV constraints (`-maxrate`/`-bufsize`, derived from the target bitrate) apply to both modes and bound how far the encoder can drift from the target within a buffer window. Neither pass mode can guarantee an exact output size up front, so an overshoot triggers a corrective re-encode at a reduced bitrate (`VideoEncodingCalculator.CorrectedBitrateBps`, bounded at 2 corrective attempts, 3 encodes total) rather than being reported after the fact — a caller relying on a hard size cap (e.g. a platform upload limit) should never get back an oversized file. A warning (`CompressionResult.Warnings`) is returned only once the encode actually succeeds, noting that correction was needed; if every attempt still overshoots, or a correction would need a video bitrate below 1kbps (the encoder can't get small enough at that resolution/fps), the encode fails outright with a `CompressionFailedException` instead. A target too small to leave any video budget after audio fails the same way, in `PlanEncode`, before encoding. The two-pass passlog is named with a fresh GUID per encode, so concurrent encodes never share one. The 1kbps minimum isn't a quality floor: ffmpeg takes the bitrate in whole kbps, and `-b:v 0k` makes libx264 silently fall back to constant-quality mode, ignoring the size target entirely.

**Trimming.** `CompressionRequest.StartSeconds` and `EndSeconds` (either can be null) compress only part of a video. Times are seconds from the start of the file, as ffmpeg counts them: a player that reports the file's own timestamps has to subtract the container's start time (`format.start_time`), which isn't 0 in every file. The planner turns them into a `TrimRange` on the plan, or null for the whole video, and everything that needs a length uses `CompressionPlan.DurationSeconds`, the trimmed one, rather than the source's: the file-size bitrate, its size corrections, progress and the desktop app's size estimate.

- **Exact frames.** The output starts at the first frame at or after the start and ends before the end, not on keyframes, since everything is re-encoded. ffmpeg's fast seek (`-ss` before the input) isn't reliable alone: measured on 13 clips covering every accepted extension, it landed on the wrong frame at 2 of 52 points, once 5 seconds off. So `TrimRange` seeks a second short of the start (`SeekMarginSeconds`) and drops the rest while decoding (`-ss` after the input), which was right at every point. Both passes of a two-pass encode get the same arguments.
- **Bad ranges.** An end that isn't after the start, or a time outside the video, fails in `PlanEncode`. An end up to 0.1 s past the probed duration is accepted (`TrimEndToleranceSeconds`), since a player and ffprobe can disagree slightly on a video's length. A range with no frame in it can't be seen from the probe, and ffmpeg writes a file without video for it and exits normally, so `EncodeAsync` probes a trimmed output and fails if it has none. A two-pass encode fails earlier, when the first pass leaves no finished log.
- **Bitrate limits** stay the whole source's average (`SourceInfo.VideoBitrateBps`), as ffprobe reports nothing per part. A part busier than the rest of its video can be held to less than it had.

**Progress.** `EncodeAsync` takes an optional `IProgress<EncodeProgress>` (the API passes null). Each ffmpeg run reports its starting point straight away, then FFMpegCore's position updates (`NotifyOnProgress`, a few times a second, on a background thread), mapped by the pure `EncodeProgress.At`:

- `Fraction` is the position through the output's duration (the source's, or the trimmed part's), clamped to 0–1, and null when the duration is unknown (a constant-quality encode can run without one).
- A two-pass encode's runs share one range: the analysis run fills the first `FirstPassShare` (0.4, since two-pass takes roughly 1.7-1.8x a one-pass encode) and the output run the rest, so the bar never jumps back between passes. `Pass` says which run it is.
- A size-correction re-encode starts again from 0 with `Attempt` incremented. The number of attempts isn't known up front, so there's no honest whole-encode fraction across them; `Attempt` lets the app say why the bar restarted.

`Compression/VideoEncodingCalculator` holds the pure, side-effect-free bitrate/dimension/framerate math the planner uses, unit tested directly (no I/O). It works on pixel dimensions, never resolution labels, so it applies to any aspect ratio or (eventually) custom output size:

- `BitrateFromTargetSize` — converts a target file size in bytes + duration into a video bitrate, reserving room for audio and applying a safety buffer coefficient.
- `ResolveAudioBitrateBps` — the AAC bitrate for every encode: the source's own, capped at 192kbps (`MaxAudioBitrateBps`), or 128kbps when ffprobe can't report it. A source with no audio stream gets 0 — nothing reserved from a target size's budget, and the encode passes `-an`. The cap keeps a lossless/PCM source (~1.5Mbps) from carrying its rate over to AAC and, when aiming for a target size, eating most of the video budget. The same value is what `BitrateFromTargetSize` reserves for audio.
- `CapAtSourceBitrate` — target size only: caps the size-derived bitrate at the source's own bitrate when known (encoding above what the source carries can't recover detail it doesn't have), reporting whether it fired so a warning can say the output will come in under target. It's the only adjustment a target-size bitrate gets: there's deliberately no quality floor and no output-size ceiling, since an explicit target is encoded as given.
- `MaxVideoBitrateBps` — quality tier only: bitrate ceiling for given output dimensions + fps: 12 Mbps at 1080p30, scaled by `(pixels / 1080p pixels)^0.8 × (fps / 30)^0.6` (bitrate needs grow sub-linearly with both).
- `CorrectedBitrateBps` — target size only: the bitrate for a corrective re-encode, the previous one lowered by the overshoot spread over the duration, plus a 10% margin.
- `CrfMaxRateBps` — quality tier only (a CRF set directly has no ceiling): the VBV maxrate for a CRF encode — `MaxVideoBitrateBps`, capped at the source's own bitrate when known.
- `DisplayDimensions` — swaps stored width/height for a 90/270° rotation tag.
- `ResolveShortSide` / `ResolveFps` — an explicit request wins as-is (including upscaling/raising); otherwise the source's value, lowered to the default cap if it exceeds it. `ResolveFps` returns null for "keep source timing".
- `CalculateOutputDimensions` — source dimensions + target short side → output `(width, height)`, preserving aspect ratio and orientation, both rounded to even (libx264/yuv420p rejects odd dimensions).

`CompressionFailedException` marks a failure the engine can explain: an unreadable file, no video stream, a size target that can't be hit. Its message is written to be shown to end users, worded for either app ("the file", not "the upload"). Any other exception from compressing is mostly FFMpegCore relaying ffmpeg's raw output, banner and build configuration included, so the apps log it and show a generic message instead. Warnings (`CompressionPlan.Warnings`, `CompressionResult.Warnings`) are distinct from failures: the compression still completed, just not exactly as requested (a target-size bitrate was capped at the source's bitrate, or output size initially overshot but was corrected).

The engine logs through `ILogger<VideoCompressionService>` and never mentions a job: an app that wants its lines tagged wraps the work in a logging scope (the API does, per job).

### Parameter philosophy

One rule instead of clamps: **anything a caller leaves out gets a safe, source-aware default; anything a caller sets is used exactly as given.**

- **Standard** parameters (quality tier, short side, fps) cover the 99% case — "take this file and compress away excess data" — and are safe to leave unset. An unset `CompressionRequest.ShortSide`/`Fps` follows the source, lowered to `DefaultMaxShortSide`/`DefaultMaxFps` if the source exceeds them, never raised. The API fills those caps from `Encoding:DefaultMaxShortSide`/`Encoding:DefaultMaxFps`.
- **Advanced** parameters (target size, CRF, encoder preset) and any explicitly set standard parameter are honored literally — the engine acts as an enhanced ffmpeg interface there, including upscaling or raising fps if asked. Callers validate only what could never encode (the API's `JobUploadReader`).

A CRF set directly follows it too: unlike a tier's CRF, it isn't shifted to suit the output resolution (`ResolveCrf`), and it gets no bitrate ceiling. The ceiling guards against unusually complex footage, but it isn't something the caller set, and a caller picking a CRF wants exactly that CRF.

The target-size path follows this too: the requested size always wins, with no quality floor raising the bitrate over it and no output-size ceiling lowering it. A target size without a short side uses the normal source-capped default, even when the size only affords a rough encode at that resolution; picking a smaller resolution is left to the caller.

### Target size, quality tier or CRF

These map to the two intended uses. `QualityPreference` (plus optional short side/fps) is the standard path: re-encoding uploads to save long-term storage and standardize format, where "only as many bits as the content needs" matters and exact output size doesn't. `TargetSizeBytes` is the advanced path, for cases like fitting a gameplay clip under a 10MB upload limit, where a hard size cap is the whole point. The size is an exact byte count, so the engine never chooses between MB and MiB: the caller converts from whatever unit its limit is given in, and the overshoot check compares the output file's length in bytes against it directly.

A third, `Crf`, is the advanced form of the quality path: the caller picks the CRF itself instead of a tier (the desktop app's Custom quality). A `CompressionRequest` sets exactly one of the three (`PlanEncode` throws `ArgumentException` otherwise, rather than picking one by priority, since setting two is a caller's bug):

- **`TargetSizeBytes`** → needs the source duration to convert to a bitrate, so that conversion (`BitrateFromTargetSize`) happens in `CompressionPlanner.PlanEncode` after probing. The raw bitrate then goes through `VideoEncodingCalculator.CapAtSourceBitrate` before an ABR encode.
- **`QualityPreference`** → resolved to a CRF via `QualityPreferenceDefinitions.ResolveCrf`, no duration needed, and never clamped.
- **`Crf`** → checked against libx264's 8-bit range (`EncoderPresetDefinitions.MinCrf`–`MaxCrf`, 0–51), failing with a `CompressionFailedException` outside it, then used as given. No duration needed.

## Definitions

`Definitions/` holds static lookup tables (plus small pure helpers over them), no I/O. Each value carries a user-facing description, which the API exposes through `GET /v1/options`:

- `ResolutionDefinitions` — the accepted resolution labels (`360p`…`4K`) and the **short side** each sets; the long side follows the source's aspect ratio. Labels exist only at the apps' boundary — the API's `JobProcessingWorker` resolves them to pixels for `CompressionRequest.ShortSide`, and nothing in `Dvc.Core.Compression` sees them.
- `QualityPreferenceDefinitions` — the quality tiers (`SmallerSize` 26, `Balanced` 23, `HigherQuality` 20 at 1080p; default `Balanced`) as libx264 CRF values. `ResolveCrf` offsets them by one per doubling of pixel count relative to 1080p, clamped to −1…+2, since the same CRF looks cleaner at higher resolutions. No fps adjustment — CRF already accounts for framerate. Only used when no target size is set.
- `EncoderPresetDefinitions` — the accepted libx264 presets with descriptions, the fallback default (`slow`) when an app has no preset configured, and libx264's CRF range for 8-bit output (`MinCrf`, `MaxCrf`, `IsValidCrf`). The range sits with the presets, in one place, since another encoder would bring its own scale (SVT-AV1's goes to 63).
- `VideoFileDefinitions` — the file extensions ffmpeg reads reliably (`SupportedExtensions`), checked at an app's boundary so an obviously-wrong file (`.txt`, `.zip`) fails fast instead of deep inside ffprobe.

## Conventions

- **`Dvc.Core` docs describe the engine.** Core can't see the apps' types, so its doc comments never name them (`SubmitJobRequest`, `EncodingOptions`) or speak of "the API", "jobs" or "clients". The API's own docs point at the Core tables instead (`SubmitJobRequest.Resolution` names `ResolutionDefinitions.ShortSides`), and the API-facing wording lives there and in the `GET /v1/options` descriptions.

## Tests

`tests/Dvc.Core.Tests` covers `VideoEncodingCalculator`, `CompressionPlanner`, `TrimRange`, `EncodeProgress.At` and the `Definitions` tables — pure unit tests, no ffmpeg. `VideoCompressionService` (probing and encoding) has no tests of its own; the API's `scripts/Test-Setup.ps1` exercises it end to end.

## Planned features

- **Custom output resolution.** An explicit width × height (e.g. `900x400`) alongside the resolution labels, mainly for the desktop app, where the user can see the source's shape. It's an additional path, not a replacement: the short side still backs the labels and the default short-side cap, which callers that don't know the source's shape depend on.
  - What changes: a shared parser in `Definitions`, so the apps' validation and the engine agree; `CompressionRequest`, which only carries a short side; and in the API, `JobUploadReader` validation, the `ResolutionDefinitions.ShortSides[job.Resolution]` lookup in `JobProcessingWorker.BuildCompressionRequest` (which would throw on anything but a label), and `GET /v1/options`, which advertises `Resolution` as a closed list.
  - What doesn't: the bitrate and CRF math works from pixel count, and the target-size path needs no dimensions. Only `CalculateOutputDimensions` is short-side based, and an explicit size bypasses it. Its round-to-even step is still needed, since libx264 rejects odd dimensions. Reusing the API's `Resolution` string field needs no migration.
  - Decisions to make first:
    - A size whose aspect ratio differs from the source's: stretch (the literal reading, per "Parameter philosophy"), fit within the box, or pad/crop.
    - Orientation: whether `900x400` on a portrait source means exactly that, or long × short matched to the source.
    - In the API, the same `Resolution` field, or separate `Width`/`Height` fields, which would need cross-field rules.
  - To verify: ffmpeg's scaler adjusts the sample aspect ratio to preserve the display shape by default, so a stretched output may still play back at the source's aspect unless `setsar=1` is added.
