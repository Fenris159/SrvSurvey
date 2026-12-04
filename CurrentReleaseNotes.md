# SrvSurvey-XP 2.1.3.0-rc.77.30

RC77.30 brings offscreen WayVR live-panel and calibration rendering, controller
aiming beams across OpenVR and OpenXR, a bundled Khronos OpenXR loader in
portable Linux packages, reliable personal and squadron Fleet Carrier itinerary
tracking across docked, on-foot, and remote jumps, and EDDN whitelist
compliance fixes.

## Before upgrading

Exploration history uses schema 6, introduced in RC77.21. RC77.20 cannot open
that catalog. Keep a pre-upgrade copy of your data folder if you may need to
roll back to RC77.20 or earlier. If journal ordering cannot be verified,
automatic exploration value tracking pauses until history recovery or a new
explicit reset.

## What's changed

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
