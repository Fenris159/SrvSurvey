# Calibrate VR overlay panels

Open **Theme > Overlay setup > VR**, connect your headset route, and select
**Adjust overlays** (or use your configured **Adjust VR overlays** shortcut).
Enable global keyboard input in **Settings > Input** to use VR shortcuts.

The selected panel appears with sample data, even when it is hidden by the
current game state. This preview is VR-only: it does not change desktop panel
visibility or require a jump, landing, or biology scan. Closing calibration
removes the samples and restores normal live VR panels.

## Controls

The desktop editor and **VR overlay calibration** panel in the headset share
the same controls. Calibration tries to enable controller interaction when it
opens or when VR connects. Check the displayed status if the pointer stays off.
Release held controller buttons, then point and click. Use **Toggle VR overlay
interaction** in the desktop VR settings or editor, or its shortcut, to turn
interaction off or back on. Closing calibration turns off interaction enabled
during adjustment and leaves previously enabled interaction on.

With WiVRn and WayVR, SrvSurvey uses its own OpenXR beams and cyan hit marker on an
aimed panel. WayVR's laser operates WayVR windows and desktop mirrors; it
cannot click SrvSurvey's independent native VR panels. You can keep editing
through WayVR's desktop mirror without enabling SrvSurvey's headset pointer.
See [WayVR coexistence](vr-linux-openxr.md#using-wayvr) for launch and input
limitations.

Select an **Overlay category** (`All overlays` or a desktop editor category),
the **Calibration Target** overlay, and **Default** or a vehicle/game mode.
Choosing a category previews all overlays in that category together and filters
**Calibration Target** to those panels; **All overlays** previews only the
currently selected panel. In the headset, use the left/right buttons to cycle
categories, targets, and modes; precision choices stay inline, so no desktop
popup needs to be captured. Fields wrap into additional rows on narrow windows
and keep readable numeric boxes.

| Control | Behavior |
| --- | --- |
| Scale | Panel width in 10 cm units; 8 is 80 cm wide. |
| Position X / Y / Z | 10 cm units: positive X is right, Y is up, Z is forward. Normal arrows move 0.5 units, or 5 cm. |
| Pitch / yaw / roll | Degrees. Normal arrows rotate 1°. |
| Fine / Normal / Coarse | Fine uses one tenth of normal steps (5 mm / 0.1°); coarse uses five times normal (25 cm / 5°). |
| Shift / Ctrl | Temporarily use one tenth / five times the selected step size for mouse arrows, keyboard arrows, or wheel input. Shift takes precedence. |
| Mouse wheel | Scroll up/down over a number to increase/decrease it, without typing. Controller thumbstick scrolling uses the selected step size too. |
| Place in front of me | Put only the selected panel at eye level, one metre along the current head heading. Keep its width up to 80 cm, clear pitch/roll, and face the pilot. Other panels and the shared origin stay in place. Requires a fresh tracked pose. Save to keep it. |
| Drag panels in VR | While controller-pointer interaction is active, point at any visible preview panel, hold trigger to drag it along its plane, and use the thumbstick or trackpad to push or pull depth. In SteamVR, a quick trigger click picks the panel up instead: it follows your hand until the next click. Selecting a dragged panel switches **Calibration Target** automatically. |
| Save calibration | Save the selected panel and mode, or all pending edited panels across categories for the active mode together (the **Save** button shows the pending count when multiple or out-of-category drafts will be committed). Existing files receive verified backups. |
| Reset selected | Restore and save the route's factory placement for Default, or the panel's Default placement for a vehicle/game mode. |
| Close / discard unsaved | Close both editors and discard unsaved changes. Earlier saves remain saved. |

When **Overlay category** is set to **All overlays**, selecting another target
or mode discards unsaved changes to the previous selection. Switching **Overlay
category** keeps unsaved edits for the active mode pending across categories,
and inside a specific category preview unsaved edits across multiple panels
stay live while you switch between them. Clicking **Save** commits all pending
edits for the active mode together (switching **Mode** or clicking **Close /
discard unsaved** discards all unsaved edits). The calibration control panel
(`PlotAdjustVR`) stays centered in front of you, snapped to five 45°
front-hemisphere sectors (`-90°`, `-45°`, `0°`, `+45°`, `+90°`) with yaw
hysteresis and a 20 cm movement deadzone, and always renders and hit-tests on
top of preview panels. At the transport's panel limit, SrvSurvey reserves
publication slots for the controls and selected sample before category siblings
and live panels so calibration does not overflow the frame packet. On OpenXR
routes, the runtime's native composition-layer budget is shared with Elite, the
controller cursor, and other OpenXR layers. If a sample is missing in a busy
scene or under a strict layer limit, temporarily hide other panels or layers
(or toggle controller interaction off) and retry. Closing calibration returns
the available transport slots to live panels.

**Reset VR orientation** recenters the whole arrangement using the selected
backend's existing origin behavior. Use **Place in front of me** to recover a
single panel without moving the others. For VDXR, install the matching native
OpenXR layer and restart Elite to enable current-head placement; older layers
can still render but do not supply the required pose.

## Controller aiming guides

**Toggle VR overlay interaction** enables aiming guides for calibration and live
panels. SteamVR/OpenVR routes request SteamVR's native laser mouse, including
headsets connected through Link, Steam Link, Virtual Desktop's SteamVR mode,
ALVR, and Windows Mixed Reality. The runtime controls that laser's appearance.

Direct OpenXR routes (VDXR, WiVRn, and Monado) draw SrvSurvey's own tapered,
translucent beams from the standard controller aim poses. Free-space guides
extend three metres; a hit ends at the same panel used for clicking. Hover is
cyan and a captured press brightens the guide. Only one controller owns a click
or drag at a time. Both tracked hands can have guides when layer capacity permits.
The compositor reserves the hit marker and preserves the advertised panel
capacity. Only spare layers receive the active hand's beam, then the other
hand's beam. Under a tight layer limit, panels and their hit marker remain
available without aiming beams.

SrvSurvey's guides stop when interaction is disabled or controller tracking is
lost. Other applications' pointers remain under their owners' control. SteamVR's
native laser mouse can block game controller input while active; direct OpenXR
actions can still reach the game concurrently. Desktop button/keyboard editing
continues to work without controller guides. See the
[cross-runtime investigation](research/vr-controller-beams.md) for API and input
profile details. Physical headset acceptance remains required for each route.

## Seated OpenXR defaults and existing settings

The Quest 3 report in [#264](https://github.com/Fenris159/SrvSurvey/issues/264)
confirmed that SteamVR's floor-origin defaults are too high and large when used
with OpenXR's head-origin placement. OpenXR routes (**VDXR**, **WiVRn**, and
**Monado**) now generate desktop-mirrored curved-cockpit factory defaults for
all 42 supported overlays from `VrSeatedCalibrationDefaults`:

- Panel scale is derived proportionally from each overlay's desktop preview
  width (`width / 75`, clamped to `0.8`–`8.0`).
- Cockpit X / Y / Z coordinates mirror each panel's desktop horizontal and
  vertical anchor across a gentle curved arc around the pilot (`Z = 9.5`–`11.0`,
  `X = -6.0` to `+6.0`, `Y = -3.0` to `+4.5`).
- Pitch and yaw angles are computed automatically so every panel faces the
  seated head origin cleanly (for example, `PlotJumpInfo` starts at scale `8`,
  position `0, 4.5, 11`, pitch `+22.2°`, yaw `0°`; left-edge panels start at
  `X = -6, Z = 9.5` with positive yaw `+32.3°` angled toward the pilot).

Existing custom shared placements are retained as a starting point. Use
**Reset selected** in Default mode to adopt a seated factory placement.
OpenXR route saves are isolated under `vr/vdxr/`, `vr/wivrn/`, and `vr/monado/`
(`Default.json` plus vehicle/game-mode files). SteamVR continues to use
`plotters.json` and `vr/` mode overrides. Changing one route's placement does
not rewrite another route or desktop placement. Backups are kept beside the
relevant saved calibration files.

## Controller availability

Quest 3 + EDVR + VDXR **rendering** was reported working; the reporter did not
test controller input. There is now an initial **Experimental EDVR controller
input** option in **Theme > Overlay setup > VR**, off by default. It supplies
controller actions from the frame loop for recognized EDVR sessions that do not
attach or synchronize their own actions.

To try it, install and register the matching complete SrvSurvey package, enable
the experimental option on the **Meta Quest — VDXR** route, and restart Elite.
Release held controller buttons and check the interaction status. Use **Toggle
VR overlay interaction** only if interaction is still off.
A successful activation reports **Experimental EDVR controller interaction is
enabled**. The pointer operates this calibration panel and existing live panel
controls. Turning pointer interaction off deactivates its controller actions.

The existing application-driven input path is retained when the game already
attaches actions. If EDVR or another layer later attempts its own attachment
after the experimental path has attached, OpenXR cannot undo the first
attachment. SrvSurvey stops its own capture and forwards the runtime error;
disable the experimental option and restart Elite to recover. Keep the option
off for other game integrations. See [the investigation](research/edvr-controller-input.md)
for the source evidence and API constraints.

This path passes fake-runtime tests, but real Quest 3 controller support and
coexistence with the reporter's OpenKneeboard / COVAS layers remain unverified.
If input is unavailable, record the displayed OpenXR error and exact package,
EDVR, VDXR, Streamer, and other-layer versions. You can still mirror the
SrvSurvey window into the headset, such as an OpenKneeboard window-capture tab,
and operate the same controls with the mouse.

## Completion and live acceptance

[#264](https://github.com/Fenris159/SrvSurvey/issues/264) and
[#265](https://github.com/Fenris159/SrvSurvey/issues/265) are the source of these
acceptance criteria. Automated checks cover defaults, saving and route
isolation, sample lifecycle, control input, narrow layouts, and pose placement.
The implementation addresses both reports. The following real-headset checks
remain for feedback on this release, especially the experimental EDVR input path:

- [ ] Repeat the reported Quest 3 / EDVR / VDXR rendering setup and record the
  exact package, EDVR, Streamer, and VDXR versions.
- [ ] With no matching gameplay state, select each target and place its sample;
  check that switching targets and closing removes samples immediately.
- [ ] Check all seven fields with a 1080 px portrait desktop and navigation
  expanded, then use normal/fine/coarse steps and wheel input in a mirrored view.
- [ ] Enable Experimental EDVR controller input, restart Elite, and try the
  controller-interaction shortcut. Record the exact success/waiting/error state.
  Repeat with OpenKneeboard / COVAS layers present, then with the option off to
  verify rendering remains available and independent input is inactive.
- [ ] On a route with working controller input, complete selection, placement,
  save, and close from inside the headset. Check held-button cancellation.
- [ ] Turn and translate the head, then place a selected panel in front of you;
  check the one-metre starting distance and that other panels do not move.
- [ ] Save, restart, and switch between VDXR and SteamVR; verify independent
  placement and vehicle-mode overrides, plus the seated VDXR reset defaults.

See [VDXR setup and reported compatibility](vr-vdxr.md) for installation and
the original tested configuration.
