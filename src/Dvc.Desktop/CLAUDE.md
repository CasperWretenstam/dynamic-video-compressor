# Dvc.Desktop

The desktop app. See the root `CLAUDE.md` for the repo as a whole (commands, git workflow, shared conventions, the FFmpeg dependency) and `src/Dvc.Core/CLAUDE.md` for the compression engine this app calls in-process. Paths below are relative to `src/Dvc.Desktop/`.

## What this is

A desktop app that compresses videos on the user's own machine with `Dvc.Core`. There's no server, job queue or database: the app builds a `CompressionRequest` and calls Core's `IVideoCompressionService` directly. Windows is the first target. The stack runs on macOS and Linux too, but nothing has been tested there yet.

## Commands

Run the app: `dotnet run --project src/Dvc.Desktop`

Build the installer and update packages: `./build/desktop/Pack-Desktop.ps1` (see "Installing and updating").

## Stack

- **Avalonia 12** with the Fluent theme. Only the MIT-licensed framework packages are used. The template's `AvaloniaUI.DiagnosticsSupport` package and its `WithDeveloperTools()` call were left out: they belong to Avalonia's separately licensed tools, whose free tier sends telemetry. The template's Inter font package and Avalonia logo icon were left out too, so the app uses the system font and the default window icon.
- **CommunityToolkit.Mvvm** for view models: `[ObservableProperty]` on partial properties, and `[RelayCommand]` for commands.
- **Microsoft.Extensions.Hosting** for dependency injection and logging. Logging goes to the debugger's output only (`AddDebug`), since a windowed app has no console.

The template's reflection-based `ViewLocator` was left out (`-rvl`). `App` creates the main window itself and sets its view model as the `DataContext`, so nothing needs to map view models to views by name.

## Structure

- `Program.cs`: the Avalonia entry point. `Main` first lets Velopack handle its own arguments (see "Installing and updating"), then, on Windows, puts the app in a job object (see "Killed outright"). `BuildAvaloniaApp` stays public, static and free of side effects, because IDE XAML previewers call it.
- `App.axaml.cs`: builds the host in `OnFrameworkInitializationCompleted`, creates `MainWindow` with `MainWindowViewModel` from the container, starts the ffmpeg check and, on Windows, the sweep for leftover files (see "Killed outright"), and disposes the host when the app exits. A XAML previewer runs this without a desktop lifetime, so the host and window are only created under `IClassicDesktopStyleApplicationLifetime`.
- `Services/FfmpegLocation.cs`: which ffmpeg and ffprobe the app runs, the bundled copies or the ones on PATH (see "ffmpeg check").
- `Services/FfmpegCheck.cs`: the startup check (see below).
- `Services/AppUpdater.cs`: `IAppUpdater` and `VelopackUpdater`, which finds, downloads and installs newer releases (see "Installing and updating").
- `Services/CompressionSettings.cs`: the user's settings as a record, with their defaults, the choices on offer, and the `CompressionRequest` they build (see "Settings").
- `Services/SettingsStore.cs`: the settings in effect, loaded from and saved to the settings file (see "Settings").
- `Services/CompressionRunner.cs`: probes a video (`ProbeAsync`, giving a `SourceVideo`), then compresses it (`CompressAsync`) into the output folder its settings name: plan, encode to a temporary file, move it to its final name.
- `Services/LicenceFiles.cs`: reads the licence files installed in the `Licenses` folder next to the exe (see "Licences").
- `Services/AppVersion.cs`: the app's version, as set at build time from its release tag (see "Version").
- `Services/SizeEstimate.cs`: roughly how large a video comes out by its plan, without encoding (see "The queue").
- `Services/OutputNaming.cs`: output and temporary file names, recognising a temporary name, and the never-overwrite move.
- `Services/RecycleBin.cs`: `IRecycleBin` and `RecycleBin`, which moves an original video to the Recycle Bin (see "Recycling originals").
- `Services/KillOnCloseJob.cs`: a Windows job object that kills the processes in it when it's closed (see "Killed outright"). Its Windows API calls are source-generated (`LibraryImport`), which is why the project allows unsafe code.
- `Services/VideoFilePicker.cs`: `IVideoFilePicker` and its Avalonia implementation, the system's multi-file picker. The view model only sees the interface, so tests swap in a fake.
- `Services/FolderPicker.cs`: `IFolderPicker` and its Avalonia implementation, the system's folder picker, for choosing the output folder and for adding a folder of videos.
- `Services/FileManager.cs`: `IFileManager` and its implementation, which opens a folder, or shows a file selected, in the system's file manager (see "Output folder").
- `ViewModels/MainWindowViewModel.cs`: the main window's state: whether ffmpeg is ready, the message shown until it is, the queue (`Queue`), the settings panel (`Settings`) and whether it's open, the app's version (`Version`), a downloaded update (`UpdateVersion`, `UpdateMessage`, `CheckForUpdateAsync`, `InstallUpdateAndRestart`), and the licences window's view model (`CreateLicences`). It passes ffmpeg's readiness on to the queue.
- `ViewModels/LicencesViewModel.cs`: the licences window's documents and its Open folder command.
- `ViewModels/SettingsViewModel.cs`: the settings panel's choices (`SettingOption<T>` lists), the ones picked, saving on change, and Reset to defaults.
- `ViewModels/QueueViewModel.cs`: the compression queue and its commands (see "The queue").
- `ViewModels/QueueItemViewModel.cs`: one video in the queue: its path, `QueueItemStatus`, probed details, progress and the outcome text.
- `ViewModels/DisplayText.cs`: sizes, durations, size changes and time remaining written out for the user.
- `Views/MainWindow.axaml`: the window: the update and ffmpeg messages, the tabs, the Compress tab's toolbar, skipped-files message, queue and settings panel, and the status bar. Its code-behind handles dropped files, gives the settings column's width up while the panel is hidden (see "Layout and styles") and asks before closing with work left (see "Closing with work left").
- `Views/QueueView.axaml`: the queue list, one video selected at a time, or the drop area while it's empty. Its data context is the `QueueViewModel`.
- `Views/SettingsView.axaml`: the settings panel. Its data context is the `SettingsViewModel`. Its code-behind shows the scroll shadows (see "Settings").
- `Views/LicencesWindow.axaml`: the licences window, opened from the status bar (see "Licences").
- `Views/ConfirmDialog.axaml`: a small modal yes/no window, since Avalonia's MIT packages have no message box.
- `Styles/Resources.axaml` and `Styles/AppStyles.axaml`: see "Layout and styles".
- `Controls/SettingHeading.cs`: a setting's name with an "i" beside it, showing its explanation as a tooltip (see "Layout and styles").
- `Licenses/`: the third-party notices, copied next to the exe with the repository's `LICENSE` (see "Licences").

Registered services: `FfmpegLocation` (the instance `FfmpegLocation.Find` returned), `IVideoCompressionService` → `VideoCompressionService` (from Core), `FfmpegCheck`, `IRecycleBin` → `RecycleBin`, `CompressionRunner`, `IAppUpdater` → `VelopackUpdater`, `SettingsStore`, `MainWindow`, `IVideoFilePicker` → `VideoFilePicker` and `IFolderPicker` → `FolderPicker` (both opening over `MainWindow`; the queue and the settings panel share the folder picker), `IFileManager` → `FileManager` (using `MainWindow`'s launcher), `QueueViewModel`, `SettingsViewModel` and `MainWindowViewModel`, all singletons since there's one window. `MainWindow` is in the container only so those services can get it; `App` sets its `DataContext`.

## Layout and styles

One window, 1100 × 720 at start:

- **Banners** across the top for the whole app: a downloaded update (`Border.info banner`) and, until ffmpeg passes the check, what's wrong (`Border.warning banner`).
- **Tabs** (`TabControl.main`, headers sized down from the theme's): **Compress**, and **Clips**, which is hidden (`IsVisible="False"`) until the Clips tab's milestone fills it, so the window's structure doesn't change again then.
- **The Compress tab** is a grid of three columns: the toolbar, skipped-files notice and queue; a `GridSplitter` (`GridSplitter.panelSplitter`); and the settings panel (`SettingsView`). Its top row holds the toolbar and the panel's title (`Border.panelHeader`), so the two are always the same height, and the title stays put while the settings scroll. The toolbar's buttons are in groups (adding videos, running the queue, tidying it) split by `Border.toolbarSeparator`. The panel's title has a "›" button that hides the panel (`MainWindowViewModel.HideSettingsCommand`); while it's hidden, a "‹ Settings" button at the toolbar's right end, where the title was, shows it again (`ShowSettingsCommand`). So "Settings" is written once either way. The panel is open at start (`IsSettingsOpen`) and that isn't remembered. The arrows are `PathIcon`s drawn from `ChevronLeftGeometry` and `ChevronRightGeometry` in `Resources.axaml`. The panel starts 340 wide and can be dragged from 300 to 520 (`SettingsPanelWidth`, `SettingsPanelMinWidth`, `SettingsPanelMaxWidth`), and the queue keeps at least `QueueMinWidth`. Neither width is remembered. A hidden panel's column would keep its width, so `MainWindow` sets it to 0 while the panel is hidden and restores the width it was dragged to when it shows again.
- **A status bar** along the bottom: the queue's summary (`QueueViewModel.Summary`), with a **Licences** link and the app's version at its right end.

Each region gets its own view and view model as it grows, so it can be moved without rewriting its logic; the toolbar is still part of `MainWindow.axaml`, bound to the queue's commands.

**The queue list** is a `ListBox` (`ListBox.queue`) with one video selected at a time (`QueueViewModel.SelectedItem`). Only the selected card shows its actions (`StackPanel.cardActions`, bound to its `ListBoxItem`'s `IsSelected`): Show in folder, Retry, Remove, as the video allows. That keeps the list from being a column of repeated buttons. The list's own highlight is turned off, and the selected card is outlined in the system's accent colour instead (`SelectedBorderBrush`), with a lighter background on hover. **Preview and trim** (the next milestone) will be a dialog opened from the selected card's actions, rather than a pane beside the queue, which keeps the window's width for the queue and settings; the Clips tab will reuse the same player control.

Views don't set colours, spacing or fonts themselves. They name what an element is with a style class (`Border.bar`, `Border.panel`, `Border.card`, `Border.warning`, `Border.dropZone`, `TextBlock.title`/`sectionTitle`/`status`/`secondary`/`success`/`danger`, `ListBox.queue`, `StackPanel.cardActions`, `Border.banner`, `Border.toolbarSeparator`, `GridSplitter.panelSplitter`, `TabControl.main`, `RadioButton.segment` (with `first`/`last` for the ends), `Border.infoMarker`, `Border.sectionHeader`, `Border.panelHeader`, `Border.scrollShadow` (with `top`/`bottom`, and `shown`), `Button.icon`, `StackPanel.iconLabel`, `Border.info`, `SelectableTextBlock.document`, `HyperlinkButton.statusLink`), and `Styles/AppStyles.axaml` decides how that looks. The values those styles use live in `Styles/Resources.axaml`: the app's colours, in a light and a dark version (`ThemeDictionaries`, picked to match the system theme, since `App.axaml` requests the `Default` variant), and spacing (`PagePadding`, `ControlSpacing` and so on). Restyling the app means changing those two files.

**Explanations.** A setting's explanation is a tooltip on its name, rather than text under it, so the panel shows less at once. `SettingHeading` draws the name (`Text`) with a small "i" (`Border.infoMarker`) beside it, and shows the explanation (`Tip`) while the pointer is anywhere over the two or the gap between them (the heading is painted transparent so the gap counts, and sized to its contents so the rest of the row doesn't). The "i" only marks that there's something to read; clicking does nothing. A heading with a tip is a Tab stop, which opens the tooltip below it, outlines the "i", and closes it when focus moves on, since a plain tooltip needs a mouse. Screen readers get the name, with the tip as its help text. Without a `Tip` it's the name alone. The tips say what a setting does in a sentence, not how: anything longer belongs in the documentation. Each choice in a list has its own tooltip too, so it can be read before picking it: `SettingOption<T>.Description`, put on each `ComboBoxItem` by a `ComboBox.described` style in `SettingsView`, whose compiled binding goes through the non-generic `ISettingOption`. The closed list shows the picked choice's. The method switch's two buttons have one each. Errors, such as the output folder's, stay visible.

Text is English only and written directly in the views and view models; there are no resource strings.

## Version

The app's version comes from the release tags. MinVer (a build-time package, `PrivateAssets="All"`, with `MinVerTagPrefix` set to `desktop/v`) finds the latest `desktop/vX.Y.Z` tag in the commit history and sets the assembly's version attributes from it:

- A build of the tagged commit is `X.Y.Z`.
- A build N commits after it is `X.Y.(Z+1)-alpha.0.N`, a pre-release that can never be mistaken for a release.
- Without the tags, as in a shallow clone, it's `0.0.0-alpha.0`. A CI checkout needs the full history (`fetch-depth: 0` in GitHub Actions).

`AppVersion.Current` reads the informational version, leaving out the `+<commit>` the .NET SDK appends, and the status bar shows it as selectable text, so users can copy it into a bug report. Only `Dvc.Desktop` is versioned this way; the API's tags don't set a version yet.

## ffmpeg check

The app needs `ffmpeg` and `ffprobe`, and ffmpeg needs libx264.

**Which ones.** An installed copy of the app ships its own (see "Bundled ffmpeg build") in a folder named `ffmpeg` next to its exe; run from source, it uses the ones on PATH. `App.BuildHost` calls `FfmpegLocation.Find(AppContext.BaseDirectory)` once:

- If the `ffmpeg` folder exists, the app uses `ffmpeg.exe` and `ffprobe.exe` in it (`FfmpegLocation.InFolder`), and sets FFMpegCore's process-wide `GlobalFFOptions` to that folder, which is how the compression engine finds them. That happens while the host is built, before anything can encode.
- Otherwise it's `FfmpegLocation.OnPath`, the bare names, and FFMpegCore's options are left alone, so it looks them up on PATH too.
- The folder decides, not the files in it: an installation missing one of the exes is reported as damaged rather than quietly falling back to whatever is on PATH. The check fails such an installation, so no encode is attempted with it.

The `FfmpegLocation` goes into the container, and `FfmpegCheck` checks those exact paths.

**The check.** A desktop user may not have ffmpeg, and an encode without it fails with an exception that doesn't say why. So at startup, `App` starts `MainWindowViewModel.CheckFfmpegAsync`, which runs `FfmpegCheck.CheckAsync`:

- `ffmpeg -hide_banner -encoders` must start, exit 0, and list `libx264`. `FfmpegCheck.HasEncoder` matches the encoder's name exactly, so a build with only `libx264rgb` doesn't pass.
- `ffprobe -version` must start and exit 0.
- Each run has a 15-second timeout, and the process is killed if it's still running after that.

An executable that can't be started counts as missing only when Windows says the file or its folder doesn't exist; one that exists but isn't a valid program, or can't be opened, counts as not running correctly.

Problems come back as sentences in `FfmpegCheckResult.Problems` rather than as exceptions, worded for where the exes came from (`FfmpegCheckResult.IsBundled`). The view model shows them in the window with what to do:

- **On PATH:** "ffmpeg wasn't found on PATH." and the like, with install instructions (gyan.dev's essentials build, via `winget install Gyan.FFmpeg.Essentials`).
- **Bundled:** each problem names the file by its full path ("…fmpegfprobe.exe is missing."), so a user can say which, and the advice is that the installation looks damaged and to reinstall the app. Installing ffmpeg separately wouldn't help, since the bundled copies would still be used.

Tests build an `FfmpegLocation` over missing names or a temporary folder to simulate missing or broken executables.

## Bundled ffmpeg build

The installed app ships its own `ffmpeg.exe` and `ffprobe.exe`, so users don't install ffmpeg themselves. They're a minimal build made from the recipe in `build/ffmpeg/`, rather than a prebuilt one: gyan.dev's full build is 242 MB per exe and contains around a hundred libraries, every one of whose sources the GPL would oblige us to provide. The app uses it when it's in an `ffmpeg` folder next to its exe (see "ffmpeg check"), where `build/desktop/Pack-Desktop.ps1` puts it (see "Installing and updating").

**What's in it.** FFmpeg's own decoders, demuxers, filters and encoders, plus x264 (the H.264 encoder), dav1d (an AV1 decoder, since FFmpeg has none of its own) and zlib (MOV files with compressed headers, PNG-based codecs). Network protocols, capture devices, hardware acceleration, ffplay and the docs are left out. FFmpeg is configured with `--enable-gpl` for x264 but not `--enable-version3`, so the build is GPL v2 or later. Everything is linked statically and uses Windows' own threads, so the exes need only DLLs that ship with Windows; the build fails if they'd need any other.

**How it's built.** `build/ffmpeg/Dockerfile` is Ubuntu 24.04 (pinned by digest) with the mingw-w64 cross-compiler, and runs `build.sh`, which downloads each source, checks it against the checksum pinned in `versions.sh` (x264 has no releases, so it's cloned at a pinned commit on its `stable` branch), and builds zlib, x264, dav1d and FFmpeg in that order. Locally, with Docker running: `docker build --output build/ffmpeg/out build/ffmpeg` (about two minutes; `out/` is git-ignored). The output is `ffmpeg-<version>-<revision>-win64.zip` (the exes; `LICENSE.txt`, the GPL v2 that covers the build; dav1d's and zlib's licences, since dav1d's BSD licence asks for its notice to go with every binary copy; and `BUILDINFO.txt`, which records the components, the configure line, the toolchain's package versions and the exes' checksums), `ffmpeg-<version>-<revision>-source.tar` (every component's source archive and the recipe, which is what the GPL asks to go with the binaries) and `SHA256SUMS`. The build isn't bit-for-bit reproducible: the exes' checksums differ between runs, and the toolchain packages come from Ubuntu's archive at build time, which is why their versions are recorded.

**Publishing.** `.github/workflows/ffmpeg.yml` builds on every pull request that touches the recipe, keeping the result as a workflow artifact for 30 days. Run by hand on `main`, it also publishes a GitHub Release tagged `ffmpeg/<version>-<revision>` with the three files. It's marked as a pre-release, which Velopack's GitHub update source skips unless asked for pre-releases, so it's never taken for a version of the app, and never shows as the repository's latest release. Publishing the same version and revision twice fails.

**Updating a component.** Change its version and checksum in `versions.sh` (take the checksum from the publisher, or from a download whose signature has been checked: FFmpeg's and zlib's `.asc` files), set `BUILD_REVISION` back to 1 for a new FFmpeg version or raise it for any other change, and check the new build the way the first one was checked: the formats the app accepts decode, both encode modes work through `CompressionRunner`, ffmpeg's log lists the CPU capabilities (AVX2 and others, which shows x264's assembly is in), and encoding is as fast as before.

## libmpv build

`build/mpv/` builds `libmpv-2.dll`, mpv's player library, for the app to play video with. The app doesn't load or ship it yet: `Pack-Desktop.ps1`, `LICENSE` and the third-party notices don't know about it.

**Why an LGPL build of our own.** `ffmpeg.exe` can be GPL because the app runs it as a separate program. libmpv is loaded into the app's own process, where GPL code could require the whole app to be offered under the GPL. So mpv is built with `-Dgpl=false`, and its FFmpeg, separate from the one in `build/ffmpeg/`, without `--enable-gpl`, `--enable-version3` or `--enable-nonfree`. The build fails if either is configured otherwise, or if a library is linked that isn't in the list `build.sh` expects, since a new library needs its licence checked first. mpv's own releases include an LGPL `libmpv` too, but it's 126 MB against 29 MB here, and shipping it would mean providing the source of every library in it.

**What's in it.** For playback only: mpv without its command-line player or scripting (so options such as `ytdl` and `load-scripts` don't exist, and setting them fails); FFmpeg's decoders and demuxers, and the few filters mpv uses by itself; dav1d for AV1 and zlib; libplacebo and libass, which mpv requires, with FreeType, FriBidi and HarfBuzz for libass. It draws through OpenGL or in software and plays sound through WASAPI. mpv's own Direct3D code is off, since it doesn't link without two shader compilers. GPU decoding goes through FFmpeg instead (`hwdec=auto-copy`, reported as `d3d11va-copy`), which only works for the modes that copy frames back from the GPU.

**How it's built and published.** The same way as the ffmpeg build above: `docker build --output build/mpv/out build/mpv`, with every source pinned in `versions.sh`, and `.github/workflows/mpv.yml` publishing an `mpv/<version>-<revision>` pre-release when run by hand on `main`. It differs in two ways: the container is Ubuntu 26.04, for its newer MinGW-w64, and libraries that don't depend on each other build at the same time, each with its own log, shown when it fails.

**Updating a component.** As for ffmpeg, in `build/mpv/versions.sh`. The Vulkan headers' commit follows libplacebo's (its `3rdparty/Vulkan-Headers` submodule). Then check that a new build plays every accepted file type, seeks to exact frames and steps both ways, with and without GPU decoding.

## Licences

The repository's `LICENSE` covers both the source (visible for viewing only) and the app: anyone may download it from the GitHub Releases, install it and use it for free, but not redistribute or modify it. The bundled ffmpeg is excluded from those terms, since it's under the GPL and its recipients may pass it on.

**What ships.** The build copies these into a `Licenses` folder next to the exe (`Dvc.Desktop.csproj`), so the published app and the installer carry them:

- `LICENSE.txt`: the repository's `LICENSE`.
- `THIRD-PARTY-NOTICES.txt`, written by hand: the FFmpeg notice (what the build contains, that it's GPL v2 or later, where its licence files are and where its source is published), then each component the app ships code from, with its licence and copyright, and the MIT licence text once at the end. ANGLE's BSD text is in full.
- `dotnet-runtime.txt`, `skiasharp-harfbuzzsharp.txt` and `communitytoolkit-mvvm.txt`: those packages' own third-party notices, copied unchanged from the NuGet packages (Microsoft.Extensions.Hosting's for .NET, since Microsoft.Extensions and the runtime come from the same repository).

The ffmpeg build's own licence files (the GPL v2, dav1d's and zlib's licences, `BUILDINFO.txt`) go in the `ffmpeg` folder with the exes; `Pack-Desktop.ps1` copies them there. The GPL also asks for the build's source to go with it: the release workflow attaches the `-source.tar` to every app release.

**The licences window.** **Licences** in the status bar (`MainWindow.OnShowLicences`) opens `LicencesWindow` as a modal dialog, with a tab each for `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt`, read from disk each time it opens (`LicenceFiles.Load`), so it shows exactly what was installed. A file that can't be read shows a sentence saying so instead. **Open folder** opens the `Licenses` folder in the file manager. The text is in a monospace font (`SelectableTextBlock.document`), since the files line their columns up with spaces.

**Keeping the notices complete.** `LicenceFilesTests.TheNoticesNameEveryPackageTheAppShips` reads the app's `Dvc.Desktop.deps.json` and fails if a package the app ships code from isn't named in `THIRD-PARTY-NOTICES.txt` (by its own name or a shorter prefix, such as "Avalonia" for `Avalonia.Win32`). When it fails after adding or upgrading a package, check the package's licence (its `.nuspec` and any licence or notices file in it) and add a section; a package with its own notices file gets that copied into `Licenses/`. Upgrading a package that's already listed means checking that its licence and copyright haven't changed, and refreshing a copied notices file.

## The queue

`QueueViewModel` holds the videos in an `ObservableCollection` in memory; nothing is saved, so the queue is gone when the app closes. Videos come from **Add videos** (`AddVideosCommand`, the picker, filtered by `VideoFileDefinitions.SupportedExtensions`), **Add folder** (`AddFolderCommand`, the folder picker, opening wherever the system last left it) or files and folders dropped on the window (`MainWindow.OnDrop`), and all three go through `AddVideos`. It skips unsupported extensions and a path already waiting or being compressed (compared ignoring case except on Linux), naming each in `Notice`, the queue's message banner. The notice names the first ten skipped files and counts the rest, since adding a folder again can skip hundreds. A path that's done or failed can be added again. Adding is only enabled, and dropping only accepted, once ffmpeg passed the check.

**Folders.** A folder adds the supported videos in it and its subfolders, sorted by full path (with the same comparer as the duplicate check), each then going through the same checks as a single file. Other files in a folder aren't named in the notice, since a folder of videos often holds photos and the like; a folder with no videos at all is ("Holiday (no videos in it)"), as is one that can't be read. The search (a `FileSystemEnumerable` with `RecurseSubdirectories` and `IgnoreInaccessible`) skips hidden and system files and subfolders it can't read. It doesn't go into symbolic links or junctions (a reparse point whose `LinkTarget` isn't null): .NET follows them by default, and measured, a junction pointing back up the tree made `Directory.EnumerateFiles` loop until it threw `PathTooLongException`. Other reparse-point folders, such as OneDrive's, are searched. It also leaves out:

- the app's own unfinished outputs (`OutputNaming.IsTemporaryFileName`), which end in `.mp4`;
- the videos in the output folder (`CompressionSettings.ResolvedOutputFolder`) when it's inside the added folder, as the default one is inside Videos, so adding Videos doesn't queue everything the app compressed before. Adding the output folder itself, or a folder inside it, still adds them.

The search runs on the UI thread, like the rest of `AddVideos`. A folder of a few hundred files takes milliseconds; dropping a whole drive would hold the window up until it's done, which isn't handled yet.

A video is `Waiting`, `Compressing`, `Done` or `Failed`. There's no cancelled state: a stopped video goes back to waiting, or is removed.

- **Running.** Adding never starts anything. **Start** (`StartCommand`, enabled once ffmpeg is ready, with videos waiting and the queue not running) starts `ProcessAsync`, which sets `IsRunning` and compresses the first waiting video, one at a time, until none are left or a pause takes effect. It looks the next video up after each one, so videos added or retried during a run join it. When the loop ends, `IsRunning` goes back to false, and anything added after that waits for Start again. `WhenIdleAsync` returns the loop's task.
- **Pause / Resume.** Pause sets `IsPausing`, which the loop checks between videos, so the current one always finishes. Resume clears it before it takes effect. Once the loop has ended, a paused queue is the same as one that hasn't started: Start carries on from the next waiting video. The toolbar shows one of Start (not running), Pause (running) and Resume (pausing).
- **Stop now** (`StopAsync`) sets `IsPausing`, cancels the current compression and waits for its cleanup; the loop then ends. The video goes back to `Waiting` in its place, which is ahead of every other waiting video, so it's first on the next Start, starting from scratch.
- **Remove** on a waiting or finished video takes it out of the list, as does the Delete key on the selected video (`RemoveSelectedCommand`). Removing the selected video selects the one that takes its place, or the new last one (`RemoveItem`), so Delete can be pressed again; Clear finished does the same. On the current video it cancels the compression with `_removeCurrentWhenStopped` set, so the cancellation removes the item instead of putting it back, and the loop moves on unless pausing.
- **Retry** moves a failed video to the end as waiting, probing it again if the probe was what failed. It's compressed in turn if the queue is running, and otherwise waits for Start. **Clear finished** removes done and failed videos.
- **Show in folder** on a done video (`ShowInFolderCommand`) shows its output (`QueueItemViewModel.OutputPath`) through `IFileManager`. If the file has gone since, or the file manager can't start, it says so in `Notice` instead.
- **Status bar.** `Summary` counts done and failed videos against the whole list ("Compressing clip.mov · 3 of 8 done · 1 failed"). With videos waiting and the queue not running, it asks for Start ("Click Start to compress 3 videos"), or says "Paused" if a pause or stop ended the run (`_wasPaused`, cleared by Start or once nothing is waiting).

**Probing on add.** Each added video is probed straight away in the background (`StartProbe`), at most two ffprobe runs at a time, so its resolution, duration, framerate and size (`QueueItemViewModel.SourceDetails`) show long before its turn. The probe's task is kept on the item (`QueueItemViewModel.SourceProbe`), and its compression awaits that same task rather than probing again; a video whose turn comes first just waits for it, and Stop now doesn't wait for it to finish. A probe that fails while the video is waiting marks it failed then and there; one that fails once the video's turn has come fails through its compression instead, so the two never both set the status. Probes only start once ffmpeg passed the check; becoming ready probes the waiting videos.

**Planning while waiting.** Each waiting video is planned (`CompressionRunner.Plan`) as soon as its probe succeeds, and again whenever the settings change (`SettingsStore.Changed`, raised by `Update` when the settings differ), on retry and after a stop puts it back, so its card shows what the current settings make of it before Start (`PlanWhileWaiting`): `EncodeSettings` and `Estimate`, joined on the card as `PlanDetails` ("CRF 22 (720p) · At most 48.3 MB"). A plan that fails (a `CompressionFailedException`, such as a file size too small for the video's length) shows its message as `PlanProblem`, in red, instead. The video stays waiting rather than failing up front, so changing the settings fixes it; if it's started anyway, it fails through its compression as before. Videos being compressed keep the plan they started with, and done or failed ones aren't planned again (a done video drops its estimate, since its size change says what happened).

`SizeEstimate.For` works only from the plan, with no sample encodes:

- File size: the target itself ("Under 10.0 MB"), unless the bitrate was lowered to the source's own (`VideoEncodingCalculator.CapAtSourceBitrate`), told apart by comparing the plan's bitrate with what the target allows (`BitrateFromTargetSize`). Then it's that bitrate plus the audio over the duration ("About 6.2 MB").
- Quality tier: the bitrate ceiling (`ConstantQualityEncode.MaxRateBps`) plus the audio over the duration, a limit rather than an estimate ("At most 48.3 MB"); real outputs usually come out well below it. The card's tooltip says so.
- A Custom CRF has no ceiling, and an unknown duration gives nothing to go on, so neither shows a size.

**Progress.** `CompressAsync` hands the runner a `Progress<EncodeProgress>`, created on the UI thread so reports arrive there. A report that arrives after its compression ended (checked by comparing the compression's cancellation source with the current one) is dropped. `QueueItemViewModel.ReportProgress` turns a report into the bar's value, `IsProgressKnown` (false gives a bar with no fixed end, for a source of unknown duration), the stage (`Phase`: "First pass", "Second pass", or "Correcting size" for a redone attempt) and the time remaining. The time remaining extrapolates from the elapsed time and fraction of the current attempt, measured from that attempt's start since a redo starts its fraction again from 0, and stays hidden for the first five seconds (`DisplayText.EstimateTimeRemaining`). The percentage is rounded but only reads 100% at the very end.

Each video goes through `CompressionRunner` in two steps. `ProbeAsync` re-checks the extension, since a name can be typed into the picker, failing with a `CompressionFailedException`; then probes the source and reads its size. `CompressAsync` then takes that `SourceVideo`:

1. Builds the request from the `CompressionSettings` it's given (the queue passes `SettingsStore.Current` as each video starts) and plans the encode with Core's `CompressionPlanner`, just like the API's worker. Planning is `CompressionRunner.Plan`, a pure static method, so the queue plans first, shows the plan on the card (`QueueItemViewModel.EncodeSettings`, written by `DisplayText.EncodeSettings`: "CRF 22 (720p)" or "≈ 2.4 Mbps (720p)") and passes the plan to `CompressAsync`; the overload without a plan plans for itself. A file size the planner can't encode (too small for the video's length) fails the video with the planner's message. Once done, a file-size video's card shows the bitrate the encode finally used (`CompressedVideo.VideoBitrateBps`, from Core's `CompressionResult`), lower than planned if it was redone to fit.
2. Creates the output folder if needed (`CompressionSettings.ResolvedOutputFolder`), creates an empty temporary file there, `<name>.<guid>.partial.mp4`, and encodes to it, passing progress reports through. It keeps `.mp4` because ffmpeg picks the container from the extension. Creating the file up front means a folder that can't be written to fails with a `CompressionFailedException` saying so, as does one that can't be created (an unplugged drive), instead of ffmpeg's raw output; ffmpeg overwrites the empty file. The runner holds the file open until the encode is done, with read access, sharing reading and writing but not deleting, so ffmpeg can write it but another copy of the app sweeping for leftovers can't delete it (see "Killed outright").
3. On success, the runner lets go of the file and `OutputNaming.MoveToFreeName` moves it to `<name>.mp4`, or the first free `<name> (n).mp4`. It skips any existing file or folder, and moves with `overwrite: false`, so a file created between the check and the move is skipped too rather than replaced. That also covers a source that sits in the output folder already. The final name is chosen after the encode, not before, so nothing reserves a name during a long encode.
4. On any failure or cancellation, lets go of the temporary file, deletes it and rethrows.
5. Once the output has its final name, moves the source to the Recycle Bin if the settings ask for it (see "Recycling originals").

**Recycling originals.** With `CompressionSettings.RecycleOriginals` on (off by default), the runner hands the source to `IRecycleBin` once the compressed video is saved, and `CompressedVideo.OriginalRecycled` says whether it went. It's never deleted outright by the app, so a wrong setting can always be undone from the Recycle Bin. The source is kept, with a warning in `CompressedVideo.Warnings` saying why, when:

- the compressed video isn't smaller than the source (the size measured when it was probed), since replacing it would save nothing;
- `RecycleBin` reports `NoRecycleBin`: Windows recycles only files on fixed drives and deletes the rest outright, so a path starting with `\\` (a network share, or an extended-length path) or on a drive that isn't `DriveType.Fixed` (a mapped network drive, a USB stick) is left alone, as it is on any other system or in a 32-bit process;
- the shell's operation fails (`Failed`), such as for a file open in another program.

A source that's gone by then needs no warning. `RecycleBin` calls `SHFileOperationW` with `FOF_ALLOWUNDO` (recycle), and `FOF_NOCONFIRMATION`, `FOF_SILENT` and `FOF_NOERRORUI`, so no window appears while the queue runs unattended. With those flags Windows still deletes outright, without asking, a file bigger than the Recycle Bin's size limit, or any file when the user set the Recycle Bin to delete straight away; the README says so. Telling those apart beforehand would mean reading the Recycle Bin's per-volume settings from the registry, or `IFileOperation` with a progress sink, and wasn't worth it for now. Recycling is synchronous and on the UI thread, since moving a file to the Recycle Bin on a fixed drive is a rename. Measured: a file recycled through `RecycleBin` showed up in the Recycle Bin with its original folder.

**Output folder.** The output folder is a setting (`CompressionSettings.OutputFolder`, see "Settings"), so it's read as each video starts like the rest. Null means the default, `CompressionSettings.DefaultOutputFolder`: `Dynamic Video Compressor` under `Environment.SpecialFolder.MyVideos`, falling back to `~/Videos` where that's empty (a Linux desktop without XDG user directories). Storing null rather than the default's path keeps following the Videos folder if it moves. A saved folder that no longer exists is kept, and created again when a video is saved there.

`FileManager` opens folders with Avalonia's launcher (`TopLevel.Launcher`). Showing a file selected only works in Explorer, so on Windows it runs `explorer.exe /select,"<path>"`, and elsewhere it opens the file's folder. Tests use fakes for it and the folder picker, and give their own output folder in the settings (`TestSettings.SavingTo`), so nothing lands in the real Videos folder.

**Outcome text.** A done video's `QueueItemViewModel.SizeChange` compares the output's size with the source's ("45.2 MB → 12.1 MB, 73% smaller", or "… 20% larger than the original"), and its `QueueItemViewModel.Details` is "Saved to <path>", then "Moved the original to the Recycle Bin." if it was, plus any warnings; a failed one's `Details` is the reason. Sizes use 1024-based units labelled KB/MB/GB, as Windows Explorer does, and all numbers are formatted the same on every locale since the text is English. The reason follows the API worker's rule: a `CompressionFailedException`'s message as-is, anything else a generic message, with the full exception logged either way.

## Settings

One set of settings applies to the whole queue. The queue reads `SettingsStore.Current` when each video starts, before it waits for that video's probe, so a change applies to every video still waiting and not to the one being compressed. The tooltip on the panel's title says so.

**The model.** `CompressionSettings` is an immutable record: `Method` (`CompressionMethod.FileSize` or `Quality`), `TargetSizeMb`, `Quality` (a tier name, or `CustomQuality`, "Custom"), `CustomCrf`, `MaxShortSide` and `MaxFps` (null for the source's own), `EncoderPreset`, `OutputFolder` (null for the default folder) and `RecycleOriginals`. The defaults aim for 10 MB, the method most desktop users want (fitting an upload limit), with the short side capped at 1080 and fps at 30 and preset `slow`; the tier, when Quality is picked, defaults to `Balanced`. The encoding caps and preset match the API's shipped defaults, but the method doesn't: the API defaults to a quality tier. `CreateRequest` builds Core's `CompressionRequest`:

- Resolution and framerate always go in as caps (`DefaultMaxShortSide`, `DefaultMaxFps`), never as the exact `ShortSide`/`Fps`. Core honours an exact value as-is, upscaling included, while a desktop user picking "1080p" means "no bigger than 1080p". Null means no cap.
- The choices on offer are `ShortSideCaps` (every short side in `ResolutionDefinitions.ShortSides`, largest first) and `FpsCaps` (60, 30, 24).
- The File size method sends `TargetSizeBytes`, and Quality sends `QualityPreference`, or `Crf` (`CustomCrf`, default 23, Balanced's CRF at 1080p) when the quality is Custom (`IsCustomQuality`). Core uses a CRF set that way exactly: unlike a tier's CRF, it isn't shifted to suit the output resolution, and it gets no bitrate ceiling. MB are 1024 × 1024 bytes (`BytesPerMb`), matching how the app shows sizes. Each method's value is kept while the other is in use, so switching back restores it. `TwoPass` is always on, the engine's usual choice; it isn't a setting.

**The file.** `SettingsStore` loads `%AppData%\Dynamic Video Compressor\settings.json` (`Environment.SpecialFolder.ApplicationData`) once, when it's created, and `Update` writes the whole record whenever a setting changes. It writes a `.tmp` file beside it and moves that over the file, so a crash mid-write can't leave half a file. A failed write is logged and the settings still apply for the session. The JSON uses camelCase names, the method is written by name (`"method": "fileSize"`), and the computed `TargetSizeBytes` and `ResolvedOutputFolder` are left out.

Loading never fails: `SettingsStore.Parse` reads each property on its own from a `JsonObject` instead of deserializing the record, so one bad value doesn't throw away the rest.

- A missing file means a first run, and gives the defaults silently. An unreadable file, text that isn't JSON, or JSON that isn't an object also gives the defaults, and the read failure is logged.
- A missing property, a value of the wrong type, or a value no longer on offer (an unknown tier or preset, a cap not in the lists, a size out of range, an output folder that isn't a full path) gets that setting's default. Whether the output folder exists isn't checked, since its drive may only be unplugged for now.
- For the caps, an explicit `null` is a valid value, meaning the source's own, so it's told apart from a missing property.
- Tier and preset names are matched ignoring case and stored as the definitions spell them; `quality` also accepts Custom. `customCrf` must be a whole number in Core's range (`EncoderPresetDefinitions.MinCrf`–`MaxCrf`).
- The method is read from `method`, by name, ignoring case. Versions up to 0.3 stored a check box instead, `aimForFileSize`, and always wrote it, so when `method` is missing or invalid, `aimForFileSize` decides (true for File size, false for Quality), and only then the default. A user who updates keeps the method they had, so only first runs get File size.

**The panel.** `SettingsViewModel` offers each setting as a list of `SettingOption<T>` (value, label, description). `ToString` returns the label, so a `ComboBox` shows it without a template, which sidesteps compiled bindings on a generic type. Tier labels come from splitting the tier names, plus each tier's CRF at 1080p ("SmallerSize" becomes "Smaller size · CRF 26 at 1080p"), and the list ends with "Custom CRF", which shows a CRF box (`IsCustomQuality`, `CustomCrf`); an empty, fractional or out-of-range CRF keeps the last valid one. The tier and preset descriptions are the app's own, shorter than the definitions' (which the API serves), falling back to those for any tier or preset the app doesn't know. Resolution and framerate choices are listed by the value alone ("1080p", "30 fps"), and the closed list shows a picked cap as a limit ("Up to 1080p"): its `SelectedLabel`, through a `SelectionBoxItemTemplate` set by the same `ComboBox.described` style. That keeps "Up to" off every line of the open list, and leaves room for a later choice to force a resolution or framerate, which would drop it. Every change saves at once through `SettingsStore.Update`. While the saved settings are being applied to the choices (on load and on reset), an `_applying` flag stops those changes from saving straight back. A list reporting nothing picked, which a `ComboBox` can do briefly, and an empty or out-of-range MB box both keep that setting as it was. **Reset to defaults** is enabled only while the settings differ from the defaults, and resets the output folder too. The panel has two sections, each headed by a line above it (`Border.sectionHeader`), inside the panel's padding like the settings. The panel has no padding at the top (`SettingsPadding`), so the first section's line sits right under the title, level with the toolbar's lower edge. While there are settings out of view above or below, a soft shadow fades in over that edge (`Border.scrollShadow`, a gradient from `ScrollShadowTopBrush` or `ScrollShadowBottomBrush`, darker in the dark theme). It's drawn over the scrolling area without taking clicks, and `SettingsView` shows each one (the `shown` class) from the scroll position on every `ScrollChanged`, which also fires when the panel or its contents change size, such as the window being resized or Advanced opening. **Compression** starts with the method switch, two option buttons (`RadioButton.segment`, drawn as toggle buttons) bound to `IsFileSizeMethod` and `IsQualityMethod`. Setting either to true switches the method, and setting it to false is ignored, which is what an option button reports for the one switched away from. Only the method in use has its setting shown (the MB box, or the tier list), the other hidden rather than greyed out. Resolution and framerate follow, for both methods, then the preset under an "Advanced" expander. **Output** holds Save to and Original videos.

**Original videos** is a check box for `RecycleOriginals`, its tooltip saying when an original is kept anyway.

The output folder ("Save to") is shown as its full path (`SettingsViewModel.OutputFolder`), since it's the setting most likely to change from one batch to the next. **Change…** opens the folder picker in the current folder; picking the default folder stores null, so **Use default** doesn't stay enabled for it. **Open** creates the folder if it doesn't exist yet, since only an existing folder opens, and shows why under the folder (`OutputFolderMessage`) if that or opening fails.

## Closing with work left

Without help, ffmpeg would keep running after the app exits and leave the partial file behind, and the queue would be lost without warning. If `QueueViewModel.CloseWarning` isn't null (a video is waiting or being compressed), `MainWindow.OnClosing` cancels the close and shows `ConfirmDialog` with that warning. **Keep open** is the highlighted button and what Escape picks. On **Close anyway** it awaits `QueueViewModel.StopAsync` (which cancels the compression and waits for its cleanup), then closes again. A second close request while the dialog is up is ignored. Closing with only finished videos doesn't ask.

Cancelling makes FFMpegCore kill ffmpeg and throw `OperationCanceledException` straight away, before the process has fully exited (measured: it's gone about 60-80ms later). So the temporary file's delete retries for up to five seconds in case ffmpeg still holds it. Any exception after a cancel counts as the cancel, as in the API worker.

## Killed outright

A hard kill (`Stop-Process -Force`, `taskkill /F`, Task Manager's Details tab) or a crash skips the close handling above. Two things cover it on Windows; macOS and Linux have neither yet.

**ffmpeg ends with the app.** Before Avalonia starts, `Program.Main` calls `KillOnCloseJob.AddCurrentProcess`, which puts the app's own process in a new job object with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`. Every process the app starts afterwards (ffmpeg, ffprobe, the startup check's runs) starts inside the job. The job's only handle is held in a static field and never closed, since closing it would kill the app itself. Windows closes it when the process ends, however it ends, and that kills whatever is still in the job. Measured with a real encode: ffmpeg is gone within a second of `Stop-Process -Force`, where without the job it carried on and finished. A process can be in nested jobs on Windows 8 and later, so this works when a parent (Visual Studio, a terminal) already put the app in a job. If Windows refuses, the failure goes to the trace output (the host's logging doesn't exist yet) and the app carries on without it.

The job also takes in processes the app only launches, such as `explorer.exe /select` from Show in folder. That one hands the request to the running Explorer and exits straight away, so the window it opens isn't in the job.

**Leftover files are swept at the next start.** A killed encode still leaves its truncated `.partial.mp4` behind. At startup, `App` runs `CompressionRunner.DeleteLeftoverFiles` on the output folder in the settings, on a background thread so a slow drive can't hold up the window. It deletes only files whose names `OutputNaming.IsTemporaryFileName` recognises (exactly the pattern `TemporaryFileName` writes, so nothing the app didn't name itself), and never throws. Folders used before the current one aren't swept.

A second copy of the app may be compressing to that folder, so a file that can't be deleted because it's open is skipped. That relies on Windows refusing to delete an open file, which is why the sweep only runs on Windows. ffmpeg only has the file open while it writes it, not during the first of two passes or between attempts, so the runner holds it open for the whole compression (step 2 under "The queue"). The alternatives were allowing a single instance, which changes what launching the app twice does, and only deleting files older than some age, which leaves a fresh leftover until it's old enough.

## Installing and updating

The app is installed and updated with Velopack (the `Velopack` package, plus its `vpk` command-line tool, pinned to the same version in the repository's `dotnet-tools.json`).

**What gets installed.** `Setup.exe` installs per user into `%LocalAppData%\DynamicVideoCompressor` (the pack ID), with no admin rights and no wizard: the app in `current\`, Velopack's `Update.exe` beside it, downloaded packages in `packages\`, Desktop and Start menu shortcuts, and an entry in Installed apps. `current\` holds the self-contained app, its `ffmpeg` folder (see "ffmpeg check") and its `Licenses` folder. Settings (`%AppData%`) and compressed videos are outside the install folder, so updates don't touch them, and uninstalling keeps them (checked).

**Startup.** `VelopackApp.Build().Run()` is the first line of `Program.Main`. Velopack starts the app with arguments of its own while installing, updating and uninstalling it, and `Run` handles those and exits, so none of them reach Avalonia. It also installs an update that was downloaded but not installed yet (`SetAutoApplyOnStartup`, on by default), before the job object exists.

**Checking for updates.** `App` starts `MainWindowViewModel.CheckForUpdateAsync` in the background after the ffmpeg check, once per start. It calls `VelopackUpdater.DownloadNewerVersionAsync`:

- Run from source, `UpdateManager.IsInstalled` is false, and it does nothing, without going online.
- Installed, it asks GitHub's API for the repository's releases (`GithubSource`, no token, so at most 60 requests an hour per IP; one per start is far below that), skipping pre-releases, which is what the ffmpeg builds are published as. A newer release is downloaded straight away: the delta package if there's one from the installed version, otherwise the full one.
- Any failure (offline, rate-limited, a bad download) is logged and returns null; the next start tries again.

Once it's downloaded, `UpdateVersion` is set and the window shows a banner (`Border.info`): "Version X is ready. Restart to update now, or it's installed the next time the app starts." with **Restart now**.

**Restarting into it.** `MainWindow.OnRestartToUpdate` asks first if `QueueViewModel.CloseWarning` isn't null, in a `ConfirmDialog` ("Restart anyway" / "Keep working", the warning prefixed with "Updating closes the app and starts it again."), then awaits `QueueViewModel.StopAsync`, so ffmpeg is killed and the unfinished file deleted. Then `VelopackUpdater.InstallAndRestart` calls `UpdateManager.ApplyUpdatesAndRestart`, which starts `Update.exe` and ends the app at once; `Update.exe` waits for it to exit, swaps the new version into `current\` and starts it.

**The updater and the job object.** The app's job kills every process the app started when the app ends (see "Killed outright"), and `Update.exe` is one of them. Measured: without help, the app exited, `Update.exe` died with it, and nothing was installed until the next start applied it (the startup path above). So `InstallAndRestart` first calls `KillOnCloseJob.LetNewProcessesOutliveTheApp`, which adds `JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK` to the job's limits, so processes started from then on aren't in the job. ffmpeg, if it were still running, would stay in it, but the queue was stopped first. With it, `Update.exe` installed the update and started the new version, which puts itself in a job of its own. If Windows refuses to change the job, that's logged and the restart goes ahead; the update then installs at the next start.

**Packaging.** `build/desktop/Pack-Desktop.ps1` builds a release into `build/desktop/out` (git-ignored):

1. `dotnet publish -c Release -r win-x64 --self-contained`, so the installed app needs no .NET of its own. `vpk pack` leaves `.pdb` files out by default, which drops about half of a self-contained publish (the native libraries' symbols).
2. It downloads the ffmpeg build named by `-FfmpegRelease` (`ffmpeg/<version>-<revision>` in this repository's Releases), checks it against that release's `SHA256SUMS`, and copies `ffmpeg.exe`, `ffprobe.exe`, the licence files and `BUILDINFO.txt` into the published `ffmpeg` folder. `-FfmpegZip` takes a local zip instead.
3. `dotnet vpk pack` with the pack ID `DynamicVideoCompressor`, the title "Dynamic Video Compressor", `--runtime win-x64`, `--noPortable` (the app is only meant to be installed), and the version MinVer stamped on the exe (without the `+<commit>` part). The output is `DynamicVideoCompressor-win-Setup.exe`, `DynamicVideoCompressor-<version>-full.nupkg`, `releases.win.json` (what the updater reads), `assets.win.json` and `RELEASES`. When the releases folder already holds an earlier full package, vpk also makes a `-delta.nupkg` from it.

A full package is about 81 MB and `Setup.exe` about 88 MB. A delta between two builds of the same code was 88 KB. There's no app icon yet (vpk's `--icon`).

**Releasing.** `.github/workflows/desktop-release.yml` runs when a `desktop/vX.Y.Z` tag is pushed:

1. **pack** (Windows, read-only token): checks out the full history (MinVer needs the tags), fails straight away if `build/desktop/release-notes/X.Y.Z.md` is missing, runs `dotnet test`, then `vpk download github` to fetch the latest published release's full package (nothing before the first release), so `Pack-Desktop.ps1` makes a delta from it. It fails if the version MinVer stamped doesn't match the tag, and keeps the releases folder as an artifact.
2. **publish** (write token): `vpk upload github` creates the release for the tag as a draft, named "Dynamic Video Compressor X.Y.Z", with `Setup.exe`, the packages and `releases.win.json`. A version with a pre-release part (`X.Y.Z-rc.1`) is marked as a pre-release, which installed copies skip. It then attaches the bundled ffmpeg's `-source.tar` (from the `ffmpeg/<...>` release named in `build/desktop/ffmpeg-release.txt`, the same file `Pack-Desktop.ps1` reads), `LICENSE.txt` and `THIRD-PARTY-NOTICES.txt`, sets the notes from the release-notes file, and publishes it. Installed copies only see published releases, so none picks the draft up half-uploaded.

A pull request that changes `build/desktop/`, `dotnet-tools.json` or the workflow runs the pack job only, and keeps its output as an artifact for 7 days.

To release: write `build/desktop/release-notes/X.Y.Z.md` for users (what's new, in their words, explaining only what they need) and merge it, then tag `main` with an annotated `desktop/vX.Y.Z` and push the tag. Changing the bundled ffmpeg means publishing a new `ffmpeg/<...>` release first (see "Bundled ffmpeg build") and updating `ffmpeg-release.txt`.

**Trying an update locally.** `-Version` builds a chosen version (`-p:MinVerVersionOverride`) instead of MinVer's, and `VelopackUpdater` takes releases from the folder or URL in the environment variable `DVC_UPDATE_SOURCE` instead of GitHub, so an update can be tried without publishing anything:

1. Run `Pack-Desktop.ps1 -Version 0.9.0-test.1` and keep a copy of its `Setup.exe` (the next pack overwrites it), then `Pack-Desktop.ps1 -Version 0.9.0-test.2` into the same output folder.
2. Install with the first `Setup.exe` (`--silent` skips the splash).
3. Start `%LocalAppData%\DynamicVideoCompressor\current\Dvc.Desktop.exe` with `DVC_UPDATE_SOURCE` set to `build\desktop\out\releases`; the banner offers the second version.
4. Uninstall with `Update.exe --silent --uninstall`, or from Installed apps.

Checked that way: installing, updating from the banner (also with a video compressing, through the question), settings kept, the job object killing ffmpeg on a hard kill and the sweep deleting its leftover in the updated copy, and uninstalling (install folder, shortcuts and uninstall entry gone, settings kept).

## Comments

The root `CLAUDE.md`'s comment rules apply. `///` goes on the public members of `Services/` and `ViewModels/`. Views and `App` use ordinary `//` comments.

## Tests

`tests/Dvc.Desktop.Tests` needs no ffmpeg. It covers:

- `FfmpegLocation.Find`: an `ffmpeg` folder next to the app (with or without the exes in it), none, and a file of that name. `FfmpegCheck.HasEncoder`'s parsing, and `FfmpegCheck.CheckAsync` and `MainWindowViewModel.CheckFfmpegAsync` with missing executables on PATH, missing bundled ones, and (on Windows) bundled files that aren't programs, including which advice each gets. The working-ffmpeg path depends on the machine, so it isn't tested, and neither is `App` setting FFMpegCore's folder.
- `OutputNaming`: the extension change, collision numbering, never overwriting, in a temporary folder, and which names count as temporary.
- `CompressionRunner` and `QueueViewModel`, with a fake `IVideoCompressionService` (`TestSupport.cs`) whose probe returns a fixed source, fails, or holds until released, and whose encode writes a partial file, reports set progress, and then succeeds, throws, or holds until released or cancelled: naming, cleanup on failure and cancellation, waiting for Start, processing order, videos added during and after a run, the commands' states, pause and resume, stop now, remove, retry, clear finished, skipped files (and a long list of them cut short), adding folders (subfolders and order, other files, a folder with no videos, the app's unfinished outputs, a folder holding the output folder and the output folder itself, a link back up the tree, videos already queued, and Add folder through `FakeFolderPicker`), failure messages, the close warning, probing on add (details, failing on add, waiting for a slow probe, probing once), progress reaching the item, the size change, settings and the output folder being read as each video starts, even if it then waits for its probe (the fake records each plan), a file size too small to encode, an output folder that can't be created or written to, the source's own folder, recycling originals (recycled once saved, kept with the reason when the output isn't smaller, there's no Recycle Bin or it fails, kept when the encode fails, a source gone in the meantime, and the done video's text, with `FakeRecycleBin` in `TestSupport.cs` standing in so tests never fill the real Recycle Bin), planning waiting videos (on probing, on a settings change, a file size too small shown before Start and cleared once it fits, done videos left alone, a video being compressed keeping its plan, a stopped one planned again), the encode settings on the card (while compressing, a tier's CRF at the output resolution, a custom CRF encoded as set, the planned bitrate and the one an encode finally used), the leftover sweep (only the app's temporary files, a missing folder, an open file, and a running compression's file, which then finishes), and Show in folder (shown, the file gone, the file manager failing). Tests give the queue a `SettingsStore` over a temporary file (`TestSettings.Store`).
- `CompressionSettings`: the defaults, the request each choice builds, including the file-size mode, and the output folder.
- `SettingsStore`: the save and load round trip, `Changed` raised only for a real change, the JSON written, a failed write, a missing file, corrupt files, invalid values falling back one at a time, missing properties, explicit null caps, case-insensitive names, the method by name and from the earlier check box (and which wins), and output folders that aren't full paths or no longer exist.
- `SettingsViewModel`: the choices and their labels, showing saved settings, saving on change, the tier labels, Custom showing the CRF box and saving it, an empty or invalid CRF, the method switch (the default, which settings show, unpicking, each method's value surviving a switch and a restart), an empty or invalid MB box, Reset to defaults, and the output folder (Change…, cancelling, picking the default, Use default, and Open, including a folder that can't be created). Everything up to a held probe or encode runs synchronously, so most tests need no waiting; tests that release or cancel one, or wait for a progress report (`Progress<T>` posts to the thread pool without a UI thread), poll with `Wait.UntilAsync`.
- `QueueItemViewModel.ReportProgress`: percentages, stages, unknown duration and the time remaining, including after a redo.
- `DisplayText`: file sizes, durations, source details, size changes, the time remaining, bitrates, resolution names, the encode settings shown on a card and size estimates.
- `QueueViewModel`'s selection: Delete removing the selected video and selecting the next, the last, none in an empty queue, another video's removal leaving it, the selected video removed while compressing, and Clear finished.
- `SizeEstimate`: a file size, one capped at the source's bitrate, a tier's limit with and without audio, a Custom CRF and an unknown duration.
- `LicenceFiles` and `LicencesViewModel`: reading both files, missing files, the files the build ships, every shipped package named in the notices, and Open folder (opened, a missing folder, the file manager failing).
- `AppVersion`: leaving out build metadata, a missing version, and that the build's own version is a plain semantic version.
- `MainWindowViewModel`'s update banner: a newer release offered, none, and handing over to the updater (`FakeAppUpdater` in `TestSupport.cs`).
- `RecycleBin`: a missing file fails and a network share is left alone (both Windows only), and other systems leave the file alone. No test moves a file to the real Recycle Bin.
- `KillOnCloseJob`: closing a job kills the processes in it, and only those, and `LetNewProcessesOutlive` leaves processes already in it there, with `ping.exe` as a long-running process. Tests of Windows-only behaviour use `[WindowsFact]` (`TestSupport.cs`), which skips them elsewhere. No test puts the test process itself in a job, since closing that job would kill the test run.

The real encode, recycling a real file, `SettingHeading` and the tooltips, the scroll shadows, the tabs, the splitter and the settings column's width, the selected card's actions, the file and folder pickers, Explorer and the launcher, drag and drop, the views (including the settings panel's bindings), the close confirmation, the app's own job (a hard kill mid-encode) and the startup sweep's wiring aren't covered by tests; check them by hand.
