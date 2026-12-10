# Dynamic Video Compressor

Compresses video files to a named quality tier (or, for advanced use, a target file size) using FFmpeg. It comes in two forms:

- **An HTTP microservice.** Post a video, poll for status, download the compressed result — designed to sit downstream of another backend (e.g. an upload service), not to be called directly by end users.
- **A desktop app** for Windows that compresses the videos you pick. See [Desktop app](#desktop-app).

The sections up to the desktop app cover the service.

## Prerequisites

- Docker and Docker Compose

That's all the service needs: ffmpeg and the .NET runtime are bundled in the image. The optional install check (see [Verifying an install](#verifying-an-install)) also needs PowerShell and ffmpeg on the machine you run it from.

## Quick start

```bash
docker compose up -d --build
```

This builds the image, starts the service on `http://localhost:5155`, applies database migrations automatically on first boot, and persists all state (the database and uploaded/compressed files) in a named Docker volume (`dvc-data`) so it survives container restarts and rebuilds.

Check it's up:

```bash
curl http://localhost:5155/health
```

## API

- `POST /v1/jobs` (multipart) — submit a video. Returns `202 Accepted` with a job ID immediately; compression happens in the background.
- `GET /v1/jobs/{id}` — poll job status (`Queued`, `Processing`, `Completed`, `Failed`), plus `warning`/`errorMessage` if applicable. Also returns the job's `settings` (as submitted; a null `resolution`/`fps` means "follow the source") and its `output` dimensions and framerate once processing has worked them out:

  ```json
  {
    "status": "Completed",
    "settings": { "qualityPreference": "Balanced", "targetSizeBytes": null, "resolution": null, "fps": null, "encoderPreset": "slow" },
    "output": { "width": 1080, "height": 1920, "fps": 30 }
  }
  ```
- `GET /v1/jobs/{id}/result` — once `Completed`, streams the compressed file back: an MP4 with AAC audio and H.264 video in 8-bit 4:2:0 colour (High profile), so it plays in browsers and on phones whatever the source was recorded in.
- `DELETE /v1/jobs/{id}` — deletes a job and its files. Call it once you've downloaded the result, since nothing is cleaned up automatically. Deleting a `Queued` job cancels it. A `Processing` job can't be deleted and returns `409 Conflict`; delete it once it has finished. Returns `204 No Content`, or `404` for an unknown ID.
- `GET /v1/options` — describes every `POST /v1/jobs` parameter: allowed values with descriptions, and the defaults this instance is actually configured with. Build client UIs from this rather than hardcoding the tables below.

Every error response is [problem details](https://www.rfc-editor.org/rfc/rfc9457) (`application/problem+json`), with the message in `detail`:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "Bad Request",
  "status": 400,
  "detail": "Unknown field 'Preset'. Accepted: QualityPreference, Resolution, Fps, TargetSizeBytes, EncoderPreset",
  "traceId": "00-aca1eb2c52f416c942eaabffa9f4b27e-16a6f74f0742e535-00"
}
```

`detail` is absent only for errors the framework generates itself, such as an unknown route.

### API reference

With `OpenApi__Enabled=true` (see Configuration), the service also serves:

- `/scalar` — an interactive API reference in the browser. It lists every endpoint with what it does, what each response means and what each field contains, and you can pick a video, submit it, poll the job and download the result from there, without writing curl commands.
- `/openapi/v1.json` — the OpenAPI document the page is built from, for generating clients or importing into other tools.

Both are off by default. To turn them on in Docker, uncomment the two `environment:` lines in `docker-compose.yml` and run `docker compose up -d`, then open `http://localhost:5155/scalar`. A local `dotnet run` has them on already (see Development).

### Job parameters

Only `file` is required. Leaving everything else out is the intended default: the video is re-encoded at `Balanced` quality, keeping its own aspect ratio, resolution and framerate, but brought down to the configured caps (1080p, 30fps by default) if it exceeds them.

**Standard** — for compressing away excess data and standardizing stored media. Safe to leave unset.

| Parameter | Values | When omitted |
|---|---|---|
| `file` | The video (`.mp4`, `.mov`, `.mkv`, ...; see `GET /v1/options`) | Required |
| `QualityPreference` | `SmallerSize`, `Balanced`, `HigherQuality` | `Balanced` |
| `Resolution` | `360p`, `480p`, `720p`, `1080p`, `1440p`, `4K` | Source resolution, short side capped at `Encoding__DefaultMaxShortSide` (see Configuration). Never upscaled |
| `Fps` | Any number above 0 (`29.97` is fine) | Source framerate, capped at `Encoding__DefaultMaxFps`. Never raised |

- `QualityPreference` sets the visual quality to aim for, not a size: output size follows the content, so a static clip shrinks far more than shaky, detailed footage.
- `Resolution` sets the **short side**; the long side follows the source's aspect ratio. `1080p` is 1920×1080 for landscape 16:9, 1080×1920 for portrait, and 2560×1080 for 21:9. This way a label works for any orientation or aspect ratio, without knowing the source's shape.

**Advanced** — direct control. Values that are set are used exactly as given, including upscaling or raising the framerate if that's what's asked for.

| Parameter | Values | When omitted |
|---|---|---|
| `TargetSizeBytes` | Any whole number above 0 | No size target |
| `EncoderPreset` | `ultrafast` … `medium` … `slow` … `veryslow`, `placebo` | `Encoding__Preset` (`slow` by default) |

- `TargetSizeBytes` compresses to at most this many bytes, e.g. to fit an upload limit. It takes priority over `QualityPreference`: quality follows from the size instead. Converting from the unit your limit is given in is up to you: 10 MB is `10000000`, 10 MiB is `10485760`.
- `EncoderPreset` is how much effort the encoder spends finding redundancy, independent of quality. Slower presets give smaller files at a given `QualityPreference`, or better quality at a given `TargetSizeBytes`, at the cost of encode time. `slow` is roughly 1.5–2× `medium`'s encode time for files several percent smaller; past `slower`, the gains are small.

Field names are matched ignoring case, so `encoderPreset` works too. Invalid values (an unknown `EncoderPreset`, `Fps=abc`, `Fps=0`, `TargetSizeBytes=10.5`), unknown field names (a typo like `Resoluton`) and a field sent more than once (including `Resolution` and `resolution` together) are rejected with `400 Bad Request` and a message saying what's wrong.

**Send the parameters before `file`.** Each field is validated the moment it arrives, so a bad value is rejected before the video starts uploading. Fields sent after the file are still validated, just only once the whole upload has been received. Uploads are capped at 2GB: a request whose `Content-Length` declares more is rejected with `413 Payload Too Large` before any of it is read.

### Verifying an install

```powershell
./scripts/Test-Setup.ps1
```

Checks a running instance end to end, in about a minute. It generates a few small test clips and submits them as different kinds of job. Then it checks each result and the error handling, and deletes the jobs again so nothing is left on the service. Every check prints a pass/fail line, and the script exits non-zero if any failed. Pass `-BaseUrl` to check an instance other than `http://localhost:5155`.

The script runs on the machine you check from, not inside the container, so that machine needs:

- PowerShell: Windows PowerShell 5.1 (built into Windows) or [PowerShell 7](https://learn.microsoft.com/powershell/scripting/install/installing-powershell) on Linux and macOS (run it with `pwsh ./scripts/Test-Setup.ps1`).
- `ffmpeg` and `ffprobe` on PATH, to generate the clips and inspect the results. Any build works.

If Windows refuses to run the script because of its execution policy, use `powershell -ExecutionPolicy Bypass -File scripts/Test-Setup.ps1`.

To submit a single job by hand, use `./scripts/Submit-TestJob.ps1` (see `Get-Help ./scripts/Submit-TestJob.ps1 -Detailed`), or plain curl:

```bash
curl -X POST http://localhost:5155/v1/jobs -F "QualityPreference=Balanced" -F "file=@/path/to/video.mp4"
```

## Configuration

The image's defaults work as-is, so no configuration is required to get started. To change one, add it as an environment variable under `environment:` on the `dvc-api` service in `docker-compose.yml` (double underscore separates config sections, per ASP.NET Core convention):

| Variable | Default | Purpose |
|---|---|---|
| `ConnectionStrings__DefaultConnection` | `Data Source=/data/dvc.db` | SQLite database location. Keep it under `/data` (see Data persistence) |
| `Storage__InputDirectory` | `/data/Storage/Input` | Uploaded files, deleted once each job finishes |
| `Storage__OutputDirectory` | `/data/Storage/Output` | Compressed output files, kept until the job is deleted (see Limitations) |
| `Database__AutoMigrate` | `true` | Applies pending EF Core migrations on startup |
| `Encoding__TwoPass` | `true` | `TargetSizeBytes` jobs only: two-pass encoding is slower but hits the target bitrate more accurately; set to `false` for faster, less precise encodes. `QualityPreference` jobs are always single-pass |
| `Encoding__Preset` | `slow` | Encoder preset for jobs that don't set `EncoderPreset`. Drop to `medium` or `fast` if the queue backs up |
| `Encoding__DefaultMaxShortSide` | `1080` | Short-side cap (px) for jobs that don't set `Resolution`. Set to empty (`Encoding__DefaultMaxShortSide=`) to keep source resolution |
| `Encoding__DefaultMaxFps` | `30` | Framerate cap for jobs that don't set `Fps`. Set to empty to keep source framerate |
| `OpenApi__Enabled` | `false` | Serves the interactive API reference at `/scalar` and the OpenAPI document at `/openapi/v1.json` (see API reference) |

Invalid `Encoding__*` values (an unknown preset, a cap of 0) stop the service at startup with a message naming the setting, rather than failing jobs later.

## Data persistence

All state lives under `/data` inside the container, backed by the `dvc-data` named volume:

```bash
docker compose down       # stops the container, keeps the volume
docker compose up -d      # data (jobs, files) is still there
docker compose down -v    # removes the volume too - full reset
```

The container runs as a non-root user (UID 1654), and `/data` is the only place it can write. To use a host folder instead of the named volume, make sure that user can write to it.

## Known limitations

- **No authentication.** This service is designed to run on a trusted internal network, called only by another backend — not to be exposed directly to the internet.
- **No automatic cleanup.** A job and its compressed file stay until the caller deletes them with `DELETE /v1/jobs/{id}`; there's no expiry. A caller that never deletes its jobs will slowly fill `Storage__OutputDirectory`.
- **HDR video isn't converted to standard colour.** HDR footage, such as an iPhone's, comes out in 8-bit with its HDR colour information kept. Players that support HDR show it as HDR; others may show its colours flat or washed out.
- **Single sequential worker.** Jobs are processed one at a time, in submission order. That's by design: a single ffmpeg encode already uses all available CPU cores, so running several at once wouldn't finish them sooner.

## Desktop app

An early version: it compresses a queue of videos one at a time, with settings you choose. It runs on 64-bit Windows; it's built on a cross-platform UI framework, but it hasn't been tried on macOS or Linux yet.

### Installing

Download `DynamicVideoCompressor-win-Setup.exe` from the [latest release](https://github.com/CasperWretenstam/dynamic-video-compressor/releases/latest) and run it. It asks no questions and needs no admin rights: it installs the app for your Windows user only, in `%LocalAppData%\DynamicVideoCompressor`, adds shortcuts on the Desktop and in the Start menu, and opens the app. Everything the app needs comes with it, ffmpeg included.

The installer isn't signed, so the first time Windows may say "Windows protected your PC". Click **More info**, then **Run anyway**.

### Updating

Each time it starts, the installed app checks for a newer release and downloads it in the background. When it's ready, a banner says so: **Restart now** installs it and opens the app again, and otherwise it's installed the next time the app starts. If a video is being compressed or waiting, Restart now asks first, since updating stops the compression and empties the queue. Your settings and compressed videos are kept. If the check fails (no internet connection, say), nothing is shown, and the app tries again at its next start.

### Uninstalling

Uninstall it like any other app: **Settings** > **Apps** > **Installed apps** > **Dynamic Video Compressor** > **Uninstall**. That removes the app and its shortcuts, but keeps your settings (`%AppData%\Dynamic Video Compressor`) and your compressed videos. Delete that folder too to remove everything.

### Running from source

Instead of installing it, you can run the app from a clone of this repository. That needs:

- The [.NET 10 SDK](https://dotnet.microsoft.com/download).
- `ffmpeg` and `ffprobe`, built with libx264. Run from source, the app uses the ones on PATH. gyan.dev's essentials build has both: `winget install Gyan.FFmpeg.Essentials`. A copy of the app with an `ffmpeg` folder next to `Dvc.Desktop.exe` uses the `ffmpeg.exe` and `ffprobe.exe` in that folder instead and ignores PATH; that's how the packaged app ships them. The app checks them at startup and says what's missing, or, for the ones in its own folder, that the installation looks damaged.

```bash
dotnet run --project src/Dvc.Desktop
```

A copy run from source doesn't update itself.

### Using it

Click **Add videos** and pick one or more videos (`.mp4`, `.mov`, `.mkv`, `.avi`, `.webm`, `.flv`, `.wmv` or `.m4v`), click **Add folder** to add every video in a folder and its subfolders, or drag videos and folders onto the window. They join the queue, and nothing is compressed until you click **Start**, so you can check the settings first. The videos are then compressed one at a time, in the order added. Videos added while the queue is running join in; once it has finished, newly added videos wait for **Start** again.

Each video in the list shows its resolution, duration, framerate and size a moment after it's added. A file that turns out not to be a readable video is marked failed straight away, with why. The video being compressed has a progress bar with the percentage done. After the first few seconds, an estimate of the time left appears beside the bar. Once a video has been read, its card also shows what the current settings make of it, and changes as you change them: what it'll be encoded at, the CRF and output resolution with the Quality method ("CRF 22 (720p)") or the video bitrate its file size works out to with File size ("≈ 2.4 Mbps (720p)"), and roughly how large it'll come out, worked out without encoding anything:

- **Under 10.0 MB**: aiming for a file size, the video lands just under it.
- **About 6.2 MB**: the file size would allow more detail than the video has, so it's encoded at the video's own bitrate and comes out smaller than the size you set.
- **At most 48.3 MB**: a quality tier lets the size follow the video, so this is a limit, not an estimate. Most videos come out well below it.

A Custom CRF has no limit, so it shows no size. A file size too small for a video's length shows the reason on its card before you click **Start**; change the size and it clears. Once compressed, a file-size video shows the bitrate it finally used, which is lower if it had to be redone to fit. A finished video shows where the file went and how much smaller it came out (e.g. "45.2 MB → 12.1 MB, 73% smaller"); a video that came out larger than the original says so. The status bar shows how far through the queue you are (e.g. "3 of 8 done"), and the app's version at its right end. Mention the version when reporting a problem.

- **Pause** lets the current video finish, then stops the queue. Until then, **Resume** takes the pause back. Once it has stopped, **Start** carries on with the next video.
- **Stop now** stops the current video straight away and stops the queue. That video stays first in line and starts again from the beginning when you click **Start**.
Click a video in the list to select it; its buttons appear on it. One video is selected at a time.

- **Remove** (or the Delete key) takes the selected video out of the queue, and selects the next one. On the video being compressed, it stops that compression and the queue moves on to the next one.
- **Retry**, on a selected failed video, puts it back at the end of the queue. It's compressed in turn if the queue is running, and otherwise waits for **Start**. A video that couldn't be read is checked again, so you can fix or replace the file and retry.
- **Clear finished** removes done and failed videos from the list. The compressed files stay where they are.

Files that aren't supported videos and videos already in the queue are skipped, with a message naming them. A folder adds its videos, subfolders included, in alphabetical order of their paths, and quietly passes over everything else in it, such as photos; a folder with no videos in it is named in the message. If your output folder is inside the folder you add (as the default one is inside Videos), the videos in it aren't added, since the app compressed those already; add the output folder itself if you do want them. The queue isn't saved: closing the app while videos are waiting or one is being compressed asks first, then stops the compression and empties the queue.

### Where output goes

Compressed videos go to the folder shown under **Save to**, in the settings panel's **Output** section. By default that's the `Dynamic Video Compressor` folder in your Videos folder (`Videos\Dynamic Video Compressor`), which is created when first needed.

- **Change…** picks another folder, including the source videos' own folder. The choice is remembered, and applies to every video that hasn't started compressing yet.
- **Open** opens the folder in Explorer.
- **Use default** goes back to the default folder.
- **Show in folder** on a selected finished video opens its folder in Explorer with the file selected. If the file has been moved or deleted since, the app says so.

If the folder can't be used when a video's turn comes (its drive is unplugged, or you can't save files there), that video fails with a message saying so, and the folder setting is kept. A folder that's been deleted is created again.

Each compressed video is an `.mp4` named after its source: `clip.mov` becomes `clip.mp4`, then `clip (1).mp4`, `clip (2).mp4` and so on if that name is taken. Nothing is ever overwritten, and the original video is never changed. It's only moved, to the Recycle Bin, if you turn that on (see "Original videos" below).

The compressed video plays in browsers, on phones and in Windows' own players, whatever the source was recorded in, including 10-bit video such as an iPhone's HDR recordings. HDR video isn't converted to standard colour, though: players that support HDR show it as HDR, and others may show its colours flat or washed out.

While a video is being compressed, the unfinished output is a `clip.<random letters>.partial.mp4` file in the same folder. It gets its final name once the compression finishes, and is deleted if it fails or is stopped. If the app ends abruptly mid-compression (it's ended from Task Manager's **Details** tab, it crashes, or the computer loses power), ffmpeg stops with it, and the next time the app starts it deletes the unfinished file. It only looks in the output folder set at that point, so a file left in a folder you've since moved away from stays behind; it's safe to delete. A copy of the app that's still running keeps its own unfinished file.

### Settings

The settings panel on the right of the **Compress** tab (**›** beside its title hides it, and **‹ Settings** at the right end of the toolbar brings it back; drag its left edge to make it wider or narrower) sets how every video is compressed and where it's saved. A change applies to each video that hasn't started compressing yet, including ones already waiting; the video being compressed keeps the settings it started with.

Hover over a setting's name or the **i** beside it for a short explanation, or reach it with Tab. The choices in each list, and the **File size** and **Quality** buttons, explain themselves the same way when you hover over them.

**Compression** starts with the method, **File size** or **Quality**, and shows only that method's setting:

- **File size** aims for a size in MB and lands just under it, encoding in two passes. The quality then depends on how long and how complex the video is. Use it to fit an upload limit.
- **Quality** holds a quality level and lets the size follow the video: a calm video comes out small, a busy one larger.

Switching method keeps the other one's setting, so switching back brings it back.

| Setting | Choices | Default |
|---|---|---|
| Method | File size or Quality | File size |
| File size (File size method) | A size in MB to land just under | 10 MB |
| Quality (Quality method) | Smaller size, Balanced or Higher quality, or Custom CRF | Balanced (CRF 23 when Custom is picked) |
| Resolution | Original, or up to 4K, 1440p, 1080p, 720p, 480p or 360p (the short side, so portrait videos work the same way) | Up to 1080p |
| Framerate | Original, or up to 60, 30 or 24fps | Up to 30fps |
| Encoder preset (under **Advanced**) | libx264's presets, from `ultrafast` to `placebo`. Slower presets give smaller files at the same quality | `slow` |
| Save to (under **Output**) | Any folder (see "Where output goes") | `Videos\Dynamic Video Compressor` |
| Original videos (under **Output**) | Kept, or moved to the Recycle Bin once compressed | Kept |

**Quality tiers and CRF.** Each tier is a CRF (constant rate factor, the quality level x264 holds) for 1080p video, shown in the list ("Balanced · CRF 23 at 1080p"). It's adjusted to each video's output resolution, since the same CRF looks cleaner on more pixels: one lower at 720p and below, one higher at 1440p, two higher at 4K. **Custom CRF** sets the CRF yourself, from 0 to 51: lower is better quality and larger files, and about 6 lower roughly doubles the size. It's used exactly as set: it isn't adjusted to the output resolution, and it has none of the limit on the bitrate that the tiers keep for unusually complex footage.

Resolution, framerate and the encoder preset apply to both methods. With File size, a lower resolution usually looks better than a high one squeezed into the same size.

Resolution and framerate are limits, never targets: a video already smaller or slower keeps its own, so nothing is upscaled or given extra frames. **Original** keeps the source's however large. A file size too small for a video's length is flagged on its card, and makes that video fail with a message saying so if it's started anyway. Sizes are in MB of 1024 × 1024 bytes, as Windows Explorer shows them.

**Original videos.** With **Move to the Recycle Bin once compressed** ticked, each original video goes to the Recycle Bin once its compressed copy is saved, and the finished video in the list says so. You can restore it from the Recycle Bin like any deleted file. The app never deletes an original outright, so an original stays where it is, and the finished video says why, if:

- the compressed video isn't smaller than the original;
- the original is on a drive without a Recycle Bin, such as a network drive or a USB stick;
- it can't be moved, for example because another program has it open.

A video whose compression fails or is stopped always keeps its original. One thing is up to Windows: it deletes a file permanently instead of recycling it if the file is bigger than the Recycle Bin can hold, or if the Recycle Bin is set to delete files straight away (in the Recycle Bin's **Properties**).

**Reset to defaults** restores the table's defaults. If you used an earlier version, the app keeps the method you had: Quality, unless you'd ticked the old **Aim for a file size** box. The settings are saved as you change them, to `%AppData%\Dynamic Video Compressor\settings.json`, and are kept between runs. If that file is deleted or can't be read, the app starts from the defaults; a single setting that's no longer valid falls back to its default and the rest are kept.

### Licences

You may download, install and use the app for free, but not redistribute or modify it (see [LICENSE](LICENSE)). The ffmpeg that comes with it isn't covered by those terms: it's licensed under the GNU General Public License, version 2 or later, and its complete source is published alongside each release.

**Licences** in the status bar shows the app's terms and the notices for the open-source components it includes. The same files are in the `Licenses` folder next to the app's exe, and the ffmpeg build's licence files are in its `ffmpeg` folder.

## Development

Working on the code without Docker needs the [.NET 10 SDK](https://dotnet.microsoft.com/download), the EF Core tools (`dotnet tool install --global dotnet-ef`), and `ffmpeg`/`ffprobe` on PATH, built with libx264 (on Windows, e.g. gyan.dev's "essentials" build).

```bash
dotnet ef database update --project src/Dvc.Api   # create or update the local database
dotnet run --project src/Dvc.Api                  # serves http://localhost:5155
dotnet run --project src/Dvc.Desktop              # opens the desktop app
dotnet test
```

Run the database update once after cloning, and again whenever new migrations come in. A local run has the API reference turned on, at `http://localhost:5155/scalar`. The `CLAUDE.md` files cover the architecture, design decisions and code conventions: [CLAUDE.md](CLAUDE.md) for the repo as a whole, [src/Dvc.Core/CLAUDE.md](src/Dvc.Core/CLAUDE.md) for the compression engine, [src/Dvc.Api/CLAUDE.md](src/Dvc.Api/CLAUDE.md) for the API and [src/Dvc.Desktop/CLAUDE.md](src/Dvc.Desktop/CLAUDE.md) for the desktop app. Claude Code loads them automatically, and they're the place to read up before changing the code.
