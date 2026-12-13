# LuminaUI.Video

Independent Avalonia video control with Windows, Android, Linux, macOS and iOS backends. No VibeMusic dependency, bundled decoder, native player view, or separate audio output is used. Linux calls the separately installed `libmpv` runtime directly via P/Invoke.

## Build and run

Requires .NET 11 SDK. Windows playback additionally requires Windows 10 19041 or newer, a working Direct3D 11 hardware device, and the codecs installed on the machine. Apple targets require the matching .NET iOS/macOS workload and Xcode. From the repository root:

```powershell
dotnet build demo\LuminaUI.Video.Demo\LuminaUI.Video.Demo.csproj
dotnet run --project demo\LuminaUI.Video.Demo\LuminaUI.Video.Demo.csproj
dotnet test tests\LuminaUI.Video.Tests\LuminaUI.Video.Tests.csproj
```

Choose a local file with **Open file**, or use **Open link** to enter an absolute HTTP/HTTPS URL or file path. The example uses `VideoPlayerControl` for the floating playback controls. Its fullscreen button and F11 toggle fullscreen; Escape exits it. A small public CC0 sample is [MDN flower.mp4](https://interactive-examples.mdn.mozilla.net/media/cc0-videos/flower.mp4); no media is bundled.

The existing LuminaUI desktop demo also includes the player under **Components → Video Player**:

```powershell
dotnet run --project demo\LuminaUI.Demo.Desktop\LuminaUI.Demo.Desktop.csproj
```

The Android demo can be built with the .NET Android workload and deployed to an Android 7.0/API 24 or later device:

```powershell
dotnet build demo\LuminaUI.Demo.Android\LuminaUI.Demo.Android.csproj
dotnet build demo\LuminaUI.Demo.Android\LuminaUI.Demo.Android.csproj -t:Run
```

The iOS demo requires the .NET iOS workload, iOS 15 or later, and a compatible Xcode:

```powershell
dotnet build demo\LuminaUI.Demo.iOS\LuminaUI.Demo.iOS.csproj
dotnet build demo\LuminaUI.Demo.iOS\LuminaUI.Demo.iOS.csproj -t:Run
```

Windows, Linux, macOS, Android and iOS hosts inject their respective backends; other demo hosts show an unsupported-platform message. Linux requires `libmpv` installed from the distribution (for example, `sudo apt install libmpv2` on Ubuntu 24.04). The .NET package does not install or bundle `libmpv`. Missing or incompatible `libmpv` reports an installation error. Run the desktop demo on Linux with `dotnet run --project demo/LuminaUI.Demo.Desktop/LuminaUI.Demo.Desktop.csproj`.

The desktop target defaults to Windows when building on Windows without a runtime identifier, and follows an explicit `-r` target when cross-publishing. For a framework-dependent non-Windows build on Windows, specify `-p:LuminaDemoPortable=true`. The page displays the rendering path, recreates the player after navigation, and hides the surrounding shell while the video is fullscreen. Android Back exits fullscreen; backgrounding the demo pauses playback.

## Using the control

Install the single `LuminaUI.Video` NuGet package in each project that uses the video API. Its dependencies select the shared controls plus the Windows backend for `net11.0-windows10.0.19041.0` or later, the Android backend for `net11.0-android` (Android API 24 minimum on the device), or the Apple backend for `net11.0-ios` and `net11.0-macos`. With .NET 11.0.100 the Android target is normalized to `net11.0-android37.0` for NuGet asset selection; an explicitly lower Android target does not get the Android backend. A platform-neutral `net11.0` target receives the managed Linux backend (with no extra third-party NuGet dependencies) as well as the shared controls: NuGet cannot distinguish Linux from other operating systems by TFM alone. This does not bundle native `libmpv`, and the Linux player refuses to run on other platforms. Windows, Android, iOS and macOS hosts must target their platform-specific TFM to get the corresponding backend. Selecting a Windows runtime identifier alone does not turn a `net11.0` target into a Windows-specific target.

The package installs the appropriate backend, but does not automatically create or register a player. Construct `WindowsVideoPlayer`, `AndroidVideoPlayer`, `LinuxVideoPlayer` or `AppleVideoPlayer` in the matching host, then pass it to shared UI code as `IVideoPlayer`. Construct the player and view on the Avalonia UI thread, assign the player to `VideoView.Player`, subscribe to `Error` before assigning `Source`, and call `Play`. `Source` is an absolute file, HTTP or HTTPS `Uri`; `Volume` is between 0 and 1. `State`, `Position`, `Duration`, `BufferingProgress`, `Volume`, `IsMuted` and `Source` notify via `INotifyPropertyChanged`. `Opened`, `Ended` and `Error` are UI-thread events. Commands, properties, event handlers and disposal must all run on the UI thread.

On Android the source also accepts Android `content://` URIs granted by the system file picker. The host needs Internet permission for network playback and must pause or dispose the player when its activity backgrounds. Android normally blocks cleartext HTTP: the demo explicitly permits it for user-supplied URLs, which are unencrypted; other hosts should decide whether to opt in via their network security policy. The Android backend has no CPU rendering fallback: if the Avalonia compositor cannot initialize a compatible OpenGL context, it reports an error.

The package is not published yet. To build a local feed, pack `src\LuminaUI\LuminaUI.csproj`, `src\LuminaUI.Video\LuminaUI.Video.csproj`, each platform backend project, and `src\LuminaUI.Video.Package\LuminaUI.Video.Package.csproj` with the same version and output directory. All seven packages must be available to the feed: `LuminaUI.Video` is the entry package, while `LuminaUI.Video.Core` and the platform packages are its dependencies. The `tests\LuminaUI.Video.Package.Smoke` project builds against that feed using only the entry package; set `LuminaUIVersion` to the packed version and `RestoreAdditionalProjectSources` to the feed directory.

`VideoView` **owns** its player: replacing `Player` or detaching the view disposes the previous player and clears it on detach. `VideoPlayerControl` has the same ownership contract; use either control, not both with the same player. Create a new player when reattaching. If a player is created but never assigned to a view, its creator must dispose it. `Frame` is borrowed: consumers must not dispose or retain it after a frame/source change. It is null on the GPU path; use `VideoView` rather than `Frame` to display video. Unsupported pause/seek/stop operations throw `NotSupportedException`; missing/invalid sources and asynchronous player failures raise `Error` and set `Failed`.

`VideoPlayerControl` combines `VideoView` with an icon-based Avalonia overlay for play/pause, stop, seeking, volume and mute. It references LuminaUI for its playback sliders and live backdrop blur; these controls render without requiring the host to register a LuminaUI theme. During playback the frosted card hides after three seconds of inactivity, including when a pointer-focused button retains focus; movement or a tap reveals it again. It remains visible when paused or playback has ended, and keyboard navigation and active seeking keep it visible. In narrow layouts the volume slider and then the stop button are hidden; mute and other controls remain available. Its `Error` event reports player errors and failed control actions. The host must handle `FullScreenRequested` and update `IsFullScreen`; the button is disabled without a handler. The demo changes the existing window's state and hides its source controls while fullscreen, then restores the previous window state. This avoids reparenting or disposing the active player; embedded applications must decide how to make their own video area fill their window.

## Architecture and limitations

Windows `MediaPlayer` handles decode, audio and clock. Frame-server notifications are coalesced to one pending flag; an Avalonia UI timer submits the latest frame at approximately 30 Hz. When the compositor supports D3D11 global shared handles, keyed-mutex synchronization and a matching adapter, the player copies to a regular D3D11 texture and then to a shared texture imported into an Avalonia composition surface. At most one compositor update is in flight. The surface belongs to `VideoView` in the Avalonia tree, not a native player window.

If [composition GPU interop](https://docs.avaloniaui.net/api/avalonia/rendering/composition/icompositiongpuinterop) is unavailable, the adapter cannot be identified or does not match, or GPU import/update fails, the player falls back to a reusable CPU-readable staging texture and Avalonia `WriteableBitmap`. `WindowsVideoPlayer.RenderingMode` notifies changes and includes the fallback reason; the demo displays it. The fallback's UI-thread readback may cause stutter at high resolutions. Neither path is zero-copy or proves hardware decoding. Playback's clock remains authoritative, but display latency and audio/video synchronization have not been measured. Device-loss recovery, HDR, protected/DRM video, pixel-aspect-ratio metadata, rotation metadata, live streams and hardware-decoder selection are not supported or verified. Formats and network behavior depend on Windows and installed codecs; no H.264/H.265 guarantee is made.

Android uses Media3 ExoPlayer with the platform codecs, audio output, audio focus and playback clock. A `SurfaceTexture` receives video frames; an Avalonia `OpenGlControlBase` samples its external texture into an Avalonia-managed framebuffer and composes it in the visual tree. Frame callbacks are coalesced, and the renderer honors source dimensions and pixel aspect ratio. No CPU frame readback or native video view is used by this path. It still renders into an intermediate framebuffer, and neither hardware decoding nor zero-copy is established. Player and GL resources are released on visual detach; OpenGL context loss is reported, not silently treated as successful playback. Android codec, content URI access, cleartext policy and OpenGL support vary by device. DRM, HDR, live streams, rotation metadata, arbitrary transformations, context-loss recovery and long-running resource behavior remain unverified.

Linux calls the system-installed `libmpv` (`libmpv.so.2` / `libmpv.so.1`) directly via P/Invoke with no extra third-party NuGet dependencies. `mpv` supplies decoding, audio output, and the playback clock. When attached to a GPU-backed Avalonia window, `LinuxVideoVisual` renders via libmpv's OpenGL render API (`MPV_RENDER_API_TYPE_OPENGL`) into an `OpenGlControlBase` framebuffer with `hwdec=auto-safe` hardware decoding (VA-API / NVDEC where available). On headless or non-OpenGL hosts, it automatically falls back to libmpv's software render API (`MPV_RENDER_API_TYPE_SW`), writing directly into a reusable `WriteableBitmap` (capped at 8192×8192 and 128 MiB). Native codec libraries are provided by the host Linux distribution and are not bundled by this project.

Apple uses AVFoundation (`AVPlayer` + `AVPlayerItemVideoOutput`) for decode, audio and playback timing on both iOS and macOS, implementing `IVisualVideoPlayer` with `AppleVideoVisual`. When hosted in `VideoView` on Avalonia's Skia Metal backend, `AppleVideoVisual` leases Skia's `GRContext` and `SKCanvas` inside an `ICustomDrawOperation` and wraps each `CVPixelBuffer` directly through `CVMetalTextureCache` into `GRBackendTexture` / `SKImage`—avoiding CPU pixel readback, intermediate FBO copies, and `ICompositionGpuInterop` shared-event round-trips on both macOS and iOS. By default it requests hardware-native NV12 (`420v`) frames and converts Y/CbCr via a cached SkSL shader honoring BT.601/BT.709/BT.2020 and video/full range; if NV12 texture wrapping is unavailable (or `LUMINA_APPLE_PIXEL_FORMAT=bgra` is set), it falls back to direct Skia Metal BGRA (`32BGRA`), and if Skia Metal is unavailable (or `LUMINA_APPLE_FORCE_CPU=1` is set), it falls back to a reusable CPU `WriteableBitmap`. Frame pulling is driven by `TopLevel.RequestAnimationFrame` (display VSync) while playing and `AVPlayerItemOutputPullDelegate` on open/seek, with KVO state/buffering observers and a 200 ms active-only position timer. A 3-frame retired ring keeps in-flight `CVMetalTexture` and `CVPixelBuffer` handles alive across triple-buffered Metal presentation without GPU stalls. File and HTTPS playback use platform media support; iOS configures `AVAudioSessionCategory.Playback` on play. iOS App Transport Security can block cleartext HTTP unless the host explicitly configures an exception. Physical iOS device performance, audio/video synchronization, rotation metadata, HDR, protected content and live-stream seeking remain unverified.

Windows, Android, Linux, macOS and iOS backends are implemented; Apple playback still requires physical-device performance and compatibility verification. The Linux backend does not override the existing Windows or Android players.

## Verification record

On Windows 10 build 19045, .NET SDK 11.0.100, Avalonia 12.2.0 and AMD Radeon RX 6750 GRE: the sample built; the CC0 flower file rendered changing 960×540 frames in the Avalonia tree, the overlaid button was activated via Avalonia input, and playback reached `Ended`. Switching from that local file to the same HTTPS sample displayed frames; an unreachable localhost URL reported an error. The sample window closed normally. Targeted tests cover invalid/missing sources, error propagation, retired-player callbacks, player disposal, unsupported operations, and view replacement/detachment ownership.

In the integrated desktop demo on the same machine, navigating to the video page and loading the silent flower file reported D3D11 GPU interop and reached the end; a Windows window capture showed the video and overlaid controls. The fullscreen control expanded the player to 1920×1080 and restored the shell on exit. Leaving and returning to the page restored a GPU-backed player, and a missing file displayed an error. Audio was not independently reverified in this pass. Headless tests additionally exercise the unsupported message, source and error handling, fullscreen restoration, and player disposal/recreation.

The integrated Android demo was checked on an Android 16/API 36 x86-64 emulator with SwiftShader and audio disabled. The silent flower clip rendered in the Avalonia tree from HTTP, HTTPS and a system-picker `content://` URI; pause, resume, seek, stop, fullscreen and Android Back were exercised, and an unsupported URI showed an error. Navigation away logged ExoPlayer release and returning created a new player. This is not a resource-leak stress test. Audio, synchronization, hardware acceleration and physical devices were not verified.

Linux was checked in an Ubuntu 24.04 WSL2 environment with `libmpv2` (2.2.0), .NET 11, WSLg OpenGL 4.6 (`D3D12`, VA-API `vaapi-copy`), and Avalonia Headless software fallback. Both a local file and a local HTTP stream produced actual video pixels; an Avalonia overlay button was clicked, and `VideoPlayerControl` displayed GPU video with its frosted controls. Pause, seek, stop, end, replay, source clearing, repeated switching, and unreachable HTTP errors were exercised (5/5 runnable integration tests passing; the missing-library test is gated by `LUMINA_TEST_MISSING_MPV=1`). A physical Linux desktop, Wayland, fullscreen with a window manager, audible audio sync, and long-term resource usage remain unverified.

With .NET SDK 11.0.100, workload set `11.0.100-preview.6.26364.2` (iOS/macOS packs `26.5.11720-net11-p6`) and Xcode 26.6 (17F113), clean iOS simulator and macOS demo builds succeeded. After switching workload versions, cleaning prior build outputs was necessary before the clean native builds passed. The iOS app-bundle build emitted three non-blocking warnings for missing supported-orientation declarations and an unreachable launch-screen storyboard controller. The iOS demo launched on an iOS 26.5 iPhone 17 Pro simulator; the public MDN flower clip rendered through `AVPlayerItemVideoOutput` into the Avalonia visual tree, and playback reached `00:05/00:05` with the Avalonia controls visible. This exercised the CPU-copy path, not GPU rendering; the sample is silent. The macOS demo also built, and a NativeAOT publish produced a `.pkg`, but interactive macOS playback and physical-device behavior remain unverified.

The Apple Metal IOSurface path also builds for `net11.0-ios` and `net11.0-macos` with the same Preview 6 workload. On the iOS 26.5 iPhone 17 Pro simulator, the flower clip again reached `00:05/00:05` with the controls visible, while the demo reported `CPU fallback: The renderer does not support GPU interop.` Thus Avalonia 12.2's iOS renderer does not expose the composition interop needed by this path; GPU rendering on iOS is not implemented by this experiment. On macOS, a temporary auto-play run reported the GPU path and completed multiple 960×540 IOSurface composition updates. That run did not capture a screenshot, so visible output and overlays were not confirmed.

On the Intel HD Graphics 630 test machine (macOS 26.5, 4K output configured for 60 Hz), the default `LuminaWindow` requests `AcrylicBlur`, `Blur`, then `Transparent`; macOS selected `Transparent` (`IsWindowGlassEnabled` was false). An isolated AVFoundation probe of the Sintel trailer (854×480, 24 fps) delivered 17.8–18.6 frames/s and pixel-buffer lock waits of 30–33 ms while even an empty default `LuminaWindow` was visible. The system-reported Intel accelerator utilization was 81%. The same window explicitly configured with `TransparencyLevelHint = None` and `UseWindowGlass = false` reported 8–11% accelerator utilization; with the full demo UI and CPU video playback, it sustained 23.8–24.1 bitmap updates/s, 1.1–1.5 ms mean pixel-buffer lock waits and 1.4–1.8 ms mean frame updates. This strongly isolates the stutter to the transparent-window/compositor path in this Hackintosh configuration, rather than AVFoundation decoding or the bitmap copy; it does not identify whether the underlying cause is macOS, the Intel driver, or Avalonia's transparent-window rendering. These are exploratory measurements, not presented-frame or general device-performance results. A separate GPU-interoperability run still showed only 0.4–0.7 completed updates/s with substantial drops and requires its own investigation.

A follow-up window A/B test identified the transparency discrepancy. Previously `LuminaWindow.ApplyChromeDefaults` assigned a new list of the same transparency preferences on construction and again when the demo changed its chrome mode. In [Avalonia 12.2's macOS backend](https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.Native/TopLevelImpl.cs#L334-L360), selection skips a supported level if it is already active, so reapplying the same list can select a lower preference. On a plain Avalonia window, three identical assignments produced `AcrylicBlur`, `Transparent`, then `AcrylicBlur`. Avoiding duplicate assignments made the full demo report `AcrylicBlur` and enabled glass; the separate AVFoundation probe then delivered 22.8–24.1 frames/s during the four steady-state intervals, with mean lock times of 0.66–4.30 ms. The same probe with a plain window reproducing the duplicate-assignment sequence reported 17.9–20.3 frames/s and 21.5–29.9 ms mean lock times in comparable intervals. These are isolated probe measurements, not integrated-player presented-frame measurements. `LuminaWindow` now avoids redundant assignments as a workaround for [Avalonia issue #23166](https://github.com/AvaloniaUI/Avalonia/issues/23166); this does not repair an existing fallback or fix the upstream defect. The experiments do not establish why the transparent path is expensive on this machine.

After that workaround, two short runs per path of the same local Sintel trailer in the full demo reported `AcrylicBlur` and glass enabled. In five-second intervals after startup, CPU copy delivered 17.3–19.6 bitmap updates/s; the GPU path acquired 23.2–24.1 frames/s but completed only 2.8–3.8 composition updates/s and dropped around 100–105 frames per interval while another update was in flight. GPU frame import, update and resource disposal averaged 45–74 ms, 74–94 ms and 130–167 ms respectively in the instrumented run; these are asynchronous wall times, not GPU execution times. Process CPU was approximately 26–40% for CPU copy and 36–74% for GPU interop in the sampled intervals, with 100% representing one CPU core. Playback rate remained 1.0. These measurements were made on a non-idle Hackintosh, vary between runs, and do not measure displayed frames or general hardware performance. They show this GPU implementation is currently unsuitable on this machine, not that GPU rendering is inherently slower than CPU rendering.

After adding IOSurface and event reuse, repeated runs on the same machine and clip showed highly variable results: one reached 23.9–24.1 completed GPU updates/s after warm-up, while another sustained 5.8–6.9/s. These are completed updates, not verified displayed frames. A temporary lifecycle probe exercised pause, seek, source reset and player recreation, and injected failures confirmed CPU fallback. Window capture was unavailable, so the optimized GPU path's visual output and overlay correctness still require interactive verification. The results do not establish that the GPU path is consistently faster than CPU copy.

After replacing the `ICompositionGpuInterop` path with direct Skia Metal rendering (`AppleVideoVisual` + `CVMetalTextureCache` + NV12 SkSL shader) and VSync-driven frame pulling, both macOS and iOS Simulator verified `GPU (Skia Metal NV12 direct)` on a generated 1920×1080 60 fps H.264 color-bar test clip. On macOS 26.5 (Intel HD Graphics 630), a plain window with `VideoView` sustained 59.1 fps at 52.3% process CPU in NV12 mode (59.4 fps at 54.9% CPU in Metal BGRA mode), while a glass-enabled `LuminaWindow` with `VideoPlayerControl` reached 28–37 fps at ~93% CPU vs 118–124% CPU in 30 Hz CPU fallback; lifecycle checks verified `Opened`, `PlaybackRate` (2×), `Pause` + exact `Seek`, `IsLooping`, `Ended`, `VideoErrorCode.SourceNotFound`, and detach/dispose. On the iOS 26.5 iPhone 17 Pro simulator (previously forced to CPU fallback), `GPU (Skia Metal NV12 direct)` rendered accurate RGB color bars with the `VideoPlayerControl` overlay visible at 87.8% process CPU versus 128.3% for Metal BGRA and 130.2% for CPU fallback. Physical iOS device performance, real-world audio/video sync, HDR and rotation metadata remain unverified.

To run the Linux integration tests, install `libmpv` (for example `sudo apt install libmpv2`) and set `LUMINA_TEST_VIDEO` to a short local video; optionally set `LUMINA_TEST_HTTP_VIDEO` to an HTTP URL for the HTTP test, then run `dotnet test tests/LuminaUI.Video.Linux.Tests/LuminaUI.Video.Linux.Tests.csproj`. The missing-library test runs separately when `LUMINA_TEST_MISSING_MPV=1` in an environment without `libmpv`.

The flower sample contains an `mp4a` audio track, but decoding it to PCM produced only zero-valued samples: it is silent. The initial isolated proof was also muted; the demo defaults to unmuted. A temporary video with a flash and beep each second was generated with Windows media APIs; the listener reported audible sound and that sync appeared correct on this machine. This is a subjective check, not a latency measurement or a guarantee for other devices or sources.

The floating controls were checked with a local clip on the same Windows machine: pause, seek and stop changed the visible player state. Fullscreen entered and exited through the button and restored both normal and maximized window states. After GPU integration, the demo reported the D3D11 shared-texture path and captured video pixels changed between two real window captures; the bar hid during playback. For the frosted card, toggling blur on the same paused GPU frame changed the captured pixels behind the card; playback auto-hide was also checked with blur enabled. This does not measure the performance cost of live blur. Headless tests exercise actual backdrop pixels, pointer-focused idle hiding, redisplay and explicit CPU fallback. The Windows backend defers reading buffering progress until media opening completes; on this machine, reading it earlier could produce `E_NOINTERFACE` for a local file. These checks do not establish resource-leak freedom or general device compatibility.

Still unverified include unsupported codec errors, long-running resize and repeated open/close resource measurements, alternate render backends and hardware decoding. These require additional manual verification before treating this as production-ready.

### Isolated Windows GPU interop experiment

On the same Windows 10 machine, Avalonia 12.2's default renderer advertised D3D11 global shared handles and keyed-mutex synchronization; the D3D11 and compositor adapter LUIDs matched. An isolated experiment used `CopyFrameToVideoSurface` into a regular D3D11 texture, `CopyResource` into a keyed-mutex shared D3D11 texture, and Avalonia's imported GPU image and `CompositionDrawingSurface`. It displayed the 960×540 flower video with a working Avalonia button over it; after a vertical flip and aspect-fit adjustment the orientation and proportions appeared correct. It completed over 1,000 updates and closed after draining the pending update. The proof code did not map frames to CPU memory.

Direct `CopyFrameToVideoSurface` into the mutex-held shared texture failed in this setup with `DXGI_ERROR_INVALID_CALL` (0x887A0001); the precise cause is not established. The working experiment includes a GPU texture copy, and framework/driver internal copies and hardware decoding were not measured. The software-rendered diagnostic screenshot omitted the composition surface, so actual window capture was used for visual verification.

#### Exploratory CPU/GPU comparison

On the machine above, a separate comparison harness played the same muted local videos in a 900×600 logical-pixel window. Windows MediaComposition generated 1920×1080 and 3840×2160 files by upscaling the 960×540 flower clip; these are not representative of native, complex 4K footage. Each run warmed up for three seconds after the first update, then measured for approximately 12 seconds. The CPU and GPU paths used the same player, 33 ms UI timer and single pending-frame flag; the GPU path also waited for each compositor update before allowing another. Each combination ran twice in separate processes, in opposite orders. The CPU harness is representative of the staging-texture/bitmap approach, not the actual component.

| Resolution and path | Submitted updates/s | UI-thread copy mean / p95 | Process CPU time / measurement time |
| --- | ---: | ---: | ---: |
| 1080p CPU readback | 20.1–20.3 | 6.35–6.53 / 8.42–8.79 ms | 1.03–1.11 / ~12 s |
| 1080p GPU interop | 20.4–20.7 | 2.75–2.76 / 3.36–3.40 ms | 0.64–0.80 / ~12 s |
| 4K CPU readback | 15.7–15.8 | 19.30–19.77 / 26.34–26.55 ms | 2.09–2.23 / ~12 s |
| 4K GPU interop | 20.3–20.6 | 5.57–5.59 / 6.63–6.78 ms | 0.81–0.98 / ~12 s |

These are exploratory results, not a standardized benchmark. Updates are submissions, not confirmed unique frames or measured display refreshes. The copy measurement is CPU wall time for the frame copy and subsequent readback or GPU-copy submission; it excludes bitmap rendering/upload and asynchronous compositor completion, and is not GPU execution time. Process CPU time includes the whole application and is not GPU utilization. The timer, compositor and environment limit throughput; no conclusion about 30/60 fps playback, latency, dropped frames or synchronization follows. The muted comparison provides no audio-sync evidence.

The 4K GPU experiment displayed the upscaled video, retained its aspect fit after one window resize, and an Avalonia diagnostics click activated the overlay button. Its windows closed normally; this is not a resource-leak stress test. The later integrated path uses the same explicit GPU copy and keyed-mutex handoff, but these proof benchmarks do not measure the integrated component. Audio sync on the integrated GPU path, other GPUs and renderers, device loss, clipping and arbitrary transforms, resize stress and repeated create/dispose resource measurements remain unverified. Hardware decoding, driver-internal copies and zero-copy are not claimed.

#### Direct shared-surface write probe

On the same machine, a follow-up experiment removed the application's explicit `CopyResource`: it passed the shared keyed-mutex texture itself to `CopyFrameToVideoSurface`. Calling that method while the application held key 0 again failed with `DXGI_ERROR_INVALID_CALL`. A diagnostic write with no application-held mutex returned successfully when no compositor update was in progress. The experimental loop waited for the preceding compositor update to finish, called the player with no application-held mutex, then acquired key 0, flushed and released key 1, and awaited the compositor update returning key 0 before repeating. This displayed changing 4K-upscaled flower frames and an interactive Avalonia overlay; a separate run completed 798 update submissions and closed.

Two short runs per path, using the same methodology and sources as above, measured mean UI-thread copy/submission times of 0.88–0.90 ms for direct writes versus 2.92–2.94 ms with the explicit GPU copy at 1080p, and 0.86–0.89 ms versus 5.81–5.82 ms at 4K. These are CPU call times, **not** GPU completion times, displayed frame rates or proof of zero-copy. The direct path still calls [`CopyFrameToVideoSurface`](https://learn.microsoft.com/en-us/uwp/api/windows.media.playback.mediaplayer.copyframetovideosurface), which itself copies a frame; decoding, format conversion and driver/framework operations may add further copies.

This is not a validated synchronization contract: the documentation does not establish how the player uses a keyed mutex on the supplied surface, or whether the application's post-write handoff reliably orders the player's GPU work on other devices and drivers. Success on one machine does not prove correctness or the cause of the failure while holding the mutex. Do not use this experiment as a production synchronization strategy without an authoritative contract and cross-device validation; it is not integrated into the component. No audio sync, source-change, device-loss or long-duration resource tests were performed on it.

### Isolated Android ExoPlayer experiment

An earlier independent Android proof, separate from the integrated backend, used Media3 ExoPlayer 1.11.1 with the system decoder, output to a `Surface` backed by `SurfaceTexture`, and sampled its external OpenGL texture into Avalonia 12.2's `OpenGlControlBase` framebuffer. No native video view or CPU pixel readback was used by the proof. A normal Avalonia button was drawn on top and responded to a simulated tap.

On the Android 16/API 36 x86-64 emulator with the SwiftShader software renderer, the CC0 flower video displayed changing frames with aspect-fit; one run logged 1,205 frame updates and the cleanup callback on close, and a second run displayed and closed normally. These are update counts, not measured display frames. The emulator ran with audio disabled and the source is silent, so audio output and synchronization were not tested. No physical device, hardware decoding, zero-copy, protected content, context loss, source switching, playback commands or resource-leak stress test was verified in this experiment. The shader draws into Avalonia's framebuffer, and copies inside the player, emulator, driver or compositor are unknown. The later integrated backend is described above.

#### MuMu emulator observation

The same isolated proof was run on MuMu Android 12/API 32, with a 2560×1440 landscape framebuffer on the Windows machine above. The silent 960×540 flower clip displayed changing frames and the overlaid Avalonia button responded to a simulated tap. Logs showed approximately 30 texture updates per second; this is not a measurement of displayed unique frames. Android SurfaceFlinger reported `Qualcomm, Adreno (TM) 640, OpenGL ES 3.2 V132`; this is the emulator's reported renderer, not proof of the physical GPU model.

Two playback samples of approximately 31 and 21 seconds were compared with two approximately 21-second baseline samples before and after the proof was running. Windows GPU Engine counters for the three MuMu host processes showed an average 3D-engine utilization of 8.05% during both playback samples, versus 3.44% and 3.30% at baseline. Their combined CPU usage was approximately 46–47% of one logical CPU during playback versus 12–13% at baseline, on a host with 16 logical CPUs. These process-level numbers include the whole emulator and other activity; the differences are indicative, not a component-only measurement.

During playback, Android `top` reported approximately 16–19% of one guest CPU for the proof process, and `dumpsys meminfo` reported approximately 330 MiB PSS and 426 MiB RSS. These guest figures cannot be added to host process figures. The three Windows host processes had approximately 2,787 MiB combined working set during the first playback sample, approximately 2,318 MiB at the initial baseline, and approximately 2,781 MiB after force-stopping the proof; emulator allocations may be retained and these numbers do not establish the proof's exclusive memory use or a leak. This short emulator test does not characterize physical-device performance, audio, synchronization, hardware decoding, internal copies, lifecycle cleanup or production readiness.

#### Staged MuMu comparison

The proof was then instrumented with separate modes, each started in a fresh process and warmed up for 12 seconds before a roughly 21-second sample. All modes used a black Avalonia background and the same overlay button. The player-only mode created ExoPlayer without a source; the decode mode played the clip and consumed `SurfaceTexture` updates but cleared the `OpenGlControlBase` framebuffer instead of drawing the video; full mode also drew the video. A redraw-only mode initialized the same GL control without a player and requested a black-frame redraw approximately 30 times per second. Decode mode still redraws and composites the framebuffer, so it is not an isolated decoder benchmark.

| Release mode | MuMu host CPU, one-core % | MuMu host 3D engine | Android app PSS |
| --- | ---: | ---: | ---: |
| Blank Avalonia | 3.8% | 0% | 190 MiB |
| Player initialized only | 3.5% | 0% | 193 MiB |
| Redraw only, no playback | 20.3% | 6.05% | 188 MiB |
| Decode and consume, no video drawing | 36.9–50.8% | 6.63–6.89% | 209–223 MiB |
| Full video drawing | 41.2–51.9% | 8.81–8.90% | 223–224 MiB |

The decode and full modes were each sampled twice; the others once. These CPU figures sum the three emulator host processes and use one logical CPU as 100%; the GPU figures are the summed process counters for the observed 3D engine, not total GPU utilization. For the Android proof process, one-core CPU was about 0.3% for blank, 6.2% for redraw-only, and 14–15% for decode and full modes. PSS is a snapshot with proportionally attributed shared pages, not exclusive video memory. It varied between runs. On Debug, blank and full mode snapshots were 339 and 346 MiB PSS respectively, compared with about 190 and 223–224 MiB in Release.

The redraw-only result suggests that continuous full-window rendering and emulator composition account for a substantial part of this test's GPU use, while playback and texture consumption add further CPU activity. Drawing video raised 3D-engine utilization by roughly two percentage points compared with decode mode, but these short, non-simultaneous samples cannot precisely attribute the difference or identify how much CPU is spent in the decoder versus rendering and emulation. The guest reported the codec name `OMX.qcom.video.decoder.avc`; its name does not establish hardware decoding on the Windows host. Mode selection and video-frame updates were checked in application logs; the Release full mode was also visually checked. The proof was uninstalled after measurement.

#### CPU investigation on MuMu

The Release proof was instrumented to record its Android thread IDs. During full playback, its frame callback, dispatcher timer and `OnOpenGlRender` ran on the Android main thread. In four later `top -H` sampling windows, the main thread averaged about 2.0% of one guest CPU, `ExoPlayer:Playb` 2.6%, and two `MediaCodec_loop` threads 1.8% and 1.5%. A thread named `Thread-3` averaged 3.5%, but its work was not identified. These are guest-thread observations, not the host process breakdown, and thread names alone do not prove which decoder implementation was used. Some `top` entries were malformed or negative and were excluded.

Four further roughly 21-second Release samples compared timer intervals; the 10 Hz cases are diagnostics, not a suggested playback setting. The measured redraw or texture-update rates came from application logs and are not confirmed display rates.

| Mode | Logged updates/s | MuMu host CPU, one-core % | Guest app CPU, one-core % | MuMu host 3D engine |
| --- | ---: | ---: | ---: | ---: |
| Redraw only, 33 ms timer | 30.1 | 12.7% | 5.6% | 5.91% |
| Redraw only, 100 ms timer | 10.0 | 5.1% | 2.1% | 2.01% |
| Full playback, 100 ms timer | 10.0 | 35.3% | 11.1% | 3.81% |
| Full playback, 33 ms timer | 28.7 | 40.9% | 15.2% | 7.86% |

These are separate single samples including emulator overhead and do not establish exact component-level CPU attribution. The redraw comparison indicates a frequency-dependent host and guest cost even without a player. Lowering texture-update frequency also reduced the observed playback cost, while leaving substantial CPU activity; it does not identify whether that remaining work is decoding, synchronization or emulation.

For the full 33 ms run, a cumulative in-process wall-clock measurement over the run reported approximately 1.16 ms per `OnOpenGlRender`, including approximately 1.11 ms for `UpdateTexImage` plus `GetTransformMatrix`. These calls can wait on other work; elapsed time is not CPU time, and asynchronous GPU work is not measured. The sample includes startup and was not a latency or frame-rate benchmark.

Without root, simpleperf rejected `task-clock` and `cpu-clock` events with `Invalid argument`, and `debuggerd -b` required root. Windows per-thread CPU counters showed several busy MuMu host threads, but their names and call stacks were unavailable.

After root was enabled, simpleperf's `cpu-clock` event with frame-pointer call graphs worked, although `task-clock` and DWARF call-graph recording still failed with `Invalid argument`. Three 45-second recordings targeted only the Release proof process: redraw-only (975 samples), decode without video drawing (2,104), and full playback (2,147). These percentages describe samples attributed to that Android process, not the whole MuMu host or the system's decoder service.

In the full-playback recording, approximately 33% of samples were attributed to threads named `MediaCodec_loop`, 20% to `ExoPlayer:Playb`, and 25% to `Thread-3`. The last thread included samples in `libSkiaSharp.so`; its complete responsibility was not determined. In redraw-only mode, `Thread-3` accounted for approximately 69% of process samples, including `libSkiaSharp.so` activity. The full-playback recording included samples in Android's `FrameRenderTracker::checkFencesAndGetRenderedFrames`; this indicates activity in frame tracking, not proof of a particular GPU wait or decoder bottleneck.

These are indicative rather than a complete attribution: kernel symbols were unavailable under the existing `kptr_restrict` setting, approximately 64–80% of call chains could not be fully unwound, and the profiler reported `arm64` even though the test process and its libraries were x86-64. An app-only root backtrace snapshot was also collected, but snapshots are not CPU-weighted. No system setting was changed. The temporary profiling tools and test app were removed; no other emulator applications were modified.

#### Native ExoPlayer comparison

On the same MuMu instance and Windows host, a separate Release .NET Android application without Avalonia played the same silent 960×540 flower clip using Media3 ExoPlayer 1.11.1 directly on an Android `SurfaceView`, with a native button overlay. The output was aspect-fitted to approximately 2464×1386 within the same 2560×1440 landscape screen. The Avalonia comparison used the isolated Release proof above and the same player version, file, looping behavior and screen. The native app is a diagnostic baseline, not a component backend or a substitute for rendering video in the Avalonia tree.

Each app was started in a fresh process, warmed up for 12 seconds and measured for approximately 21 seconds; the order was native, Avalonia, Avalonia, native. Both apps reported the same `OMX.qcom.video.decoder.avc` codec name, and the native app reported active playback and 960×540 video. Changing video frames were visually verified. The native `SurfaceView` and the Avalonia application's host surface each reported the following rates for their most recent 127 SurfaceFlinger presentation timestamps; these represent different layers and are not confirmed rates of unique displayed video frames.

| Metric | Native ExoPlayer | Avalonia video proof |
| --- | ---: | ---: |
| MuMu host CPU, one-core % | 35.4–36.0% | 45.9–46.2% |
| MuMu host 3D engine | 3.79–3.82% | 7.59–7.95% |
| Android app CPU, one-core % | 9.0–9.2% | 14.7–15.2% |
| Android app PSS | 145–147 MiB | 206–212 MiB |
| Recent surface presentation timestamps/s | 29.7–30.0 | 28.0–28.4 |

The host values sum the MuMu processes, not the player alone; guest CPU and PSS describe the respective app processes and must not be added to host totals. Native and Avalonia use different UI frameworks and surface paths, so the memory and CPU differences include their runtimes and presentation work, not just video compositing. These short emulator results do not prove hardware decoding or describe physical-device performance. The source is silent; audio and synchronization were not assessed. Both temporary apps were uninstalled after the comparison.

#### Source-sized framebuffer experiment

On 2026-12-04 the Android proof was modified in the session workspace to compare rendering into a source-sized surface followed by Avalonia `Viewbox` scaling against the existing full-control-sized OpenGL surface. The diagnostic variant hard-coded the sample's 960×540 size and adjusted for render scaling; it is not a general implementation for other videos, layout changes, pixel aspect ratios, rotation or display scaling changes. `OpenGlControlBase` reported a 960×540 viewport rather than the baseline's 2560×1386. Both displayed the same silent 960×540 clip at approximately the same window size and retained an Avalonia overlay.

In alternating Release runs (full, source-sized, source-sized, full), each warmed for 14 seconds and sampled for approximately 26–27 seconds:

| Metric | Full-control surface | Source-sized surface |
| --- | ---: | ---: |
| MuMu host CPU, one-core % | 55.0–55.9% | 53.0–54.3% |
| MuMu host 3D engine | 8.63–8.71% | 7.18–7.44% |
| Android app CPU, one-core % | 16.5% | 16.6% |
| Android app PSS | 197–198 MiB | 197 MiB |
| Recent surface presentation timestamps/s | 26.4–29.2 | 27.3–29.4 |

These are MuMu process counters or Android app counters, not CPU/GPU usage solely attributable to the video. Surface rates use the last 127 SurfaceFlinger timestamps, not the entire measurement window or confirmed unique video frames. The small GPU improvement was repeatable in these two samples; CPU and memory did not clearly improve. Different sampling and scaling may change visual quality; a single screenshot is not an image-quality evaluation.

A second alternating comparison used the source-sized surface in both modes and changed the 33 ms polling timer to coalesced frame-callback-driven rendering. Timer runs measured 27.3 and 26.5 recent surface updates/s, 6.98–7.01% host 3D-engine utilization and 47.3–47.7% host one-core CPU; callback runs measured 29.5–29.7 updates/s, 7.44–7.48% 3D and 47.7–48.4% host one-core CPU. Guest CPU was 16.0–16.6% and 16.6–18.6% respectively. The callback variant improved observed update cadence in this short comparison but did not reduce CPU or GPU use. It was visually checked and its overlay responded to input. One earlier attempt was discarded because its surface-timestamp progress check failed; the cause was not established.

These are exploratory proof variants, not integrated Android support or a production optimization. Audio, accurate display timing, resize/rotation, adaptive source sizing, high-resolution quality, graphics-context loss and repeatable resource cleanup remain unverified. In particular, pressing Android Back did not demonstrate that the proof was destroyed, so that attempt does not establish close/reopen cleanup. The temporary app was uninstalled.

#### Avalonia OpenGL interop investigation

Source inspection of Avalonia **12.2.0**, not a new performance measurement, identified another potential cost in the OpenGL/Skia composition path. [`OpenGlControlBase`](https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.OpenGL/Controls/OpenGlControlBase.cs) draws through a framebuffer backed by a composition texture. When a drawing surface is updated, the [composition server](https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.Base/Rendering/Composition/Server/ServerCompositionDrawingSurface.cs) requests a snapshot; the [Skia OpenGL implementation](https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Skia/Avalonia.Skia/Gpu/OpenGl/GlSkiaExternalObjectsFeature.cs) creates a destination texture and calls `glCopyTexSubImage2D` for that snapshot. This is GPU-side work, not an application CPU pixel readback. Its actual cost and driver behavior have not been isolated, and it does not explain the measured CPU or GPU percentages by itself.

Consequently, replacing `OpenGlControlBase` with the same version's public composition texture/import APIs alone does not establish that the snapshot copy is removed. The [shared OpenGL texture implementation](https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Avalonia.OpenGL/Composition/CompositionGlTexture.cs) exposes a `GL_TEXTURE_2D` target, while Android's [`SurfaceTexture`](https://developer.android.com/reference/android/graphics/SurfaceTexture) requires `GL_TEXTURE_EXTERNAL_OES` and its transform matrix. An OES texture cannot simply be treated as that 2D texture. This says nothing about other renderers or future Avalonia versions.

A possible research direction is Avalonia's [custom draw operation and Skia lease](https://docs.avaloniaui.net/docs/graphics-animation/custom-rendering), which could potentially draw in the main render pass instead of updating a composition surface. The lease API is marked unstable in [12.2.0](https://github.com/AvaloniaUI/Avalonia/blob/12.2.0/src/Skia/Avalonia.Skia/ISkiaSharpApiLeaseFeature.cs). Android `ImageReader` and `HardwareBuffer` are another research route, not a proven Avalonia import path; image formats, fences and bounded image lifetime would need validation on each supported configuration.

#### Direct Skia OES experiment

On 2026-12-04 a separate, session-only proof on the same MuMu instance used ExoPlayer and `SurfaceTexture` with Avalonia `ICustomDrawOperation` and a Skia GPU lease. It wrapped the OES texture as a non-owning `SKImage` and drew it in the Avalonia render pass, without submitting a `CompositionDrawingSurface` update or using application CPU pixel readback. The MuMu OpenGL ES 3.2 context reported both OES external-image extensions. Skia rejected the `GL_RGBA` texture-format descriptor; `GL_RGBA8` was accepted on this configuration. Changing video images were captured and an Avalonia overlay button responded to a tap. An initial image was vertically inverted; selecting the opposite Skia origin corrected the displayed orientation for this particular clip and its observed transform. The proof does not implement the general `SurfaceTexture` transform matrix.

Both variants used the same silent 960×540 video, frame callbacks, player version and screen. The existing source-sized `OpenGlControlBase` variant was compared with the direct Skia proof in alternating Release runs: source-sized, direct, direct, source-sized. Each fresh process warmed up for 14 seconds, then was sampled for approximately 26–27 seconds:

| Metric | Source-sized surface | Direct Skia proof |
| --- | ---: | ---: |
| MuMu host CPU, one-core % | 53.70–56.65% | 49.71–52.51% |
| MuMu host 3D engine | 7.38–7.45% | 5.93–6.07% |
| Android app CPU, one-core % | 15.68–16.67% | 13.89–15.01% |
| Android app PSS | 201.9–202.6 MiB | 198.5–213.2 MiB |
| Recent surface presentation timestamps/s | 29.53–29.65 | 29.65 |

These process-level observations include emulation, playback, the UI and other work, and do not isolate the cost of the snapshot copy. The recent 127 SurfaceFlinger timestamps are not confirmed unique video frames. PSS varied and does not demonstrate a memory improvement. The direct proof flushes Skia through the platform lease and calls `glFinish` before each texture update as a conservative ordering measure; its cumulative mean `glFinish` wall time after 1,200 updates was 0.17–0.18 ms, including startup, not CPU time or a complete GPU latency measurement. This experimental blocking synchronization may affect performance and has not been validated as a complete production lifetime contract.

This is not an Android backend: source dimensions and orientation are sample-specific, GPU/context loss and graceful release are not implemented or tested, and the processes were force-stopped between runs. Cropping, arbitrary transforms, source changes, audio, physical devices, long runs, color correctness and frame-accurate synchronization remain unverified. The temporary test app was uninstalled. No claim is made about hardware decoding, internal driver copies or zero-copy.

#### Direct Skia versus native ExoPlayer

A further comparison on the same MuMu instance alternated the native `SurfaceView` baseline and the direct Skia proof in the order native, Skia, Skia, native. Both used Media3 ExoPlayer 1.11.1, the same looping silent 960×540 video, aspect-fit display and an overlay button. Each fresh Release process warmed up for 14 seconds and was measured for approximately 26–27 seconds:

| Metric | Native ExoPlayer | Direct Skia proof |
| --- | ---: | ---: |
| MuMu host CPU, one-core % | 40.87–41.06% | 47.53–48.29% |
| MuMu host 3D engine | 4.27–4.43% | 5.79–5.80% |
| Android app CPU, one-core % | 9.00–9.38% | 14.23–14.37% |
| Android app PSS | 138.8–140.5 MiB | 200.0–200.1 MiB |
| Recent surface presentation timestamps/s | 29.53–29.65 | 29.65 |

These are whole-emulator host counters and whole-app guest counters; the UI frameworks, runtimes, surface paths and the direct proof's conservative `glFinish` all contribute to the differences. The PSS values are process snapshots, not video-only allocations. The native `SurfaceView` and the Avalonia host surface are different layers, so their most recent 127 presentation timestamps do not establish equal unique video frame rates. Both tests reported `OMX.qcom.video.decoder.avc`, which does not establish hardware decoding. The native surface is only a comparison baseline, not an Avalonia rendering solution. Both temporary apps were uninstalled; audio, synchronization and graceful resource cleanup were not verified.
