# WiVRn and Monado overlays on Linux

SrvSurvey can publish VR overlay panels directly into **WiVRn** and **Monado**
sessions on Linux without SteamVR and without injecting a layer into Elite
Dangerous.

## How it works

```text
SrvSurvey.Desktop (Avalonia panels -> bounded RGBA frames)
  -> libSrvSurveyLinuxOpenXrOverlay.so (XR_EXTX_overlay + headless Vulkan)
  -> libopenxr_loader.so.1 -> WiVRn (wivrn-server) or Monado (monado-service)
  -> Headset
```

- **No SteamVR or OpenVR overlay collision:** Elite Dangerous on Linux/Proton
  with WiVRn typically uses **xrizer** or **OpenComposite** to translate the
  game's OpenVR calls to OpenXR. Those translation shims do not implement
  cross-process OpenVR overlays (`VRApplication_Overlay` / `IVROverlay`) and
  probing them through SteamVR/OpenVR can crash the active game. SrvSurvey
  blocks SteamVR/OpenVR probing when `xrizer`, `OpenComposite`, `wivrn-server`,
  or `monado-service` is active without `vrserver`.
- **Deferred attachment while Elite Dangerous is closed:** WiVRn hides its
  headset lobby whenever any OpenXR client holds an active session, including
  an `XR_EXTX_overlay` session. SrvSurvey therefore waits until
  `EliteDangerous64.exe` is running before attaching to WiVRn or Monado, and
  immediately destroys its overlay session when Elite exits so WiVRn's lobby
  remains usable before launch and across game restarts without manually
  toggling VR overlays off and on.
- **Native OpenXR overlay session:** Both WiVRn and Monado implement Monado's
  `XR_EXTX_overlay` compositor extension. SrvSurvey opens an overlay
  `XrSession` with `XrSessionCreateInfoOverlayEXTX` and a headless Vulkan
  context (`XR_KHR_vulkan_enable2`, with fallback to `XR_KHR_vulkan_enable`),
  submitting each panel as an `XrCompositionLayerQuad` with straight-alpha
  blending.
- **Controller-pointer interaction:** Because WiVRn and Monado keep
  `XR_EXTX_overlay` sessions focused alongside the main VR application,
  `libSrvSurveyLinuxOpenXrOverlay.so` attaches its own OpenXR action set
  supporting standard OpenXR 1.0 controller profiles (Oculus Touch / Quest,
  Valve Index, Microsoft Motion, HTC Vive, and KHR Simple Controller). Overlays
  stay click-through until you toggle **Toggle VR overlay interaction**, at
  which point a cursor dot appears on aimed panels so you can click, scroll,
  and use the in-headset **Adjust overlays** calibration panel. Because input is
  read from a separate overlay session rather than intercepting Elite's session,
  controller buttons or sticks also bound in Elite are shared and may act in
  both apps while interaction is enabled.
- **Private OpenXR loader:** Linux portable packages, including the AppImage,
  include the stock Khronos OpenXR loader and its vendored JsonCpp. The helper
  loads it from the package; normal desktop startup still works without VR.
  Vulkan, GPU drivers, WiVRn and Monado remain system components.

## Prerequisites on Linux (CachyOS / Arch / Fedora / Ubuntu)

1. Install your distribution's Vulkan loader (`vulkan-icd-loader` /
   `libvulkan.so.1`) and appropriate GPU drivers. The AppImage already contains
   `libopenxr_loader.so.1`; a separate OpenXR loader install is unnecessary.
2. Start **WiVRn** (`wivrn-server`) or **Monado** (`monado-service`) and confirm
   it is your active OpenXR runtime (`~/.config/openxr/1/active_runtime.json` or
   `XR_RUNTIME_JSON`).
3. In SrvSurvey, open **Theme > Overlay setup > VR**, select **WiVRn (Linux
   OpenXR, experimental)** or **Monado (Linux OpenXR, experimental)**, and
   enable VR overlays.
4. Use **Adjust overlays**, **Place in front of me**, or **Reset VR
   orientation** to position cockpit panels. Select **Toggle VR overlay
   interaction** in VR settings or the desktop editor, or assign its shortcut,
   to aim and click panels (including the in-headset calibration
   panel) with your VR controllers: on profiles with full bindings (Oculus
   Touch, Valve Index, Microsoft Motion, and HTC Vive), trigger clicks, grip
   right-clicks, thumbstick/trackpad press middle-clicks, and
   thumbstick/trackpad tilt scrolls. The fallback **KHR Simple Controller**
   profile binds only aim and primary select unless the runtime supplies
   additional bindings. WiVRn and Monado use seated cockpit defaults and store
   placements separately under `vr/wivrn` and `vr/monado`.

## Using WayVR

WayVR's laser targets WayVR windows and desktop mirrors. SrvSurvey's native
OpenXR panels belong to a separate session, so use **Toggle VR overlay
interaction** to enable SrvSurvey's own controller pointers. Each tracked hand
gets a thin, tapered aiming beam; it fades into free space before a target is
hit and turns cyan on a panel. The active hit marker stays above the beam.
Turning interaction off or losing controller tracking removes SrvSurvey's guides. Close WayVR's dashboard if it covers a panel;
WayVR draws above SrvSurvey. **Close / discard unsaved** in calibration turns
off interaction enabled during that adjustment. If it was already enabled
before adjustment, toggle it off explicitly when finished.

You can launch SrvSurvey on the normal desktop and access its main window through
WayVR's desktop mirror, or launch it directly as a WayVR application. A direct
launch is detected from the presence of WayVR's launch marker. Live VR panels
then reuse their real game-data models in offscreen roots instead of mapping
individual desktop windows. They follow the connected VR session and normal
panel visibility rules, without requiring Elite's mirror window to be found or
foreground on the same X server. Calibration also uses offscreen roots.
Explicit `SRVSURVEY_OVERLAY_HOST` overrides retain their existing behavior.

The **Toggle VR overlay interaction** shortcut operates live panels outside the
editor as well as calibration. Use the same action's desktop button if the
configured keyboard shortcut is unavailable in the current compositor. Desktop
calibration controls work while SrvSurvey's OpenXR pointer is disabled. Direct
VR presentation requires VR overlays to be enabled and connected; it stops when
they disconnect. Desktop-only mining alignment and separate zoom helper windows
are not opened on the private display. Screen-capture features still require
access to the game's desktop window.

WayVR's `block_game_input: true` also blocks other overlay clients, including
SrvSurvey, while hovering a WayVR window. Keep it `false` when using SrvSurvey's
native pointer. OpenXR controller actions can reach both Elite and SrvSurvey;
turning off SrvSurvey interaction stops its handling without changing WayVR's
desktop access or Elite's bindings. SrvSurvey does not write competing Monado
input-block masks. WayVR's optional physical keyboard/mouse capture is a
separate feature; release it with WayVR's configured capture shortcut.

These limitations are traced to the checked upstream versions in the
[WayVR/WiVRn investigation](research/wayvr-wivrn-overlay-interaction.md).
Headset interaction and direct-app geometry still need live acceptance.

## Building locally

Build and test the native helper and stock loader with CMake 3.24+, a C++20
compiler, Python 3, and X11 development headers (`libx11-dev` on Ubuntu):

```bash
cmake -S src/SrvSurvey.OpenXrLayer -B artifacts/openxr-build -DCMAKE_BUILD_TYPE=Release
cmake --build artifacts/openxr-build
ctest --test-dir artifacts/openxr-build --output-on-failure
cmake --install artifacts/openxr-build --prefix artifacts/openxr-linux
```

Linux packages bundle `OpenXR/libSrvSurveyLinuxOpenXrOverlay.so`, the ABI-named
`OpenXR/libopenxr_loader.so.1`, and Khronos/JsonCpp license notices automatically.
The loader uses the checksum-pinned OpenXR SDK **release-1.1.63** source already
used for the headers. Its JsonCpp sources are compiled into the loader.
Release builds use Ubuntu 24.04; the packaged smoke check rejects native
dependencies newer than that glibc/libstdc++ baseline and unresolved libraries.
No GPU driver, VR runtime, or runtime manifest is bundled.

The helper's `$ORIGIN` runpath and AppRun's process-local library path both
resolve the private loader. Runtime discovery still follows the
[Khronos loader rules](https://github.com/KhronosGroup/OpenXR-SDK-Source/blob/main/specification/loader/runtime.adoc),
including `XR_RUNTIME_JSON` and the user's active WiVRn/Monado manifest; the
launcher does not change runtime selection or system library paths. SteamVR
continues to use the separate OpenVR route.

For custom testing, `SRVSURVEY_LINUX_OPENXR_LIBRARY` can override the library
path.

## Check the packaged connection without starting an overlay

```bash
./SrvSurvey.AppImage --check-linux-openxr wivrn
# Use "monado" for Monado, or --appimage-extract-and-run if FUSE is unavailable.
```

This runs the same managed/native connection probe as **Check connection**,
even with Elite closed. It creates an OpenXR instance, checks the overlay and
Vulkan extensions and headset system, then destroys the instance. It never
creates an overlay session or shows a panel. The JSON result reports runtime
and headset availability; exit codes are 0 for ready, 1 for unavailable, and
2 for invalid arguments. Diagnostics distinguish a loader that cannot load,
a runtime that cannot open, and missing `XR_EXTX_overlay` support.

`scripts/Test-LinuxAppImageRuntime.sh` checks the real package with an explicit
manifest pointing to an absent runtime library. It verifies that the managed
probe loads the private loader and reaches runtime discovery, then checks
normal desktop and Gamescope startup. Run it on a clean host without a system
OpenXR loader as well as the supported Ubuntu baselines; live headset acceptance
remains separate.

## Headset acceptance checks

- Automated CTest and xUnit suites exercise the OpenXR/Vulkan state machine,
  controller-pointer raycasting/actions, and safety guards with mock runtimes;
  live WiVRn and Monado sessions should verify:
  - Selecting **SteamVR headset** while WiVRn/xrizer is active refuses to touch
    OpenVR and does not crash Elite Dangerous.
  - Switching to **WiVRn (Linux OpenXR, experimental)** or **Monado (Linux
    OpenXR, experimental)** renders panels with transparent edges, accurate
    colors, and proper cockpit placement.
  - **Toggle VR overlay interaction** shows the pointer cursor dot on panels,
    clicks buttons on the in-headset **Adjust overlays** panel, scrolls with the
    thumbstick/trackpad (on controller profiles with a thumbstick or trackpad
    binding), and returns overlays to click-through when toggled off.
  - **Place in front of me**, **Reset VR orientation**, hiding/showing panels,
    and cleanly disconnecting/reconnecting WiVRn or Monado work reliably.
