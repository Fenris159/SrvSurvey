# Cross-brand VR controller aiming beams

Date checked: 2026-11-30.

This note captures primary-source findings and integration constraints for
controller aiming beams across all VR overlay routes in SrvSurvey (draft PR #286,
branch `wayvr-overlay-interaction`). It covers SteamVR/OpenVR, the Windows
VDXR/OpenXR D3D11 implicit layer, and the Linux WiVRn/Monado OpenXR Vulkan
overlay. Exclusive cross-app focus ownership and unrelated overlay redesigns are
out of scope.

## Implemented scope

The branch implements the native SteamVR laser flag with transactional rollback,
a shared original OpenXR ribbon renderer, two tracked-hand guides, and all five
core OpenXR 1.0 controller profiles on Windows and Linux. Windows merges only
profiles requested by the game; fallback suggestions are deferred until attachment
when the game has no successful profile suggestions. Guides follow the
existing interaction toggle for both live panels and calibration. Advertised panels and a visible hit
marker take priority over optional beams under a tight composition-layer budget.
The shared renderer draws tapered translucent guides, fades misses after three
metres, and changes color on hover and press. No Meta SDK code or assets are used.
Vendor-specific profile extensions and changes to cross-application input focus
remain recommendations for future work.

The source audit below records the pre-change behavior and implementation
constraints; hardware acceptance cases remain unverified.

## Summary and recommended integration

| Route | Implementation files | Recommended beam path | Key constraint |
| --- | --- | --- | --- |
| SteamVR / OpenVR (Valve Index, HTC Vive/Cosmos/Focus, Pimax, Bigscreen Beyond, Pico via SteamVR/VD/ALVR, WMR for SteamVR, Meta via Link/Air Link/Steam Link/VD/ALVR, Custom OpenVR) | [`OpenVrRuntime.cs`](../../src/SrvSurvey.Desktop/Platform/Overlay/OpenVrRuntime.cs) | Enable OpenVR's runtime laser mouse mode with `VROverlayFlags.MakeOverlaysInteractiveIfVisible` inside the existing interaction transaction; keep `VROverlayInputMethod.Mouse`, `SendVRSmoothScrollEvents`, and default `HideLaserIntersection = false`. Do **not** draw a second app-owned OpenVR ray. | Blocks scene-app controller input while any flagged overlay is visible; requires atomic rollback on failure, disable, and teardown, plus applying the flag to newly created overlays in `GetOrCreateHandle()`. |
| Windows OpenXR D3D11 implicit layer (VDXR via OpenComposite merged input or EDVR frame-driven input) | [`Layer.cpp`](../../src/SrvSurvey.OpenXrLayer/Layer.cpp), [`OpenXrInteraction.h`](../../src/SrvSurvey.OpenXrLayer/OpenXrInteraction.h), [`PointerInteraction.h`](../../src/SrvSurvey.OpenXrLayer/PointerInteraction.h), [`OpenXrOverlayRuntime.cs`](../../src/SrvSurvey.Desktop/Platform/Overlay/OpenXrOverlayRuntime.cs) | Render clean-room, view-billboarded `XrCompositionLayerQuad` beam ribbon(s) from shared `PointerInteraction.h` beam state before the existing cyan cursor quad. Extend `InteractionActions` from Touch-only to all 5 core OpenXR 1.0 profiles with per-profile suggestion merging. | VDXR reports `ovrMaxLayerCount = 16`, rejects non-unit quad quaternions with `XR_ERROR_POSE_INVALID` (which latches `s.failed`), and prioritizes `valve/index_controller` over Touch when `EmulateIndexControllers` is enabled. |
| Linux OpenXR Vulkan overlay (WiVRn and Monado via `XR_EXTX_overlay`) | [`LinuxOverlay.cpp`](../../src/SrvSurvey.OpenXrLayer/LinuxOverlay.cpp), [`LinuxOverlay.h`](../../src/SrvSurvey.OpenXrLayer/LinuxOverlay.h), [`PointerInteraction.h`](../../src/SrvSurvey.OpenXrLayer/PointerInteraction.h), [`LinuxOpenXrOverlayRuntime.cs`](../../src/SrvSurvey.Desktop/Platform/Overlay/LinuxOpenXrOverlayRuntime.cs) | Share the same beam state, billboard math, and static RGBA8 ribbon texture as Windows; submit beam quad(s) before the cursor quad within `maxLayers`. Keep the 5 core OpenXR 1.0 profiles (already sufficient for WiVRn fallback); optionally enable advertised extensions (starting with `XR_KHR_generic_controller`) on direct Monado. | `maxLayers` is clamped to `MaximumOverlays = 16` (`LinuxOverlay.cpp:635`). Keep fail-closed pointer suppression if cursor visuals fail or the budget drops below 2 layers. |

**Evidence limit:** Every conclusion below is grounded in first-party headers,
specifications, and pinned upstream runtime source code. No physical headset
testing was performed for this report; live verification on SteamVR (Windows and
Linux), Quest/Pico/Focus over VDXR (OpenComposite and EDVR), and WiVRn/Monado
remains required before leaving draft.

## Checked upstream versions and repository baseline

| Component | Checked version / pinned revision | License |
| --- | --- | --- |
| SrvSurvey branch | `wayvr-overlay-interaction` at `505f074b` | GPL-3.0-or-later |
| OpenVR managed binding | `OVRSharp` `1.2.0` (`IVROverlay_025`, `IVRSystem_022`, `IVRRenderModels_006`), matching `ValveSoftware/openvr` [`v1.16.8`](https://github.com/ValveSoftware/openvr/tree/v1.16.8) | BSD-3-Clause |
| OpenVR native client binaries | `JeppDev.OpenVR.Binaries` `2.15.6`; upstream `ValveSoftware/openvr` `master` [`09240643`](https://github.com/ValveSoftware/openvr/tree/0924064316de3effbcd1acf1e309182a2deb1c05) (`IVROverlay_028`) | BSD-3-Clause |
| OpenXR specification & SDK | `KhronosGroup/OpenXR-Docs` & `OpenXR-SDK` [`release-1.1.63`](https://github.com/KhronosGroup/OpenXR-Docs/tree/release-1.1.63) | Apache-2.0 / CC-BY-4.0 |
| VirtualDesktop-OpenXR (VDXR) | `mbucchia/VirtualDesktop-OpenXR` [`560f4b0d`](https://github.com/mbucchia/VirtualDesktop-OpenXR/tree/560f4b0dc62eac7e0b255f041797832389aec803); submodule `mbucchia/LibOVR` [`3621783c`](https://github.com/mbucchia/LibOVR/tree/3621783c2540db1ad0f68f85d9d30fafa3f7e8b7) | MIT (VDXR) |
| WiVRn & Monado | `WiVRn/WiVRn` [`b0c05813`](https://github.com/WiVRn/WiVRn/tree/b0c05813fec30edaca338ece79ab9910999dff87); pinned Monado [`8b259763`](https://gitlab.freedesktop.org/monado/monado/-/tree/8b259763fdd23c46592fd4cdd30b4eea997d4b70) (main checked at [`55a136fc`](https://gitlab.freedesktop.org/monado/monado/-/tree/55a136fcec43eeec3a54d06091cbd5aa32009aa2)) | GPL-3.0 (WiVRn) / BSL-1.0 (Monado) |
| OpenComposite (`OpenOVR`) | `znixian/OpenOVR` [`cff07db7`](https://gitlab.com/znixian/OpenOVR/-/tree/cff07db75c4823afe93ed7027b03d5f7bc86f164) | GPL-3.0 |
| WayVR (OpenXR beam reference) | `wayvr-org/wayvr` [`5b971908`](https://github.com/wayvr-org/wayvr/tree/5b9719083cd19fb4cff604572cac88c65be63126) | GPL-3.0 |
| Meta OpenXR SDK (`SimpleBeamRenderer` / `ovrBeamRenderer`) | `meta-quest/Meta-OpenXR-SDK` [`bbed2f20`](https://github.com/meta-quest/Meta-OpenXR-SDK/tree/bbed2f20e38a5df7113630771c83cb8279e4fc26) | **Oculus SDK License Agreement** (proprietary; GPL-incompatible) |
| Meta XR Interaction SDK (`ControllerRayVisual`) | [Unity Interaction SDK v209 API reference](https://developers.meta.com/vr/reference/interaction/v209/class_oculus_interaction_controller_ray_visual) | Proprietary Meta SDK terms |

### Baseline before this change (`505f074b`)

- **Shared pointer math** ([`PointerInteraction.h`](https://github.com/Fenris159/SrvSurvey/blob/505f074b/src/SrvSurvey.OpenXrLayer/PointerInteraction.h#L113-L211)):
  `PointerUpdate` returns only `events` and `std::optional<PointerHit> cursor`.
  When interaction is active and no panel is hit, `PointerInteraction::Update()`
  returns an empty `cursor` and no active-hand ray pose, so backends have
  nothing to render until a ray intersects a panel.
- **OpenXR visuals** ([`Layer.cpp`](https://github.com/Fenris159/SrvSurvey/blob/505f074b/src/SrvSurvey.OpenXrLayer/Layer.cpp#L501-L536),
  [`LinuxOverlay.cpp`](https://github.com/Fenris159/SrvSurvey/blob/505f074b/src/SrvSurvey.OpenXrLayer/LinuxOverlay.cpp#L23-L45),
  [`LinuxOverlay.cpp`](https://github.com/Fenris159/SrvSurvey/blob/505f074b/src/SrvSurvey.OpenXrLayer/LinuxOverlay.cpp#L1766-L1797)):
  both backends upload a `32×32` straight-alpha cyan dot (`RGB(32, 200, 255)`
  center, `RGB(255, 255, 255)` rim, `0.012 m × 0.012 m`, offset `+0.002 m` along
  panel `+Z`) only when `pointer.cursor` is set. Neither backend renders a beam.
- **OpenVR runtime** ([`OpenVrRuntime.cs`](https://github.com/Fenris159/SrvSurvey/blob/505f074b/src/SrvSurvey.Desktop/Platform/Overlay/OpenVrRuntime.cs#L52-L54),
  [`OpenVrRuntime.cs`](https://github.com/Fenris159/SrvSurvey/blob/505f074b/src/SrvSurvey.Desktop/Platform/Overlay/OpenVrRuntime.cs#L247-L389),
  [`OpenVrRuntime.cs`](https://github.com/Fenris159/SrvSurvey/blob/505f074b/src/SrvSurvey.Desktop/Platform/Overlay/OpenVrRuntime.cs#L495-L521)):
  creates non-dashboard overlays via `CreateOverlay()`, toggles
  `VROverlayInputMethod.Mouse` and `VROverlayFlags.SendVRSmoothScrollEvents`,
  and polls `VREvent_Mouse*` / `VREvent_Scroll*`. It never sets
  `VROverlayFlags.MakeOverlaysInteractiveIfVisible`.

## 1. SteamVR / OpenVR aiming beams

### Primary-source API audit

Inspection of `OVRSharp.dll` (`1.2.0`, binding `IVROverlay_025`),
`ValveSoftware/openvr` [`v1.16.8/headers/openvr.h`](https://github.com/ValveSoftware/openvr/blob/v1.16.8/headers/openvr.h#L3678-L3756),
and `master` [`headers/openvr.h`](https://github.com/ValveSoftware/openvr/blob/0924064316de3effbcd1acf1e309182a2deb1c05/headers/openvr.h#L4050-L4161)
establishes the exact status of each OpenVR overlay laser API:

| API / Flag | Present in `OVRSharp 1.2.0` (`IVROverlay_025`)? | Primary-source behavior and verdict |
| --- | --- | --- |
| `VROverlayFlags_MakeOverlaysInteractiveIfVisible` (`1 << 16`) | **Yes** (`65536`) | Added in OpenVR `v1.1.3b` (2018-11-27). Header: *"If this is set and the overlay's input method is not none, the system-wide laser mouse mode will be activated whenever this overlay is visible."* ([`v1.16.8`](https://github.com/ValveSoftware/openvr/blob/v1.16.8/headers/openvr.h#L3735-L3737), [`master`](https://github.com/ValveSoftware/openvr/blob/0924064316de3effbcd1acf1e309182a2deb1c05/headers/openvr.h#L4108-L4110)). **Use this.** |
| `VROverlayFlags_HideLaserIntersection` (`1 << 19`) | **Yes** (`524288`) | Added in `v1.8.19`. Suppresses SteamVR's laser intersection splat ("blob") over that overlay so the app can draw its own cursor ([`v1.16.8`](https://github.com/ValveSoftware/openvr/blob/v1.16.8/headers/openvr.h#L3746-L3748)). Leave **unset (`false`)** so SteamVR draws its native cursor dot. |
| `ShowLaserIntersection` | **No** (does not exist) | No such flag or method exists in `v1.16.8` or `master`. Native intersection display is the default when `HideLaserIntersection` is `false`. |
| `VROverlayFlags_EnableControlBarKeyboard` (`1 << 24`) | **No** (added in `v2.0.10`) | Dashboard control-bar button to toggle the virtual keyboard ([`master`](https://github.com/ValveSoftware/openvr/blob/0924064316de3effbcd1acf1e309182a2deb1c05/headers/openvr.h#L4136-L4137)). Unrelated to aiming beams. |
| `HandleControllerOverlayInteractionAsMouse` | **No** (removed) | Removed by Valve in OpenVR `v1.0.12` (2018-01-09); replaced by `VROverlayInputMethod_Mouse` + `MakeOverlaysInteractiveIfVisible` ([Valve #712](https://github.com/ValveSoftware/openvr/issues/712)). |
| `VROverlayFlags_EnableClickStabilization` (`1 << 27`) | **No** (added in `v2.0.10`) | Stabilizes laser clicks ([`master`](https://github.com/ValveSoftware/openvr/blob/0924064316de3effbcd1acf1e309182a2deb1c05/headers/openvr.h#L4148-L4150)). Not exposed by `OVRSharp 1.2.0`; optional future polish only if migrating off OVRSharp. |

### Why runtime laser mode beats an app-drawn OpenVR beam

**Source facts:**

- For non-dashboard overlays created with `CreateOverlay()`, setting
  `VROverlayInputMethod_Mouse` alone does not activate SteamVR's laser mouse
  mode while the dashboard is closed ([Valve #712](https://github.com/ValveSoftware/openvr/issues/712),
  [Valve #1290](https://github.com/ValveSoftware/openvr/issues/1290),
  [Valve #1429](https://github.com/ValveSoftware/openvr/issues/1429)).
- Setting `VROverlayFlags_MakeOverlaysInteractiveIfVisible` together with
  `VROverlayInputMethod_Mouse` places SteamVR into system-wide laser mouse mode
  whenever the overlay is visible: SteamVR draws controller models, the laser
  beam (even while pointing into empty space, and clipped with the intersection
  splat on hit), dispatches `VREvent_Mouse*` and `VREvent_ScrollSmooth`, and
  blocks scene-app controller input ([Valve `v1.1.3b` release notes](https://github.com/ValveSoftware/openvr/releases/tag/v1.1.3b),
  [Valve #1236](https://github.com/ValveSoftware/openvr/issues/1236),
  [Valve #1354](https://github.com/ValveSoftware/openvr/issues/1354)).
- SteamVR has **no `HideLaserPointer` flag** ([Valve #1236](https://github.com/ValveSoftware/openvr/issues/1236)).
  Drawing a custom OpenVR beam overlay alongside `MakeOverlaysInteractiveIfVisible`
  would therefore guarantee **double lasers**.
- Drawing an app-owned OpenVR beam without `MakeOverlaysInteractiveIfVisible` is
  also a poor fit:
  - `SetOverlayTransformTrackedDeviceComponent()` overlays explicitly cannot
    receive mouse events ([`v1.16.8/headers/openvr.h:3980-3981`](https://github.com/ValveSoftware/openvr/blob/v1.16.8/headers/openvr.h#L3980-L3981)).
  - Outside the dashboard, `GetPrimaryDashboardDevice()` returns
    `k_unTrackedDeviceIndexInvalid`, and `VREvent_Mouse*` does not reliably
    identify the active laser controller ([Valve #1492](https://github.com/ValveSoftware/openvr/issues/1492)).
  - Replacing native `VROverlayInputMethod_Mouse` with `ComputeOverlayIntersection`
    + `IVRInput` + custom beam overlays would duplicate SteamVR's laser input
    stack across every OpenVR controller profile and lose native mouse/scroll
    translation.
- Using `MakeOverlaysInteractiveIfVisible` automatically covers every SteamVR
  controller brand and bridge routed through `OpenVrRuntime` (Index, Vive,
  Pimax, Bigscreen Beyond, Pico, WMR for SteamVR, Meta Link/Air Link/Steam
  Link/Virtual Desktop SteamVR/ALVR) using SteamVR's own per-controller laser
  tip geometry. Note that SteamVR controls the laser beam's visual color/style;
  custom SrvSurvey colors apply only to the OpenXR backends.

### OpenVR runtime caveats and required safeguards

1. **Global scene-input blocking & atomic rollback:** Because
   `MakeOverlaysInteractiveIfVisible` blocks Elite Dangerous controller input
   while active ([Valve `v1.1.3b`](https://github.com/ValveSoftware/openvr/releases/tag/v1.1.3b),
   [Valve #1429](https://github.com/ValveSoftware/openvr/issues/1429)), enabling
   and disabling it must stay inside `OpenVrRuntime.UpdateOverlayInputMethods`'s
   atomic rollback transaction (matching `SendVRSmoothScrollEvents`), and
   `GetOrCreateHandle()` ([`OpenVrRuntime.cs:511-512`](../../src/SrvSurvey.Desktop/Platform/Overlay/OpenVrRuntime.cs#L511-L512))
   must apply both flags to overlays created after interaction is already on.
   Disabling interaction should clear `MakeOverlaysInteractiveIfVisible` and
   `SendVRSmoothScrollEvents` and restore `VROverlayInputMethod.None`; teardown
   (`RemoveOverlay`/`Shutdown`) already hides and destroys handles.
2. **Visibility precondition:** SteamVR activates laser mouse mode only while at
   least one flagged overlay is visible (`ShowOverlay`). If the user toggles
   interaction on with zero visible overlays, no laser appears until an overlay
   is shown.
3. **Dashboard interruption / focus loss:** Non-`VisibleInDashboard` overlays are
   hidden by SteamVR when the dashboard opens, and SteamVR takes over the laser.
   `OpenVrRuntime.TryCreatePointerEvent()` ([`OpenVrRuntime.cs:530-537`](../../src/SrvSurvey.Desktop/Platform/Overlay/OpenVrRuntime.cs#L530-L537))
   ignored `VREvent_FocusLeave` at the audited baseline, `VREvent_DashboardActivated`, and
   `VREvent_OverlayHidden`; if a trigger drag is held when the dashboard opens,
   emitting `Reset` on overlay-hidden/focus-leave prevents stale drag capture.
4. **Custom OpenVR and Linux SteamVR limits:** `MakeOverlaysInteractiveIfVisible`
   is guaranteed only on SteamVR's compositor (`IVROverlay_025` is retained by
   `openvr_api` `2.15.6`). Third-party `custom-openvr` compositors may not
   implement this flag (OpenComposite and xrizer are already blocked on Linux by
   [`LinuxVrRuntimeInspector.cs`](../../src/SrvSurvey.Desktop/Platform/Overlay/LinuxVrRuntimeInspector.cs#L57-L63)).
   SteamVR for Linux remains experimental and needs live hardware confirmation.

## 2. Meta SDK visual & geometry reference (clean-room inspiration)

### Licensing boundary

`meta-quest/Meta-OpenXR-SDK` ([`LICENSE.txt`](https://github.com/meta-quest/Meta-OpenXR-SDK/blob/bbed2f20e38a5df7113630771c83cb8279e4fc26/LICENSE.txt))
and Meta's Unity Interaction SDK are governed by the proprietary **Oculus SDK
License Agreement** ([Meta license page](https://developers.meta.com/vr/licenses/oculussdk/)).
SrvSurvey is **GPL-3.0-or-later** ([`LICENSE`](../../LICENSE)). Do **not**
import Meta source files, shaders, or textures; use only clean-room math and
visual design conventions.

### Visual & drawing takeaways from first-party Meta references

1. **View-oriented ribbon billboarding** (`ovrBeamRenderer::FrameInternal`,
   [`BeamRenderer.cpp:379-407`](https://github.com/meta-quest/Meta-OpenXR-SDK/blob/bbed2f20e38a5df7113630771c83cb8279e4fc26/Samples/SampleXrFramework/Src/Render/BeamRenderer.cpp#L379-L407)):
   - Compute `beamVector = end - start`, `beamCenter = start + 0.5 * beamVector`,
     and `beamDir = normalize(beamVector)`.
   - Compute a width axis perpendicular to both the ray and the head-to-beam
     vector (`cross(beamDir, viewToCenter)`) so a single flat quad always faces
     the viewer regardless of controller roll.
   - Contrast with WayVR's [`lines.rs:124-143`](https://github.com/wayvr-org/wayvr/blob/5b9719083cd19fb4cff604572cac88c65be63126/wayvr/src/backend/openxr/lines.rs#L124-L143),
     which also renders OpenXR beams as `XrCompositionLayerQuad` (`LINE_WIDTH = 0.002 m`)
     but snaps between four 90-degree rotations around the beam axis. Continuous
     axial billboarding avoids thin edge-on views at 45-degree angles and never
     pops between quadrants.
2. **Soft radial core + longitudinal fade** (`parametricFragmentSrc`,
   [`BeamRenderer.cpp:80-90`](https://github.com/meta-quest/Meta-OpenXR-SDK/blob/bbed2f20e38a5df7113630771c83cb8279e4fc26/Samples/SampleXrFramework/Src/Render/BeamRenderer.cpp#L80-L90);
   [`SimpleBeamRenderer.h:82-104`](https://github.com/meta-quest/Meta-OpenXR-SDK/blob/bbed2f20e38a5df7113630771c83cb8279e4fc26/Samples/SampleXrFramework/Src/Render/SimpleBeamRenderer.h#L82-L104)):
   - Across width: bright inner core fading smoothly to `alpha = 0` at both
     edges (`sideFade = 1 - |2u - 1|`), which prevents shimmering/aliasing on a
     millimeter-scale beam.
   - Along length: soft fade-in near the controller origin (avoids a harsh
     rectangular butt where the beam emerges) and quadratic fade-out toward the
     far end (`1 - v²`) for an unhit guide beam.
   - `SimpleBeamRenderer` pairs a short `0.5 m` visual beam (cyan-blue
     `{0.5, 0.8, 1.0}`) with a separate hit reticle shown **only** when a UI
     surface is hit (`device.hitObject`).
3. **State-driven visual feedback & decoupled visual length**
   ([`Oculus.Interaction.ControllerRayVisual`](https://developers.meta.com/vr/reference/interaction/v209/class_oculus_interaction_controller_ray_visual)):
   - `MaxRayVisualLength` explicitly decouples the **idle visual guide length**
     from the logical raycast range (`PointerInteraction.h:106` raycasts up to
     `100 m`, whereas a short `~0.5–1.5 m` fading guide when unhit avoids
     cluttering the cockpit or visually piercing distant geometry under
     painter's-algorithm composition).
   - Two-tone inner/outer styling (`HoverColor0`/`HoverColor1`) shifts to a
     distinct selection pair (`SelectColor0`/`SelectColor1`) when pressed/captured,
     giving immediate visual feedback on trigger press and drag.

### Adapting the billboard math to `XrCompositionLayerQuad`

OpenXR 1.1.63 ([`rendering.adoc:1418-1430`](https://github.com/KhronosGroup/OpenXR-Docs/blob/release-1.1.63/specification/sources/chapters/rendering.adoc#L1418-L1430))
defines `XrCompositionLayerQuad` as a **front-face-only** planar quad centered
at `pose.position`, spanning `size.width` along local `X` and `size.height`
along local `Y`, with front normal along local `+Z` (back faces must not be
drawn):

- Let `start = origin + beamDir * startOffset` (small near offset, e.g. `0.02 m`,
  clamped when `hit.distance` is very close) and `end = origin + beamDir * beamLength`
  (clipped to `hit.distance` on hover/capture, or a finite guide length on miss).
- Set quad center `P = 0.5 * (start + end)` and `size = {beamWidth, length}`
  (skip emitting if `length` is below a small epsilon, e.g. `0.01 m`).
- Build a right-handed orthonormal basis `[X, Y, Z]` with local `+Y = beamDir`
  (pointing `start → end`) and local `+Z` facing the head (`viewPos`):
  - `toView = viewPos - P`
  - `X = cross(Y, toView)`; if `|X| < ε` (controller aimed directly toward or
    away from the head), fall back to projecting a controller-local axis (e.g.,
    controller `+X` or `+Y`, then world `+Y`/`+X`) orthogonal to `Y`.
  - Normalize `X`, then set `Z = cross(X, Y)` (guarantees `dot(Z, toView) >= 0`,
    so the front face always faces the viewer!).
  - Convert `[X, Y, Z]` to a **strictly normalized, finite unit quaternion**.
- **Safety-critical VDXR validation check:** VDXR checks
  `Quaternion::IsNormalized(quad.pose.orientation)` in
  [`frame.cpp:850-852`](https://github.com/mbucchia/VirtualDesktop-OpenXR/blob/560f4b0dc62eac7e0b255f041797832389aec803/virtualdesktop-openxr/frame.cpp#L850-L852)
  and returns `XR_ERROR_POSE_INVALID` for the entire `xrEndFrame` call if it
  fails. In [`Layer.cpp:746-751`](../../src/SrvSurvey.OpenXrLayer/Layer.cpp#L746-L751),
  any failed `endFrame` sets `s.failed = true` and disables overlays until Elite
  restarts. Normalizing and finiteness-checking the beam quaternion before
  submission is therefore mandatory.
- **Texture upload & atlas caution:** Use a tiny static straight-alpha RGBA8
  texture (e.g. `16×64`, 4 KiB) uploaded once per session (zero per-frame GPU
  uploads). If using separate textures for idle/hover/select states, prefer
  separate tiny swapchains rather than unpadded side-by-side sub-rects in one
  swapchain, because compositors sample with bilinear filtering (`clamp_to_edge`
  in WiVRn [`layer_squasher.cpp:742`](https://github.com/WiVRn/WiVRn/blob/b0c05813fec30edaca338ece79ab9910999dff87/server/compositor/layer_squasher.cpp#L742)),
  which can bleed across sub-rect seams. Note also that
  [`LayerTests.cpp:161-166`](../../src/SrvSurvey.OpenXrLayer/tests/LayerTests.cpp#L161-L166)
  identifies the cursor texture solely by `desc.Width == 32`; using a beam width
  other than `32` (or narrowing that test check to `Width == 32 && Height == 32`)
  avoids colliding with the cursor readback test.

## 3. Cross-brand OpenXR interaction profiles and Windows extension constraints

### OpenXR 1.0 core vs OpenXR 1.1 / extension-gated profiles

In OpenXR [`release-1.1.63/semantic_paths.adoc`](https://github.com/KhronosGroup/OpenXR-Docs/blob/release-1.1.63/specification/sources/chapters/semantic_paths.adoc#L665-L1472):

- **Core OpenXR 1.0 (zero extensions required; valid on both 1.0 and 1.1 instances):**
  1. `/interaction_profiles/oculus/touch_controller` (`aim/pose`, `trigger/value`, `squeeze/value`, `thumbstick/click`, `thumbstick`)
  2. `/interaction_profiles/valve/index_controller` (`aim/pose`, `trigger/value`, `squeeze/value`, `thumbstick/click`, `thumbstick`)
  3. `/interaction_profiles/microsoft/motion_controller` (`aim/pose`, `trigger/value`, `squeeze/click`, `thumbstick/click`, `thumbstick`)
  4. `/interaction_profiles/htc/vive_controller` (`aim/pose`, `trigger/value`, `squeeze/click`, `trackpad/click`, `trackpad`)
  5. `/interaction_profiles/khr/simple_controller` (`aim/pose`, `select/click`)
- **Promoted in OpenXR 1.1 (require an explicit instance extension on OpenXR 1.0 instances):**
  `bytedance/pico_neo3_controller` & `bytedance/pico4_controller` (`XR_BD_controller_interaction`),
  `htc/vive_focus3_controller` (`XR_HTC_vive_focus3_controller_interaction`),
  `htc/vive_cosmos_controller` (`XR_HTC_vive_cosmos_controller_interaction`),
  `hp/mixed_reality_controller` (`XR_EXT_hp_mixed_reality_controller`),
  `samsung/odyssey_controller` (`XR_EXT_samsung_odyssey_controller`),
  `facebook/touch_controller_pro` (`XR_FB_touch_controller_pro`, OpenXR 1.1 core path `meta/touch_pro_controller`),
  `meta/touch_controller_plus` (`XR_META_touch_controller_plus`, OpenXR 1.1 core path `meta/touch_plus_controller`).
- **Extension-only cross-brand fallbacks:**
  - `XR_KHR_generic_controller` (`/interaction_profiles/khr/generic_controller`):
    defines `aim/pose`, `trigger/value`, `squeeze/value`, `thumbstick/click`,
    `thumbstick` ([`khr_generic_controller.adoc:106-120`](https://github.com/KhronosGroup/OpenXR-Docs/blob/release-1.1.63/specification/sources/chapters/extensions/khr/khr_generic_controller.adoc#L106-L120)).
    Runtimes prefer hardware-specific profiles when suggested and fall back to
    `generic_controller` before degrading to 1-button `simple_controller`.
  - `XR_EXT_hand_interaction` (`/interaction_profiles/ext/hand_interaction_ext`):
    defines `aim/pose`, `aim_activate_ext/value` / `pinch_ext/value`,
    `grasp_ext/value` ([`ext_hand_interaction.adoc:284-302`](https://github.com/KhronosGroup/OpenXR-Docs/blob/release-1.1.63/specification/sources/chapters/extensions/ext/ext_hand_interaction.adoc#L284-L302)).

### Windows VDXR (`OpenXrInteraction.h`) — verified constraints for multi-profile expansion

**Source facts in `VirtualDesktop-OpenXR` (`560f4b0d`):**

1. **VDXR maps exactly the 5 core OpenXR 1.0 profiles:**
   `m_controllerMappingTable` ([`mappings.cpp:46-93`](https://github.com/mbucchia/VirtualDesktop-OpenXR/blob/560f4b0dc62eac7e0b255f041797832389aec803/virtualdesktop-openxr/mappings.cpp#L46-L93))
   and `rebindControllerActions()` ([`action.cpp:1699-1732`](https://github.com/mbucchia/VirtualDesktop-OpenXR/blob/560f4b0dc62eac7e0b255f041797832389aec803/virtualdesktop-openxr/action.cpp#L1699-L1732))
   select and map **only** those 5 profiles (`oculus/touch_controller`,
   `valve/index_controller`, `microsoft/motion_controller`, `htc/vive_controller`,
   `khr/simple_controller`), regardless of whether the Virtual Desktop headset is
   Quest, Pico, Vive Focus, or Play For Dream (Virtual Desktop's OVR shim
   presents all controllers as Touch under the hood, `action.cpp:1651-1654`).
2. **Concrete bug in the pre-change Touch-only `OpenXrInteraction.h` (`EmulateIndexControllers`):**
   When Virtual Desktop's `EmulateIndexControllers` setting is enabled
   ([`system.cpp:553`](https://github.com/mbucchia/VirtualDesktop-OpenXR/blob/560f4b0dc62eac7e0b255f041797832389aec803/virtualdesktop-openxr/system.cpp#L553)),
   VDXR checks `m_suggestedBindings.find("/interaction_profiles/valve/index_controller")`
   **before** `oculus/touch_controller` ([`action.cpp:1700-1706`](https://github.com/mbucchia/VirtualDesktop-OpenXR/blob/560f4b0dc62eac7e0b255f041797832389aec803/virtualdesktop-openxr/action.cpp#L1700-L1706)).
   OpenComposite suggests `valve/index_controller` alongside Touch, Vive,
   Microsoft, Reverb G2, and Simple ([`OpenOVR/Misc/Input/`](https://gitlab.com/znixian/OpenOVR/-/tree/cff07db75c4823afe93ed7027b03d5f7bc86f164/OpenOVR/Misc/Input)).
   Because [`OpenXrInteraction.h:99-156`](../../src/SrvSurvey.OpenXrLayer/OpenXrInteraction.h#L99-L156)
   at the audited baseline binds and intercepts only `oculus/touch_controller`, VDXR with
   Index emulation activates `valve/index_controller` and leaves SrvSurvey's
   actions completely unbound. Extending `InteractionActions` to all 5 core
   OpenXR 1.0 profiles fixes this directly.
3. **Every subpath in the 5 core profiles is valid in VDXR:**
   [`mappings.cpp:96-184`](https://github.com/mbucchia/VirtualDesktop-OpenXR/blob/560f4b0dc62eac7e0b255f041797832389aec803/virtualdesktop-openxr/mappings.cpp#L96-L184)
   validates all binding paths used by `LinuxOverlay.cpp:930-955` (note:
   `microsoft/motion_controller` and `htc/vive_controller` use `/input/squeeze/click`,
   not `/input/squeeze/value`; `htc/vive_controller` uses `/input/trackpad/click`
   and `/input/trackpad`; `khr/simple_controller` binds only `/input/aim/pose`
   and `/input/select/click`).
4. **Constraints to observe when implementing multi-profile merge in `OpenXrInteraction.h`:**
   - **Stick to the 5 core OpenXR 1.0 profiles in the implicit layer.**
     `LayerCreateApiLayerInstance` ([`Layer.cpp:1153-1166`](../../src/SrvSurvey.OpenXrLayer/Layer.cpp#L1153-L1166))
     does not inject extensions into the game's `xrCreateInstance` call.
     Extension-gated / OpenXR-1.1-only profiles (`pico4`, `touch_pro`,
     `touch_plus`, `vive_focus3`, `hp/mixed_reality_controller`,
     `khr/generic_controller`) are rejected with `XR_ERROR_PATH_UNSUPPORTED` on
     OpenXR 1.0 instances unless the host app enabled the extension — and VDXR's
     `m_controllerMappingTable` does not even map them (VDXR only validates
     their paths for OpenXR 1.1 compatibility, then still selects from the 5
     core 1.0 profiles in `rebindControllerActions`).
   - **Per-profile replacement & merge:** `xrSuggestInteractionProfileBindings`
     replaces all previous bindings for that `interactionProfile`
     ([VDXR `action.cpp:447`](https://github.com/mbucchia/VirtualDesktop-OpenXR/blob/560f4b0dc62eac7e0b255f041797832389aec803/virtualdesktop-openxr/action.cpp#L447),
     [OpenXR spec](https://registry.khronos.org/OpenXR/specs/1.1/man/html/xrSuggestInteractionProfileBindings.html)).
     Store owned bindings per profile, then merge only the profile requested by
     the game. Do not eagerly suggest extra profiles on the game's instance:
     VDXR can prefer SrvSurvey-only Index bindings over a Touch-only game's
     bindings, breaking game input. Defer all-profile fallback suggestions until
     immediately before action-set attachment, and use them only if the game has
     no successful profile suggestions. A successful unsupported game profile
     disables independent fallback rather than changing the game's active profile.
   - **Preserve EDVR independence & OpenComposite session-restart generations:**
     - `Initialize()` creates actions and candidate bindings without suggesting
       profiles or setting `instance->gameInputObserved`.
     - On discovery-then-real-input restart, recreate attached actions only after
       all sessions using them are gone; merge each later app suggestion into
       that fresh generation.
     - Forward late app suggestions without mutating already-attached actions.
   - **Rejected application probes:** Retry an unmodified app suggestion if its
     merged suggestion fails. If both fail, preserve existing working SrvSurvey
     bindings: the rejected probe has not replaced them. Disable SrvSurvey input
     only if the original game request succeeds while the augmentation fails.
   - **Unbound actions on `khr/simple_controller`:** `secondary`, `middle`, and
     `scroll` remain inactive (`isActive == XR_FALSE`); [`OpenXrInteraction.h:305-312`](../../src/SrvSurvey.OpenXrLayer/OpenXrInteraction.h#L305-L312)
     already gates reads on `isActive`, so aim + beam + primary click continue
     working safely.
   - **Behavior coverage:** Track accepted suggestions by profile in the runtime
     fixture. Verify Touch-only games do not receive eager Index suggestions,
     rejected probes do not disable a later valid merge, and attachment-time
     fallback succeeds with a simple-controller-only runtime.

### Linux WiVRn & Monado (`LinuxOverlay.cpp`) — profile coverage & optional extensions

**Source facts in WiVRn (`b0c05813`) and Monado (`8b259763`):**

- [`LinuxOverlay.cpp:930-955`](../../src/SrvSurvey.OpenXrLayer/LinuxOverlay.cpp#L930-L955)
  already suggests all 5 core OpenXR 1.0 profiles (`oculus/touch_controller`,
  `valve/index_controller`, `microsoft/motion_controller`,
  `htc/vive_controller`, `khr/simple_controller`), ignoring per-profile failures
  as long as at least one succeeds.
- **How WiVRn resolves cross-brand headsets today:**
  - `wivrn_session` instantiates `left_controller` / `right_controller` with
    `xdev->name = XRT_DEVICE_TOUCH_CONTROLLER` ([`wivrn_session.cpp:99-102`](https://github.com/WiVRn/WiVRn/blob/b0c05813fec30edaca338ece79ab9910999dff87/server/driver/wivrn_session.cpp#L99-L102))
    and dynamically updates `roles.left_profile` / `roles.right_profile` to the
    headset's reported profile (`PICO4`, `PICO_NEO3`, `TOUCH_PLUS`, `TOUCH_PRO`,
    `VIVE_FOCUS3`, `INDEX`, `FRAME`, `EXT_HAND_INTERACTION`, etc.,
    [`wivrn_session.cpp:530-649`](https://github.com/WiVRn/WiVRn/blob/b0c05813fec30edaca338ece79ab9910999dff87/server/driver/wivrn_session.cpp#L530-L649)).
  - Monado's `find_profiles_from_roles()` ([`oxr_input.c:900-915`](https://gitlab.freedesktop.org/monado/monado/-/blob/8b259763fdd23c46592fd4cdd30b4eea997d4b70/src/xrt/state_trackers/oxr/actions/oxr_input.c#L900-L915))
    first looks up the reported role profile; if the app didn't suggest it,
    `oxr_interaction_profile_array_find_by_device()` ([`oxr_interaction_profile_array.c:134-172`](https://gitlab.freedesktop.org/monado/monado/-/blob/8b259763fdd23c46592fd4cdd30b4eea997d4b70/src/xrt/state_trackers/oxr/actions/oxr_interaction_profile_array.c#L134-L172))
    checks `xdev->name` (`XRT_DEVICE_TOUCH_CONTROLLER` — matched by SrvSurvey's
    Touch binding!) before falling back through `xdev->binding_profiles`.
  - Consequently, on **WiVRn**, Quest 2/3/3S/Pro, Pico Neo 3/4/4 Ultra, Vive
    Focus 3/Vision, and Valve Frame controllers already bind to SrvSurvey's full
    5-action Touch binding without extra extensions, and WiVRn hand interaction
    (`XRT_DEVICE_EXT_HAND_INTERACTION`) already falls back to
    `khr/simple_controller` (aim + pinch) via `hand_interaction_binding_profiles`
    ([`wivrn_controller.cpp:697-711`](https://github.com/WiVRn/WiVRn/blob/b0c05813fec30edaca338ece79ab9910999dff87/server/driver/wivrn_controller.cpp#L697-L711)).
- **Optional improvement for direct Monado PC VR headsets:**
  - `LinuxOverlay.cpp:586` creates an OpenXR `1.0` instance (`XR_MAKE_VERSION(1, 0, 0)`).
    Monado's [`oxr_api_action.c:287-297`](https://gitlab.freedesktop.org/monado/monado/-/blob/8b259763fdd23c46592fd4cdd30b4eea997d4b70/src/xrt/state_trackers/oxr/actions/oxr_api_action.c#L287-L297)
    and [`oxr_bindings.py:128-153`](https://gitlab.freedesktop.org/monado/monado/-/blob/8b259763fdd23c46592fd4cdd30b4eea997d4b70/src/xrt/state_trackers/oxr/bindings/oxr_bindings.py#L128-L153)
    reject OpenXR 1.1 / extension-gated profiles unless the extension is
    explicitly enabled in `xrCreateInstance`.
  - Keeping `apiVersion = 1.0.0` (so 1.0-only runtimes never fail with
    `XR_ERROR_API_VERSION_UNSUPPORTED`) and opportunistically enabling
    **advertised** optional extensions enumerated in `InspectExtensions()` is
    safe. The highest-value single addition is **`XR_KHR_generic_controller`**
    (supported in Monado [`oxr_extension_support.py:57`](https://gitlab.freedesktop.org/monado/monado/-/blob/8b259763fdd23c46592fd4cdd30b4eea997d4b70/src/xrt/state_trackers/oxr/extension_support/oxr_extension_support.py#L57)),
    which preserves trigger, squeeze, thumbstick click, and thumbstick scroll
    for non-core Monado drivers (Reverb G2, PSVR2 Sense, future controllers)
    before falling all the way back to 1-button `khr/simple_controller`.
    Hardware-specific extensions (`XR_BD_controller_interaction`,
    `XR_HTC_vive_focus3_controller_interaction`,
    `XR_EXT_hp_mixed_reality_controller`, `XR_FB_touch_controller_pro`,
    `XR_META_touch_controller_plus`, `XR_EXT_hand_interaction`) can be added
    under the same advertise-before-enable pattern if desired, using `trySuggest`
    so rejection never breaks core bindings.

## 4. OpenXR layer budgets, rendering order, and fail-closed safety caveats

### Verified runtime layer limits

| Runtime | Source limit | Effective overlay budget in SrvSurvey |
| --- | --- | --- |
| OpenXR 1.1.63 spec minimum | `XR_MIN_COMPOSITION_LAYERS_SUPPORTED = 16` ([`openxr.h:38`](https://github.com/KhronosGroup/OpenXR-SDK/blob/release-1.1.63/include/openxr/openxr.h#L38)) | Runtime-dependent (`maxLayerCount`) |
| Windows VDXR | `ovrMaxLayerCount = 16` ([VDXR `system.cpp:150`](https://github.com/mbucchia/VirtualDesktop-OpenXR/blob/560f4b0dc62eac7e0b255f041797832389aec803/virtualdesktop-openxr/system.cpp#L150), [`LibOVR/Include/OVR_CAPI.h:2399`](https://github.com/mbucchia/LibOVR/blob/3621783c2540db1ad0f68f85d9d30fafa3f7e8b7/Include/OVR_CAPI.h#L2399)) | `maxLayerCount - info->layerCount` (typically 15 after Elite's 1 projection layer, less if other API layers append layers) |
| Linux Monado / WiVRn | Monado `XRT_MAX_LAYERS = 128` on Linux ([`xrt_limits.h:86`](https://gitlab.freedesktop.org/monado/monado/-/blob/8b259763fdd23c46592fd4cdd30b4eea997d4b70/src/xrt/include/xrt/xrt_limits.h#L86)); WiVRn `min(XRT_MAX_LAYERS*2, maxPerStageDescriptorSampledImages, maxPerStageDescriptorSamplers) / 2` ([`layer_squasher.cpp:649-656`](https://github.com/WiVRn/WiVRn/blob/b0c05813fec30edaca338ece79ab9910999dff87/server/compositor/layer_squasher.cpp#L649-L656)) | Clamped to `MaximumOverlays = 16` in [`LinuxOverlay.cpp:635`](../../src/SrvSurvey.OpenXrLayer/LinuxOverlay.cpp#L635) |

### Concrete implementation traps and safety invariants

1. **Painter's algorithm ordering ([`rendering.adoc:1143-1147`](https://github.com/KhronosGroup/OpenXR-Docs/blob/release-1.1.63/specification/sources/chapters/rendering.adoc#L1143-L1147)):**
   OpenXR composites layers strictly in array order without inter-layer depth
   testing. Submit layers as:
   `[game layers..., visible panel quads..., aiming beam quad(s)..., cursor dot quad]`.
   Clipping the hitting hand's beam at `hit.distance` stops it at the topmost
   composed panel (`PointerInteraction.h:164-165`), and placing the cursor dot
   last ensures the hit reticle always renders cleanly above the beam tip. Keep
   unhit guide beams short with a forward alpha fade so they do not visually
   cut across distant panels.
2. **Budget reservation & fail-closed degradation (no invisible clicks):**
   - Each visible beam quad consumes 1 composition layer; the hit cursor dot
     consumes 1 composition layer (so 1 beam + cursor = **2** decoration slots;
     per-hand 2 beams + cursor = **3** decoration slots).
   - Preserve the hard floor of **2** free overlay slots (`1 panel + 1 cursor`)
     so tight runtimes (`maxLayers == 2` or 14/16 game layers in VDXR) keep
     existing fail-closed protection:
     - `< 2` free slots: disable/reset pointer input and release overlay action
       sets (`Layer.cpp:543, 603`, `LinuxOverlay.cpp:1530, 2362`).
     - Reserve exactly one hit-marker slot up front, matching managed
       `MaximumOverlays = available - 1`. Preserve all advertised panel slots.
     - Submit beams only into remaining spare slots, active hand first. For two
       visible calibration panels and three available layers, retain both panels
       plus the marker; a fourth layer can add one beam. With one visible panel,
       three/four available layers can add one/two beams plus the marker.
   - **Never allow invisible clicks on visual failure:** If cursor quad creation
     or upload fails when `pointer.cursor` is present, keep suppressing/resetting
     pointer events ([`Layer.cpp:723-737`](../../src/SrvSurvey.OpenXrLayer/Layer.cpp#L723-L737),
     [`LinuxOverlay.cpp:2387-2396`](../../src/SrvSurvey.OpenXrLayer/LinuxOverlay.cpp#L2387-L2396)).
     If beam upload fails nonfatally, never reject `xrEndFrame`; omit the failed
     beam and fail closed if the cursor also fails.
   - Keep managed `MaximumOverlays` ([`OpenXrOverlayRuntime.cs:46`](../../src/SrvSurvey.Desktop/Platform/Overlay/OpenXrOverlayRuntime.cs#L46),
     [`LinuxOpenXrOverlayRuntime.cs:98`](../../src/SrvSurvey.Desktop/Platform/Overlay/LinuxOpenXrOverlayRuntime.cs#L98))
     consistent with the native reserved decoration slots so
     `VrOverlayCoordinator` does not silently over-subscribe panel layers.
3. **`Layer.cpp` vector-pointer invalidation hazard (`Layer.cpp:673-721`):**
   [`Layer.cpp:674`](../../src/SrvSurvey.OpenXrLayer/Layer.cpp#L674) currently
   reserves `quads.reserve((visible.size() - firstIncluded) + 1)` and pushes
   raw `&quads.back()` pointers into `layers` during the loop. Adding beam
   quad(s) without increasing the reserve (or populating `layers` from `quads`
   **after** all `quads.push_back()` calls, as [`LinuxOverlay.cpp:2426`](../../src/SrvSurvey.OpenXrLayer/LinuxOverlay.cpp#L2426)
   does) will reallocate `quads` and pass dangling layer pointers into Elite's
   `xrEndFrame`. Build `layers` after all quads are pushed (and reserve the full
   decoration count).
4. **`Layer.cpp` head-pose lookup cadence (`Layer.cpp:625-651`, `LayerTests.cpp:507`):**
   `LinuxOverlay.cpp:2240` already locates `viewSpace` in `localSpace` every
   frame, giving `viewPos` for billboarding. `Layer.cpp` does **not** locate
   `s.view` on steady-state frames unless `WantsHeadPose()` is true, and
   [`LayerTests.cpp:507`](../../src/SrvSurvey.OpenXrLayer/tests/LayerTests.cpp#L507)
   asserts `locateCount == 1` when interaction is off. In `Layer.cpp`, locate
   `s.view` only when `allowPointerInput` is true (reusing any head pose already
   queried for `WantsHeadPose()` in that frame), and fall back to `s.anchor.position`
   if `locateSpace` returns an invalid view pose on an interaction frame.
5. **Lifecycle teardown & stop conditions:**
   Beams must stop immediately whenever `enabled` turns off, session loses focus
   (`!focused` or `XR_SESSION_NOT_FOCUSED`), `shouldRender == XR_FALSE`,
   `!mainSessionVisible` (Linux), controller tracking/pose becomes invalid,
   publisher heartbeat expires, or interaction generation changes. Destroy beam
   swapchain(s) alongside `cursorTexture` in `Session::Clear()` (`Layer.cpp:307-309`)
   and `OverlaySession::DestroySwapchains()` / `CleanupResources()`
   (`LinuxOverlay.cpp:1358-1362, 1382`), respecting the confirmed-GPU-idle
   precondition on both D3D11 and Vulkan.

## Live headset acceptance checklist (remaining validation)

Because source inspection and fake-runtime/WARP tests cannot prove compositor
rendering, controller aim-pose alignment, or third-party layer coexistence:

1. **SteamVR / OpenVR (Windows; Linux where supported):** Toggle interaction on
   with visible panels and verify SteamVR's native laser beam appears before
   hitting a panel, clips with the intersection dot on hover/drag, blocks Elite
   controller input while on, shows **no double laser**, and immediately
   restores Elite controller input when toggled off or when calibration closes.
2. **Windows VDXR (OpenComposite merged & EDVR opt-in):** Verify across Quest
   and (where available) Pico / Vive Focus / Virtual Desktop `EmulateIndexControllers`
   mode that guide beams appear while unhit, clip cleanly to the cyan cursor dot
   on hover/drag, respond to primary/secondary/middle/scroll, disappear on focus
   loss or mode off, and coexist with other API layers without hitting
   `XR_ERROR_POSE_INVALID` or layer-limit failures.
3. **Linux OpenXR (WiVRn & Monado):** Verify idle guide beams, clipped hit
   beams, visual distinction on hover/press, tracking-loss / focus-loss
   disappearance, and clean shutdown on Quest / Pico / native Monado controllers.
