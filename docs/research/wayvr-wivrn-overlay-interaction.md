# WayVR and WiVRn overlay interaction

Checked 2026-11-30 with Gemini Neon 4 against pinned upstream sources and the
available local SrvSurvey logs. Private logs and configuration values are not
included in this repository.

## Conclusion and draft scope

The two reported problems have different causes. In the checked WayVR version,
its laser only hit-tests WayVR-owned windows. SrvSurvey's native OpenXR quads
need SrvSurvey's own controller pointer. Before this fix, calibration created
mapped transparent desktop windows; WayVR captured those as additional application
windows and could resize them independently of the native VR quads.

This draft adds an on-screen interaction toggle and live state, disables
interaction enabled during adjustment when calibration closes, adds connection
and interaction diagnostics, and replaces calibration windows with offscreen
render/input roots. Calibration content keeps its intended size instead of
accepting desktop compositor resizes. It also includes the existing unpublished
portable OpenXR loader fix. Calibration no longer creates desktop windows for
WayVR to capture. Exclusive controller focus between applications remains
outside this draft.

The practical route is to launch SrvSurvey on the host desktop, access its main
window through WayVR's desktop mirror, and enable SrvSurvey's pointer explicitly
when operating native VR panels. The calibration roots address the direct-app
ghost-window path. Direct-app live panels now use the same offscreen boundary with their actual
workspace models. A connected VR session replaces the desktop window eligibility
gate in this launch mode; user, vehicle, session and panel visibility policies
remain in force. The source window is constructed for existing typed factories
and theme registration but is never shown. Its reusable content renders and
receives input in the offscreen root. Explicit desktop host overrides remain
available; desktop-only zoom/alignment helpers are suppressed in this mode.

## Checked versions and evidence limits

| Component | Checked version or revision |
| --- | --- |
| Running WayVR | 26.8.0, [`cb3aa42b`](https://github.com/wayvr-org/wayvr/tree/cb3aa42bd91aeda0e4d0de91593a6f878350c757) |
| Installed WiVRn Flatpak | 26.11; Monado [`8b259763`](https://gitlab.freedesktop.org/monado/monado/-/tree/8b259763fdd23c46592fd4cdd30b4eea997d4b70) |
| Earlier reported WiVRn | 26.9; Monado [`f037264d`](https://gitlab.freedesktop.org/monado/monado/-/tree/f037264d23e2472a444a157370647fcd601ed81b), checked for the same focus/input behavior |
| Avalonia | [`12.1.3`](https://github.com/AvaloniaUI/Avalonia/tree/8eeda4f6f546165b3f72e63c9f42247abb306905) |
| OpenXR specification | [`release-1.1.63`](https://github.com/KhronosGroup/OpenXR-Docs/tree/release-1.1.63), `XR_EXTX_overlay` revision 5 |
| xwayland-satellite source | [`3bc915f0`](https://github.com/Supreeeme/xwayland-satellite/tree/3bc915f09dd62bb2651a715114f9d140344bc6c1), near the bundled build date; exact bundled commit unknown |

WayVR's [AppImage build script](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/.github/workflows/scripts/appimage_build_satellite.sh)
clones xwayland-satellite without pinning a commit. Its inspected source explains
the reported symptoms, but the exact packaged satellite revision was not proven.

All 11 available text logs were examined: nine recent bootstrap logs, an older
diagnostic replay log, and an Inara log. The nine recent bootstrap logs classify
the host as `LinuxXWayland` with `MultipleWindows`. None records native pointer
enablement or connection transitions. The replay and Inara logs contain no
useful VR evidence. The available process journal contains 1,311 records; 540
belong to test processes and were excluded. The remaining records include
desktop launches, WayVR app scopes, and the installed test-image service. The
service's 641 records also appear in the unit-specific journal and must not be
counted twice.

Those logs establish launch contexts and the diagnostic gap. They do not prove
whether interaction was enabled at the instant of the reported failure, whether
a ray hit a panel, or whether a physical controller click arrived. Rendering in
the headset is the user's observation; successful clicking/dragging after this
draft remains a separate live acceptance check.

## Why WayVR's laser passes through native panels

**Source facts:** WayVR's `get_nearest_hit` iterates its own
`OverlayWindowManager` and dispatches hover/click events to those windows. There
is no implemented foreign-session hit-test/input bridge in that path.
[`input.rs`](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/wayvr/src/backend/input.rs)

`XR_EXTX_overlay` defines composition order, visibility notifications and
independent per-session input tracking. It does not define enumeration of another
client's quad geometry or pointer injection into that client's UI.
[`extension specification`](https://github.com/KhronosGroup/OpenXR-Docs/blob/release-1.1.63/specification/sources/chapters/extensions/extx/extx_overlay.adoc)

WayVR uses session placement 5; SrvSurvey uses 1. Thus WayVR's submitted layers
composite above SrvSurvey's in this configuration. Raising SrvSurvey's placement
would change visual stacking, not connect WayVR's pointer to SrvSurvey's controls.
[`WayVR helpers`](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/wayvr/src/backend/openxr/helpers.rs),
[`LinuxOverlay.cpp`](../../src/SrvSurvey.OpenXrLayer/LinuxOverlay.cpp)

SrvSurvey already binds aim, trigger, grip and stick actions in its own OpenXR
session and raycasts its own panels. It now draws aiming beams from those same
poses and retains a cyan hit marker. The [cross-runtime beam investigation](vr-controller-beams.md)
records the shared renderer and SteamVR's separate native-laser API. Interaction initially
starts disabled, entering adjustment does not enable it, and the global shortcut
has no default chord. The draft exposes the same coordinator action through
desktop buttons and shows the live enabled/disabled state.
[`LinuxOverlay.cpp`](../../src/SrvSurvey.OpenXrLayer/LinuxOverlay.cpp), [`VrOverlayCoordinator`](../../src/SrvSurvey.Desktop/Platform/Overlay/VrOverlayCoordinator.cs), [`VrOverlayViewModel`](../../src/SrvSurvey.Desktop/ViewModels/VrOverlayViewModel.cs)

**Inference:** The missing on-screen activation/state and the difference between
the two pointers plausibly explain the interaction confusion. The earlier logs
cannot establish that this was the only cause in the user's session.

## Input ownership and returning to the game

**Source facts:** Monado's `handle_focused_client_events` focuses the primary
application and overlay sessions concurrently. The checked
`mnd_root_set_client_focused` handler is a no-op. `XR_EXTX_overlay` requires input
reads in one session not to consume the input available to another. Increasing
an action set's priority only resolves conflicts within its own session.
[`Monado process handling`](https://gitlab.freedesktop.org/monado/monado/-/blob/8b259763fdd23c46592fd4cdd30b4eea997d4b70/src/xrt/ipc/server/ipc_server_process.c),
[`Monado handlers`](https://gitlab.freedesktop.org/monado/monado/-/blob/8b259763fdd23c46592fd4cdd30b4eea997d4b70/src/xrt/ipc/server/ipc_server_handler.c),
[`OpenXR input`](https://github.com/KhronosGroup/OpenXR-Docs/blob/release-1.1.63/specification/sources/chapters/input.adoc),
[`overlay input rules`](https://github.com/KhronosGroup/OpenXR-Docs/blob/release-1.1.63/specification/sources/chapters/extensions/extx/extx_overlay.adoc)

WayVR's optional `InputBlocker` only excludes a client named `wayvr`. With
`block_game_input: true`, hovering a blocking WayVR window can mask SrvSurvey's
inputs as well as the game's. Hover exit clears those masks. Monado stores one
mask per target client; it does not arbitrate separate callers' leases.
Independent SrvSurvey writes would therefore race WayVR's writes.
[`WayVR blocker`](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/wayvr/src/backend/openxr/blocker.rs),
[`Monado handlers`](https://gitlab.freedesktop.org/monado/monado/-/blob/8b259763fdd23c46592fd4cdd30b4eea997d4b70/src/xrt/ipc/server/ipc_server_handler.c)

WayVR's physical keyboard/mouse `InputCapture` uses an evdev grab and is a
separate mechanism. The checked version's release shortcut is Super+Z.
`click_freeze_time_ms` stabilizes WayVR pointer motion after a click; it cannot
make foreign native quads interactive. On the inspected host, `block_game_input`
was false and click-freeze was zero. No local settings were changed.
[`InputCapture`](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/wayvr/src/backend/wayvr/input_capture.rs),
[`WayVR window input`](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/wayvr/src/overlays/wayvr.rs),
[`screen mirror input`](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/wayvr/src/overlays/screen/backend.rs)

**Decision:** Keep desktop/mirror editing usable without native pointer input.
Make SrvSurvey interaction explicit and self-releasing when enabled during
calibration. Preserve interaction that was already on before adjustment. Do not
infer exclusive game focus from an OpenXR focused state or add competing Monado
input masks. This stops SrvSurvey's controller handling when requested while
keeping WayVR desktops available; it does not prevent a bound game action from
also firing while SrvSurvey interaction is enabled.

## Why direct launching produces ghost windows and wrong geometry

**Source facts:** WayVR launches apps with its own Wayland socket and XWayland
display, plus `WAYVR_DISPLAY_AUTH` and toolkit backend hints. Avalonia's X11
backend connects to that display. SrvSurvey's default X11 tracker searches its connected X server. Its wrapper
can bridge a discovered/validated Gamescope display, but it has no general
WayVR-to-host display bridge. Thus an Elite mirror visible on the host desktop
does not establish that a directly launched SrvSurvey can discover or follow it.
[`WayVR launch environment`](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/wayvr/src/backend/wayvr/mod.rs),
[`X11GameWindowTracker`](../../src/SrvSurvey.Desktop/Platform/Overlay/X11GameWindowTracker.cs),
[`HostedOverlayWindow`](../../src/SrvSurvey.Desktop/Platform/Overlay/HostedOverlayWindow.cs)

Before this draft, `VrOverlayCalibrationSession` created a real `Window` per control/preview
surface, sets opacity zero, skips the taskbar, positions it outside the desktop,
then calls `Show()`. Those are mapped native windows, not offscreen roots.
[`calibration session`](../../src/SrvSurvey.Desktop/Platform/Overlay/VrOverlayCalibrationSession.cs),
[`Avalonia X11 mapping`](https://github.com/AvaloniaUI/Avalonia/blob/8eeda4f6f546165b3f72e63c9f42247abb306905/src/Avalonia.X11/X11WindowModes/DefaultWindowMode.cs)

In the inspected satellite source, mapping leads to an `xdg_toplevel` or popup;
opacity/taskbar hints do not exclude capture. WayVR creates a separate overlay
for a new toplevel and configures an initial size (default 1920×1080, subject to
size hints and launcher settings). That host resize can replace Avalonia's
auto-height layout. SrvSurvey's native quad derives its aspect ratio from the
captured content dimensions, so host stretching changes VR geometry too.
[`satellite role creation`](https://github.com/Supreeeme/xwayland-satellite/blob/3bc915f09dd62bb2651a715114f9d140344bc6c1/src/server/mod.rs),
[`satellite configure handling`](https://github.com/Supreeeme/xwayland-satellite/blob/3bc915f09dd62bb2651a715114f9d140344bc6c1/src/server/event.rs),
[`WayVR new toplevel`](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/wayvr/src/backend/wayvr/mod.rs),
[`Avalonia resize handling`](https://github.com/AvaloniaUI/Avalonia/blob/8eeda4f6f546165b3f72e63c9f42247abb306905/src/Avalonia.Controls/Window.cs),
[`OpenXrFramePacket`](../../src/SrvSurvey.Desktop/Platform/Overlay/OpenXrFramePacket.cs)

Moving a ghost window only moves WayVR's captured desktop quad. SrvSurvey's
native quad uses its separate calibration pose, explaining why the two do not
move together. The draft fixes this at the source by creating no OS window for
calibration. Its offscreen root retains a finite, fixed-width layout and updates
the render and hit-test bounds when content changes.

`override_redirect` is not a reliable escape: satellite classifies it as a popup,
then attaches/clamps it to a focused/hovered parent or falls back to a toplevel.
Avoiding native mapping is the relevant boundary.
[`satellite role classification`](https://github.com/Supreeeme/xwayland-satellite/blob/3bc915f09dd62bb2651a715114f9d140344bc6c1/src/xstate/mod.rs),
[`satellite popup/toplevel fallback`](https://github.com/Supreeeme/xwayland-satellite/blob/3bc915f09dd62bb2651a715114f9d140344bc6c1/src/server/mod.rs),
[`WayVR popup constraints`](https://github.com/wayvr-org/wayvr/blob/cb3aa42bd91aeda0e4d0de91593a6f878350c757/wayvr/src/backend/wayvr/comp.rs)

## Offscreen implementation direction

The target design is a render/input root that never maps an OS window, retaining
natural panel measurement, theme resources, bitmap rendering, nested control hit
testing, pointer capture and clean disposal. Keep normal desktop `Window`
registrations intact and give VR calibration a `TopLevel`-based surface
boundary. Live VR sources use this boundary when WayVR's launch marker is present on
Linux. Native runtime readiness activates the live hosts; disconnect/deactivation
parks them. The registry retains the existing shared-presentation visibility
contract and resolves each render source's actual top-level for pointer routing.
Source content keeps its bindings, natural width, theme and saved layout.
The registry synchronizes offscreen attachment and layout before notifying VR
publication observers of a newly visible panel. Resources and the overlay style
class are configured before the first content attachment captures typography
baselines. Scale is recomputed against the VR root before its first frame is
published. Hidden panels reattach through the same visibility boundary, without
waiting for the next host poll.

The isolated `OffscreenVrOverlayRoot` adapter uses an explicitly supplied
`OffscreenTopLevelImplBase` with no platform surfaces, and
`EmbeddableControlRoot.StartRendering()` to populate nested-control hit testing.
It measures within a finite 4096-unit ceiling, commits a finite client size,
refreshes that size when content changes, and parks inactive roots with rendering
stopped and content detached. Roots are reused across selection, calibration,
route and connection changes, then disposed at coordinator teardown. A
`VrOverlaySurface` descriptor carries `TopLevel` and render source; desktop
`RegisteredOverlayWindow` placement remains intact.
[`adapter`](../../src/SrvSurvey.Desktop/Platform/Overlay/OffscreenVrOverlayRoot.cs),
[`surface boundary`](../../src/SrvSurvey.Desktop/Platform/Overlay/VrOverlaySurface.cs),
[`embedding root`](https://github.com/AvaloniaUI/Avalonia/blob/8eeda4f6f546165b3f72e63c9f42247abb306905/src/Avalonia.Controls/Embedding/EmbeddableControlRoot.cs),
[`offscreen implementation base`](https://github.com/AvaloniaUI/Avalonia/blob/8eeda4f6f546165b3f72e63c9f42247abb306905/src/Avalonia.Controls/Embedding/Offscreen/OffscreenTopLevelImpl.cs)

Avalonia 12.1.3 allocates and registers a compositor for each offscreen backend,
without unregistering that compositor when a root is disposed. The calibration
session therefore retains a pool bounded by its peak concurrent surface count,
rather than allocating new roots on each edit or reconnect. Parked roots stop
rendering and release their content. This bounds retained compositor resources
for the application coordinator; it does not repair Avalonia's underlying
process-lifetime compositor registration.
[`offscreen backend constructor`](https://github.com/AvaloniaUI/Avalonia/blob/8eeda4f6f546165b3f72e63c9f42247abb306905/src/Avalonia.Controls/Embedding/Offscreen/OffscreenTopLevelImpl.cs),
[`compositor registration`](https://github.com/AvaloniaUI/Avalonia/blob/8eeda4f6f546165b3f72e63c9f42247abb306905/src/Avalonia.Base/Rendering/Composition/Server/ServerCompositor.cs)

**Avalonia upgrade risk:** This embedding base is unstable. The actual 12.1.3
NuGet reference assemblies hide mouse-device constructors and prevent client
implementations of the platform interfaces. The base's legacy mouse getter is
not used by this rendering/input path in 12.1.3; the adapter returns no raw
mouse device and routes synthesized VR events through `VrOverlayInputRouter`. No
private API opt-in or warning suppression is added. Revalidate compilation,
layout, click-on-release, focus, growth/shrink and disposal on every Avalonia
upgrade. The compiler currently accepts this base without warnings; a later
release can change that contract and require an upstream adapter change.

Gemini's external proof against the shipped NuGet packages passed with zero
warnings and created zero X11 windows under Xvfb. Nonblank frames matched a
mapped window baseline at 712 logical pixels and at 360 logical pixels with 2x
rendering. It exercised default click-on-release and click-on-press buttons,
toggles, list selection/focus, numeric wheel input, dynamic height, and
disposal/recreation of 16 roots. This was a local API/renderer proof, not
headset acceptance.

Rejected alternatives were a parameterless embedding root (unsupported on X11),
a detached control (no top-level resources/hit testing), and an unmapped `Window`
subclass (no accessible renderer start, so nested release-click checks failed).
[`X11 embedding support`](https://github.com/AvaloniaUI/Avalonia/blob/8eeda4f6f546165b3f72e63c9f42247abb306905/src/Avalonia.X11/X11Platform.cs),
[`Avalonia input hit testing`](https://github.com/AvaloniaUI/Avalonia/blob/8eeda4f6f546165b3f72e63c9f42247abb306905/src/Avalonia.Base/Input/InputExtensions.cs)

## Validation and remaining acceptance

The production adapter was also checked under X11/Xvfb using the actual desktop
assembly and calibration session. It rendered `PlotAdjustVR` at 712×410 and
`PlotJumpInfo` at 600×261 with nonblank pixels, delivered exactly one nested
click-on-release, exposed no native platform handles, and created zero X11
windows. This confirms the no-window boundary without a WayVR or headset session.

The live-panel X11 check reused a root across three open/close cycles, applied
model color changes and a 250-to-720 pixel width change, and delivered exactly
one click-on-release each cycle. No additional X11 window became mapped. A real
`JumpInfoOverlayWindow` factory also rendered its detached content at 600×132
with nonblank pixels and no mapped desktop window. A fresh first-open check
at 2× source-display scaling also verified the panel's 10-unit header font,
600×132 frame and zero mapped windows. Publication regressions inspect the
first synchronous visibility notification, including legacy scale conversion
and restoring a user-hidden surface before any host poll. These checks exercise the
production adapter on X11; they do not emulate WayVR's compositor or physical
Quest controller tracking. The automated integration test separately connects
a stub VR runtime to a live host with no available desktop game window,
publishes its panel, clicks outside calibration, disables/re-enables VR, and
closes the host at coordinator teardown.

The follow-up X11 check also detached and reattached a root at a different width,
delivered a click to its replacement content, and reopened calibration three times.
It retained exactly two calibration roots, kept inactive roots hidden with no
content, and again created zero X11 windows.

Automated regression cases cover activation without a global shortcut, failed
activation remaining disabled, adjustment closing with prior interaction on/off,
and calibration geometry under a 1920×1080 host layout. The geometry regression
failed before the sizing fix (712×410 became 1920×1080). Reversing the release
guard makes both prior-state cases fail. Existing VR controller and calibration
tests cover nested controls, captures, drags and surface replacement separately.

Before leaving draft, check a live headset: native pointer aim/click/scroll,
preview plane/depth dragging, save/close and return to game, WayVR dashboard
occlusion, reconnect, and unchanged SteamVR behavior. For direct-app headset acceptance, additionally prove zero extra WayVR windows, stable aspect ratios,
correct theme rendering and live panels without a host-display game window. The
installed AppImage connection-only probe detected WiVRn 26.11 and a headset with
exit code 0; it created no overlay session. No physical-headset interaction
acceptance or new installation was performed for this draft.
