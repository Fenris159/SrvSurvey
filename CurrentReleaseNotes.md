# SrvSurvey-XP 2.1.3.0-rc.77.31

RC77.31 adds multi-controller SDL input with per-device shortcut attribution,
native OpenXR VR controller button shortcut bindings across WiVRn/Monado and
Windows VDXR, EDDN whitelist compliance fixes, colonization Tellus hub layout
disambiguation, exploration history live-append recovery hardening, and
massacre mission journal backfill and fighter-mode tracking. It also includes
the RC77.30 improvements: offscreen WayVR live-panel and calibration rendering,
controller aiming beams across OpenVR and OpenXR, a bundled Khronos OpenXR
loader in portable Linux packages, and reliable personal and squadron Fleet
Carrier itinerary tracking across docked, on-foot, and remote jumps.

## Before upgrading

Exploration history uses schema 6, introduced in RC77.21. RC77.20 cannot open
that catalog. Keep a pre-upgrade copy of your data folder if you may need to
roll back to RC77.20 or earlier. If journal ordering cannot be verified,
automatic exploration value tracking pauses until history recovery or a new
explicit reset.

## What's changed

- **Multi-controller input and per-device shortcut bindings** defaults
  **Controller input** to **All connected controllers**, monitoring every
  connected gamepad, joystick, and HOTAS simultaneously with live hotplug
  support while still allowing single-device selection. Shortcuts now record
  which controller they were captured on so matching button numbers on separate
  devices (such as a stick and throttle) trigger distinct actions without
  colliding, show the assigned device label under shortcut fields in
  **Settings**, **Theme → Overlay setup**, and **Mining**, silently sync initial
  button states on attach for latched HOTAS switches, isolate chords per device,
  keep existing device-free bindings working across controllers, and keep
  controller device assignments machine-local during profile sync.
- **Keyboard shortcut fixes** keep Ctrl, Alt, and Shift in captured chords,
  including modifiers held before the shortcut field received focus. On Windows,
  configured hotkeys from Stream Deck and other macro pads can trigger actions
  such as Surface Mining rig tracking.
- **OpenXR VR controller button shortcuts** lets you bind native VR controller
  buttons (`VrLX`, `VrLY`, `VrLMenu`, `VrLStick`, `VrLGrip`, `VrLTrigger`,
  `VrRA`, `VrRB`, `VrRMenu`, `VrRStick`, `VrRGrip`, `VrRTrigger`) and
  multi-button chords in any shortcut capture box across Linux OpenXR
  (WiVRn/Monado) and Windows OpenXR (VDXR/EDVR) on Touch, Index, WMR, Vive, and
  Simple controller profiles. A low-priority OpenXR action set shares buttons
  alongside Elite Dangerous, preserves trigger, grip, and stick presses while
  pointer interaction is active, clears held chords cleanly on focus or session
  loss, and keeps polling when VR pointer interaction is off so you can bind a
  VR controller button to **Toggle VR overlay interaction** itself.
- **Windowless offscreen VR panels and calibration on WayVR** renders live HUD
  panels and VR calibration controls in windowless offscreen Avalonia roots on
  WayVR's private display so WayVR cannot capture or resize individual desktop
  overlay windows. Reused offscreen roots preserve theme typography, final panel
  scaling, instant visibility restoration, multi-commander banner visibility via
  running game process detection, and FSS capture tracking when the game window
  is accessible.
- **Controller aiming beams across OpenVR and OpenXR** adds visible aiming
  guides for live panels and VR calibration using SteamVR's laser mouse mode on
  OpenVR and shared OpenXR beam quads across WiVRn/Monado and Windows VDXR,
  keeping panel and reticle capacity ahead of optional beams and recovering
  cleanly from transient uploads.
- **Direct VR interaction controls and visible action status** adds a **Toggle
  VR overlay interaction** control with live enabled/disabled status and
  persistent runtime feedback directly in **Theme → Overlay setup → VR** and
  the desktop calibration view, releasing interaction enabled during calibration
  when closing adjustment mode.
- **Bundled Linux OpenXR loader in portable packages** ships the pinned Khronos
  `libopenxr_loader.so.1` (with vendored JsonCpp) beside
  `libSrvSurveyLinuxOpenXrOverlay.so` in Linux AppImage and portable tarball
  releases so WiVRn and Monado overlays no longer require a system OpenXR loader
  package, while preserving `XR_RUNTIME_JSON` discovery and adding a
  `--check-linux-openxr <wivrn|monado>` connection check.
- **Reliable Fleet Carrier and Squadron Carrier itinerary tracking** checks off
  reached waypoints and advances next-hop auto-copy on both `CarrierJump`
  (docked and on-foot) and remote `CarrierLocation` arrivals without cross-carrier
  contamination. Identity learning now parses string CAPI carrier IDs, updates
  when cached CAPI snapshots refresh, reconciles deferred arrivals once identity
  loads without dropping concurrent saves or transient write retries, prevents
  mislabeled `CarrierLocation` hints from overriding authoritative stats, and
  coalesces paired `CarrierLocation` + `CarrierJump` fuel debits while keeping
  genuine same-system jump fuel costs accurate.
- **Draft-safe itinerary advancement and Undo behavior** advances saved carrier
  and ship itineraries smoothly even when `Auto-copy`, fuel preferences, notes,
  or working progress edits are unsaved: preference-only edits still persist
  confirmed arrivals so **Undo** reverts only the preference, while in-flight
  arrival saves no longer overwrite concurrent waypoint removals.
- **EDDN whitelist compliance and per-journal metadata isolation** reads
  `gameversion`, `gamebuild`, and expansion flags directly from each journal's
  `Fileheader` and `LoadGame` events while resetting version and expansion
  metadata across journal switches (preserving prior-file Legacy galaxy context
  while draining any flushed tail record), omits unknown `horizons`/`odyssey`
  flags rather than sending `false`, omits `odyssey` on Legacy 3.x sessions,
  stops adding disallowed `Body`/`BodyType` fields to `Docked`, suppresses
  beta/alpha clients (including Frontier's known unlabeled beta builds), and
  hardens validation for `MarketID` no-market sentinels, non-Sol `[0, 0, 0]`
  coordinates, UTC `Z` timestamps, `Shipyard` `Pricelist` casing, commodities,
  outfitting, `NavRoute`, and 55-minute timely station deduplication.
- **Colonization Tellus hub disambiguation and canonical alias handling**
  separates Exploration Hub (`Tellus_e`) from Industrial Hub (`Tellus_i`) in the
  bundled build catalog, project creation, planning pickers, previews, and Nexus
  views while resolving Raven legacy aliases (`tellus`, `coriolis`, `no truss`,
  `orbis`, `comos`) to their canonical layouts across landing-pad totals,
  combined reports, Fleet Carrier preparation manifests, and the system editor
  without silently altering untouched sites or reclassifying saved Exploration
  Hub builds.
- **Exploration history live-append recovery and diagnostic logging** prevents
  automatic value tracking from pausing when Elite Dangerous appends to the
  active journal during sync verification or schema/valuation rebuilds, when a
  background sync is cancelled during shutdown or commander switches, or when
  an unrelated journal temporarily fails to load, while preserving strict
  verification against tampered or truncated journals and logging history sync
  failures, recovery-paused transitions, and recovery completions to
  `srvs-*.txt`.
- **Massacre mission journal backfill and Ship-Launched Fighter visibility**
  automatically recovers stacked massacre missions and their kill counts from
  recent commander journals (isolated by commander and Live/Legacy galaxy) when
  enabling **Massacre mission helper** mid-session or when login `Missions`
  snapshots report active contracts accepted in earlier sessions, without
  double-counting kills during bootstrap or subsequent live updates. Also keeps
  the massacre missions overlay visible while piloting a Ship-Launched Fighter
  and matches massacre mission names, target factions, and mission givers
  case-insensitively.
