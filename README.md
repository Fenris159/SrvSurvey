# SrvSurvey-XP

[![Current release](https://img.shields.io/github/v/release/Fenris159/SrvSurvey?include_prereleases&sort=date&filter=xp*-v*&display_name=tag&label=release)](https://github.com/Fenris159/SrvSurvey/releases)
[![Windows and Linux build](https://github.com/Fenris159/SrvSurvey/actions/workflows/build-srvsurvey-xp.yml/badge.svg?branch=SrvSurvey-Avalonia)](https://github.com/Fenris159/SrvSurvey/actions/workflows/build-srvsurvey-xp.yml)
[![SonarCloud quality gate](https://sonarcloud.io/api/project_badges/measure?project=Fenris159_SrvSurvey&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=Fenris159_SrvSurvey)
[![SonarCloud coverage](https://sonarcloud.io/api/project_badges/measure?project=Fenris159_SrvSurvey&metric=coverage)](https://sonarcloud.io/component_measures?id=Fenris159_SrvSurvey&metric=coverage)
[![License](https://img.shields.io/github/license/Fenris159/SrvSurvey)](LICENSE)

[![Active users (7d)](https://img.shields.io/endpoint?url=https%3A%2F%2Fsrvsurvey-telemetry.fenrisnihilus.workers.dev%2Fbadge&label=active%20users%20%287d%29&color=blue)](https://srvsurvey-telemetry.fenrisnihilus.workers.dev/public)
[![Active users (30d)](https://img.shields.io/endpoint?url=https%3A%2F%2Fsrvsurvey-telemetry.fenrisnihilus.workers.dev%2Fbadge%3Fvalue%3D30d&label=active%20users%20%2830d%29&color=brightgreen)](https://srvsurvey-telemetry.fenrisnihilus.workers.dev/public)
[![Linux users](https://img.shields.io/endpoint?url=https%3A%2F%2Fsrvsurvey-telemetry.fenrisnihilus.workers.dev%2Fbadge%3Fvalue%3Dlinux&label=linux%20users&color=orange)](https://srvsurvey-telemetry.fenrisnihilus.workers.dev/public)
[![Windows users](https://img.shields.io/endpoint?url=https%3A%2F%2Fsrvsurvey-telemetry.fenrisnihilus.workers.dev%2Fbadge%3Fvalue%3Dwindows&label=windows%20users&color=0078d4)](https://srvsurvey-telemetry.fenrisnihilus.workers.dev/public)

<sub>Counts represent anonymous installations. Activity badges use the last 7 or 30 days; Linux and Windows badges show lifetime totals.</sub>

[![Application language](https://img.shields.io/badge/application-C%23-512BD4?logo=dotnet)](https://github.com/Fenris159/SrvSurvey/tree/SrvSurvey-Avalonia/src)
[![.NET 10](https://img.shields.io/badge/.NET-10.0-512BD4?logo=dotnet)](https://dotnet.microsoft.com/)
[![Avalonia 12.1](https://img.shields.io/badge/Avalonia-12.1.0-8B44AC)](https://avaloniaui.net/)
[![SkiaSharp 3.119](https://img.shields.io/badge/SkiaSharp-3.119.4-00AEEF)](https://github.com/mono/SkiaSharp)
[![SDL3 3.4](https://img.shields.io/badge/SDL3-3.4.12-173B5E)](https://www.libsdl.org/)
[![CSharpier 1.3](https://img.shields.io/badge/formatter-CSharpier%201.3.0-2E7D32)](https://csharpier.com/)
[![Windows x64](https://img.shields.io/badge/Windows-x64-0078D4?logo=windows11)](docs/INSTALL_WINDOWS.md)
[![Linux x64](https://img.shields.io/badge/Linux-x64-FCC624?logo=linux&logoColor=black)](docs/INSTALL_LINUX.md)
[![macOS Apple silicon and Intel](https://img.shields.io/badge/macOS-Apple_silicon_%7C_Intel-555555?logo=apple)](docs/INSTALL_MAC.md)
[![Interface languages](https://img.shields.io/badge/UI_languages-7-0B7285)](#themes-overlays-and-accessibility)

SrvSurvey-XP is a cross-platform companion for **Elite Dangerous**. It reads the
game's journal and auxiliary files and turns them into live exploration,
exobiology, mining, navigation, Guardian, quest, colonization, combat and Fleet
Carrier tools. Its configurable in-game overlays keep useful information in view
without requiring constant window switching.

**[Download the current release](https://github.com/Fenris159/SrvSurvey/releases)**
· [Read the current release notes](CurrentReleaseNotes.md)
· [Report an issue](https://github.com/Fenris159/SrvSurvey/issues)

## Application preview

The images stay compact on this page. Select any tile to open the full screenshot.

<table>
  <tr>
    <td width="33%" align="center">
      <a href="docs/images/readme/commander-overview.png"><img src="docs/images/readme/commander-overview.png" alt="Light theme Commander overview" width="100%"></a><br>
      <sub>Commander overview and live journal state</sub>
    </td>
    <td width="33%" align="center">
      <a href="docs/images/readme/application-themes.png"><img src="docs/images/readme/application-themes.png" alt="Application theme choices" width="100%"></a><br>
      <sub>Six coordinated light and dark application themes</sub>
    </td>
    <td width="33%" align="center">
      <a href="docs/images/readme/overlay-editor.png"><img src="docs/images/readme/overlay-editor.png" alt="Mining overlays in the overlay position editor" width="100%"></a><br>
      <sub>Overlay editor with Mining panels and per-panel controls</sub>
    </td>
  </tr>
</table>

## Features

### Commander overview and live game state

- Shows the active Commander, game mode, system, body, journal health, current
  session and high-level trip and exobiology totals.
- Discovers Elite journals across supported Windows installations, common Linux
  Steam, Heroic, Frontier/Wine, Lutris and Bottles layouts, and CrossOver,
  Steam, Heroic and Whisky on a Mac.
- Supports multiple Commander profiles and can start an isolated SrvSurvey
  process for another saved Commander. Reopening the executable directly warns
  before replacing an existing instance; intentional parallel instances start
  from the Multiple commanders card.
- Optionally links a Frontier account with OAuth to enrich the Commander, Fleet
  Carrier, cargo, shipyard, market and Community Goal views.
- Combines live and historical journal data with public Community Goal details
  while keeping each Commander's personal contribution local.
- Rebuilds application state from historical journals and provides detailed
  source, processing, event-inspection and log diagnostics.

### Exploration and exobiology

- Tracks FSS and DSS progress, discovered bodies, system completion, first
  footfall status, estimated exploration value and prior scan information.
- Presents body information, orbital relationships, rings, surface signals and
  route-relevant stellar details in the application and overlays.
- Predicts possible organisms from body, atmosphere, temperature, gravity,
  volcanism, region and stellar conditions.
- Tracks active organic sampling, sample distance, unclaimed discoveries and
  estimated rewards, including first-footfall bonuses.
- Includes Codex reference browsing, regional discovery progress, Codex Bingo,
  Commander history and Canonn-backed discovery information.
- Supports procedural boxel searches, completion auditing and survey statistics
  for systematic exploration projects.

### Travel, routes and location tools

- Records expeditions under **Navigation → Journeys**, with dated starting-visit
  selection, archive/restore and historical deletion. Completed Journeys export
  portable HTML reports with a clickable route map and photograph gallery; share
  the containing folder with its `images` subfolder. Active Journeys survive restarts.
- Imports and follows routes, including Spansh route results and Fleet Carrier
  routes, with jump, refuel and neutron-star guidance overlays. Dedicated FC Routes
  and SC Routes track personal and squadron carriers independently, share saved
  route bookmarks, and can both use auto-copy. Route Manager and Boxel auto-copy
  turn both carrier auto-copy options off.
- Provides spherical searches, nearby-system and biology searches, distance
  shortcuts and ground-target navigation.
- Maintains shared bookmarks for systems, bodies, rings and surface locations
  with categories, notes, attached screenshots and JSON import/export. Surface
  Mining maps add favorites and a favorites-only filter.
- Tracks Fleet Carrier identity, cargo, plotted jumps and construction-project
  relationships from journal and optional Frontier data.

### Ship mining workspace

- Records mining sessions, elapsed time, asteroid counts, prospecting results,
  refinery output, raw materials, cargo and mining missions.
- Keeps sortable current and historical reports, manual refinery estimates,
  notes, screenshots and CSV history import.
- Produces offline HTML reports suitable for printing or saving as PDF, plus ZIP
  backups containing mining data, shared bookmarks and screenshot attachments.
- Provides ship-only mining notifications with several persistent prospector
  results, a dedicated cargo-capacity overlay and highlighted mineral targets.
- Configurable mineral thresholds and named announcement presets use separate
  selectable lists, including rename/delete workflows. Announcements can use a
  built-in chime or local Windows/Linux speech services.
- Includes a [Firegroups workspace](docs/firegroups-workspace.md) and reference
  overlay so mining equipment and active groups remain visible in the cockpit.

### Mining searches: Powerplay merits and surface profit

**Powerplay merit mining — Mining > Powerplay.** Find mining and selling
opportunities suited to your chosen Power and goal. **Planetary Mining** adds
landable-body searches alongside traditional ring mining, with filters for
minerals/metals, opposing Powers, system state, market age, demand and landing-pad
size.

**Surface mining for profit — Surface Mining > Search.** Find promising landable
bodies and nearby stations buying their minerals/metals. Compare prices, demand,
body details and mine-to-sell distances to plan valuable, short mining loops.
Choose target commodities and limit the search radius, selling distance and
landing-pad size.

Select either compact preview to open the full screenshot.

<table>
  <tr>
    <td width="50%" align="center" valign="top">
      <a href="docs/images/readme/powerplay-mining-search.png"><img src="docs/images/readme/powerplay-mining-search.png" alt="Powerplay merit mining search with Planetary Mining selected, Power and goal filters, and landable-body results" width="100%"></a><br>
      <sub>Powerplay merit mining with Planetary Mining alongside ring mining</sub>
    </td>
    <td width="50%" align="center" valign="top">
      <a href="docs/images/readme/surface-mining-search.png"><img src="docs/images/readme/surface-mining-search.png" alt="Surface mining profit search linking selling stations, prices and demand to nearby mining systems and body details" width="100%"></a><br>
      <sub>Surface mining profit search with nearby selling stations and mining systems</sub>
    </td>
  </tr>
</table>

#### More ways to find places to mine

- **Hotspot List** shows supported commodities, compatible body types and a
  community price snapshot. Chosen commodities can stay visible in the compact
  Mining Ref overlay.
- **Surface Hunt** ranks useful body types and shows geology, stellar clues and
  market values for finding promising planetary mining locations.
- Ring and hotspot searches combine local data, bundled reference data and
  Spansh results. Commodity-market, system and trader searches include distance
  shortcuts and available Fleet Carrier observations.
- Commodity prices use Ardent with Spansh fallback; Powerplay searches use
  Spansh. EDDN sharing contributes your observations through the existing upload
  settings. Mining searches do not subscribe to or cache incoming EDDN data.

### Surface Mining maps and survey guidance

Surface Mining combines reusable planetary mining-location maps with live Rhino
guidance. The complete workflow is also available in **Guides > Surface mining**
inside the application and in the [Surface Mining guide](docs/SURFACE_MINING.md).

- Creates a separate bookmark for each planetary mining-location signal using
  its measured border radius, calculated center and signal number.
- Automatically selects the relevant map when the player enters its saved border
  and unloads it after leaving the location.
- Stores each deposit's commodity, mineral amount, density, coordinates, bearing,
  distance, update time and rig capacity. Low, Medium and High accept the shorter
  `l`, `m` and `h` command forms.
- Shows fixed 1 km distance rings through the first whole-kilometer ring outside
  the saved border. Map zoom enlarges deposits and the location geometry while
  bearing spokes remain fixed and readable.
- Filters deposit markers by commodity, mineral amount and density. Labels can be
  hidden in the Overview Map while rig counts remain visible.
- Supports map favorites, expandable per-deposit bookmark details, a movable
  4.5 km planning circle and UTF-8 CSV export for third-party tools.
- Places distant deposit markers from the player's live coordinates, or records
  exact `here` positions. Duplicate protection prevents likely accidental
  same-commodity markers while precise overlapping deposits remain possible.
- Re-centers a corrected map without moving existing deposits and can move the
  nearest matching marker to the player's current position.

#### Guided location survey

Start `.mining survey` to open a dedicated overlay that walks through border and
center setup and then generates an efficient outward scan route. Waypoints remain
inside the measured location border, account for the surface scanner's 2 km
coverage while the Rhino is moving and visit small coverage gaps while the player
is already nearby. Progress is saved after every phase and waypoint so the route
can resume after a game or application restart.

The guide keeps deposit-marking commands visible while scanning. Use
`.mining waypoint next`, `.mining waypoint prev` or `.mining survey complete` to
adjust or finish the route manually.

#### Rhino rig tracking

- Tracks six rig positions per Commander, system and body through configurable
  shortcuts and restores them after restart.
- Draws 70 m rig work rings, live bearing and distance cues, a close pickup cue
  below 5 m and a 78 m deployment-exclusion warning.
- Follows the active or parked Rhino context and keeps resource bookmarks separate
  from the rig slots.
- Can clear the body's rigs automatically when returning to the player's own ship;
  this cleanup is configurable and does not remove named resource bookmarks.
- Stores the number of rigs a deposit can fit with `.mine rigs <number>` and
  displays it in map labels and expanded bookmark details.

#### Automatic rig-placement guide

Use `.mine splat` while driving the visible edge of a mapped deposit in turret
mode. SrvSurvey traces the Rhino's path and closes the outline after a valid full
circuit returns to its starting area. A hybrid search then fits the greatest
valid arrangement it can find, up to six separate square rig suggestions, inside
circular, oval and irregular traces while respecting the 78 m placement exclusion
distance. A small valid trace still receives a single suggestion.

The compact radar draws the splat as a dotted outline and keeps recommended
positions separate from rigs that were actually deployed. It automatically zooms
closer while tracing and as the Rhino approaches a suggestion, making final
alignment practical before placing and tracking the rig.

<table>
  <tr>
    <td width="33%" align="center">
      <a href="src/SrvSurvey.Desktop/Assets/SurfaceMining/splat-align-border.png"><img src="src/SrvSurvey.Desktop/Assets/SurfaceMining/splat-align-border.png" alt="Rhino aligned on a surface deposit border" width="100%"></a><br>
      <sub>Align the Rhino on the visible border</sub>
    </td>
    <td width="33%" align="center">
      <a href="src/SrvSurvey.Desktop/Assets/SurfaceMining/splat-tracing.png"><img src="src/SrvSurvey.Desktop/Assets/SurfaceMining/splat-tracing.png" alt="Surface deposit boundary tracing in progress" width="100%"></a><br>
      <sub>Trace the full deposit boundary</sub>
    </td>
    <td width="33%" align="center">
      <a href="src/SrvSurvey.Desktop/Assets/SurfaceMining/splat-rig-layout.png"><img src="src/SrvSurvey.Desktop/Assets/SurfaceMining/splat-rig-layout.png" alt="Completed trace with recommended rig positions" width="100%"></a><br>
      <sub>Use the calculated rig suggestions</sub>
    </td>
  </tr>
</table>

### Guardian sites, settlements, quests and colonization

- Browses Guardian ruins and structures, opens live site maps and tracks local
  visits, POIs, pylons, relic headings, obelisks, materials and Ram Tah logs.
- Provides site-type and alignment guidance, configurable Guardian overlays,
  survey editing and verified survey-share bundles.
- Tracks nearby human settlements and surface-site activity from journal events
  and Canonn reference data.
- Runs local quest definitions with communications, objectives, progress and
  journal-driven updates.
- Manages Raven Colonial construction projects, required commodities, delivered
  cargo, payment estimates, project status and Fleet Carrier supply planning.
  Planned sites are included as `(Plan)` projects with catalog cargo estimates.
  Their needs can be previewed, selected for Market Search, and allocated to a
  ShoppingList. Plans and local Show preferences are cached per commander and
  remain available while traveling. Live builds replace matching plan estimates.
  The My build projects toolbar filters by system and by All Projects, Building,
  or Planning. Both filters default to All. A saved Raven API key discovers plans
  across the commander's Raven systems without requiring a visit; cached plans
  remain available when a refresh fails.
  Make Focus limits the commodity overlay to one live build or planned site.
  Plan focus is saved per commander and compares catalog needs with Use Carrier
  cargo. Clear Focus restores the combined Show selection. Market Search project
  tags retain their button appearance when unselected and remain independent of focus.
  Use Carrier and the FC Diff carrier choice mirror each other in both directions.
  Prepare new project becomes Cancel while the form is open and resets the draft.
  Colonization opens on Projects, followed by Market Search, System Editor, and
  Settings tabs. Projects contains Create a project, My build projects, and Live
  Depot. Consent and cargo sync live on Settings; system sites remain expanded
  on System Editor.
  Projects selected with Show appear in the commodity overlay when docked with
  auto-hide enabled, even when Colonization commodities availability is off.
  Turning availability on keeps the panel visible after undocking for that session.
  Ctrl+Alt+Shift+X toggles Collapse cargo groups when enough on FCs and saves the
  preference. Hide collapsed groups controls whether collapsed groups are hidden.
  Assign the shortcut under Panel availability and shortcuts in Colonization
  overlay settings or in Settings → Input. Global keyboard input must be enabled.
- Refreshes shopping needs from Raven Colonial before each market search. Optional
  Auto Refresh polls project data every 60 seconds for the current session, stops
  after one hour, and updates open shopping needs without replacing saved market
  results. Active builds and visible planned sites from the current and known
  build systems appear in the project list, including unlinked catalog plans.
  LOADED estimates the percentage of each project's remaining needs covered by
  stock from the selected carrier, or all linked carriers for ALL. It recalculates
  when needs or stock change and displays two decimal places. Use Carrier defaults to ALL,
  restores the commander's saved selection after loading, and chooses the starting
  carrier for FC Diff and the manifest editor.
- Edits manifests for all commander-linked Fleet Carriers, including teammates’
  carriers, in a compact Raven-style popup. Select a carrier, refresh its Frontier
  data, update its system and grouped cargo amounts, or add/remove commodities.
  Frontier refresh enforces five minutes between attempts, including reopening
  the editor. Hide Non-Colony Commodities starts enabled; hidden cargo is retained
  on Save, and other goods use their market categories when shown.
  The system field uses the shared system autocomplete; Save updates the carrier's
  Raven Colonial location before saving its manifest.
  A read-only Journal column compares Raven amounts with local CAPI totals plus
  later journal transactions; unavailable local totals display N/A.
- Selects builds with project tags in the Market Search tab, independently of
  Show in the project list. Available tags follow the Projects tab’s system/status
  filters and order; selected projects outside that view remain available to
  remove under **Selected outside filters**. Search uses combined commodity needs,
  editable search location/radius, and concurrent Spansh/Ardent market results.
  Compact result columns sit inside full-width rows. Expanded commodity tags wrap
  across the available width; scrolling starts after twenty collapsed rows of
  content, with its scrollbar beside the results. Accent-colored instructions
  explain ShoppingList toggles, and rows have no selection highlight.
  Commodity toggles and Select All/Select None filter markets; station commodity
  tags use a secondary highlight for ShoppingList selections and remain available
  to toggle off. Spansh reuses saved search pages and Ardent allows
  at most three nearby commodity requests at once.
  Pad size, market age, arrival distance, carriers, surface ports and full-supply
  filters refine the results. FC Diff starts enabled and subtracts manifest stock
  from all linked carriers or one selected carrier before allocating ShoppingList
  purchases. Shopping selections, results and controls persist
  between sessions; Market Search restores them after current projects load, and
  Refresh updates market stock. Partial provider responses remain usable; a total
  provider outage keeps previous results.
  Click station names or individual goods to build a persistent ShoppingList tree.
  A new search or Clear Search resets the ShoppingList. Hide short supplies or sort
  by the most available commodities; remove ShoppingList goods or whole stations
  with the red × buttons. Purchases are capped by remaining need and station stock;
  ShoppingList allocations reduce remaining needs, and removals restore them while
  selected station tags remain available for toggling off.
  A nonempty ShoppingList also appears as a passive, themed in-game tree panel.
  It starts at the left-center of the screen, grows to half the monitor height,
  then scrolls using the standard overlay interaction mode. Its width follows
  the longest row. In interactive mode, use the red × buttons to remove goods
  or stations, or click a system name to copy it for the Galaxy Map. Position, growth,
  typography and scale are available alongside the other colonization panels
  in the editor's Combat & colonization category.
- Tracks massacre missions and relevant ship or on-foot combat events with
  dedicated compact overlays.

### Themes, overlays and accessibility

- Includes Blue, Green and Monochrome application themes in coordinated light
  and dark variants. On Windows 11, the main window's native caption and border
  follow the selected theme and use a quieter palette while inactive. In-game
  overlay palettes are configured independently.
- Collapse the sidebar to use themed workspace, commander and category icons;
  expand it to restore text labels. See the
  [navigation icon sheet](docs/images/navigation-icons.png).
- Provides a visual overlay editor with live previews, category filtering,
  drag-and-drop placement, anchors, global and per-panel opacity, scale and
  visibility controls.
- Supports separate native overlay windows and a combined host, configurable
  keyboard/controller shortcuts, click-through behavior and [vehicle-specific
  exceptions](docs/overlay-vehicle-exceptions.md).
- Provides a [joined stream overlay](docs/JOINED_STREAM_OVERLAY.md) named
  SrvSurveyWindowOne for capture software such as OBS.
- Ships English, Deutsch, Español, Français, Português (Brasil), Русский and
  简体中文 interfaces, plus a Pseudo locale for localization testing.
- Handles narrow layouts with application-wide horizontal mouse-wheel, trackpad
  and Shift+wheel scrolling where tables need additional width.

### Settings, guides and diagnostics

- Organizes application, desktop, privacy, data, screenshot and input options in
  a searchable settings workspace.
- [Processes Elite BMP screenshots](docs/SCREENSHOTS.md) and optional Steam JPEG screenshots into the
  shared Journey PNG library. Sources support automatic detection and manual
  selection; the fixed output folder has an **Open folder** button. Location
  labels use capture-time journal context, and original-file removal is optional.
- Includes in-app feature guides, a chat-command reference and an overlay icon
  glossary.
- Shows the active journal sources and parsed live state, processes historical
  journals, inspects individual events and exposes application logs.
- Exports reproducible diagnostic journal replays and includes a separate replay
  controller for development and troubleshooting.

### Data sharing, updates and recovery

- Keeps EDDN, Inara, EDAstro, EDSM and VoxStellar publication separately controlled and
  disabled until their individual opt-in requirements are met.
- [Stealth Mode](docs/stealth-mode.md) holds enabled EDDN, Inara, EDAstro and EDSM
  reports across sessions until docking. Raven and read-only lookups continue;
  VoxStellar has a separate opt-in and is not held by this setting.
- [Discord carrier announcements](docs/discord-carrier-announcements.md) can post
  personal and squadron carrier jump events to a channel webhook.
- Warns against enabling equivalent sharing in more than one Elite Dangerous
  third-party application, avoiding duplicate or conflicting submissions.
- Uses bounded network requests, validated data shapes and durable retry queues
  for supported integrations. Canonn, Spansh, EDSM, Inara, Raven Colonial and
  application-owned reference catalogs are isolated from one another.
- Stages and verifies application and reference-data updates with hashes,
  manifests, backups and rollback support.
- Imports an existing SrvSurvey profile through a verified backup-first process;
  the selected source profile is never modified.

See [Privacy and network sharing](docs/PRIVACY.md),
[profile migration](docs/DATA_MIGRATION.md),
[journal coverage](docs/JOURNAL_COVERAGE.md) and
[network coverage](docs/NETWORK_COVERAGE.md) for the detailed contracts.

## Installation and platform support

Self-contained packages are published for **Windows x64** and **Linux x64**.
Linux releases include an AppImage and a portable archive. A separate .NET
installation is not required for packaged builds.

- [Install on Windows](docs/INSTALL_WINDOWS.md)
- [Install on Linux](docs/INSTALL_LINUX.md)
- [Linux troubleshooting](docs/Linux_Troubleshooting.md)
- [Overlay troubleshooting](docs/Overlay_Troubleshooting.md)
- [Ubuntu 26.04, Elite Dangerous, and Gamescope setup](docs/UBUNTU_26_GAMESCOPE.md)
- [Steam Deck Gaming Mode setup and validation](docs/STEAMOS_GAMING_MODE.md)
- [CachyOS, KDE Plasma, and Gamescope setup](docs/CACHYOS_GAMESCOPE.md)

Linux overlays support native X11 and XWayland. A Wayland desktop must expose an
X11 `DISPLAY` through XWayland for game-window tracking, click-through overlays,
and global input. Capture-dependent FSS tuning, first-footfall inference, and
rig detection can use the desktop ScreenCast portal and PipeWire when the
compositor blocks X11 screen capture. Pure native Wayland is not currently a
full-functionality overlay target.

If the wrong window or monitor was shared, use **Settings → Application →
Wayland screen capture → Choose capture source again**. This control is enabled
only in Linux Wayland/XWayland sessions and restarts SrvSurvey before the next
capture attempt; the desktop picker opens only if normal X11 capture fails and
the Wayland fallback is needed.

On Linux, automatic restarts wait for the retiring process before launching its
replacement, and repeated matching X11 or renderer failures are summarized in
the log. If GLX initialization still fails, the software-rendering diagnostic
override is documented in the Linux installation guide.

## Build and validation

Install the .NET 10 SDK, then run:

```console
dotnet tool restore
dotnet restore SrvSurvey.slnx
pwsh ./tools/Test-ChangedCodeQuality.ps1
dotnet build SrvSurvey.slnx --configuration Release --no-restore
dotnet test SrvSurvey.slnx --configuration Release --no-build --no-restore
```

`Test-ChangedCodeQuality.ps1` covers CSharpier, Avalonia localization catalog
verification, and changed-line Sonar/style gates. Install the local pre-commit
hook once per clone with `pwsh ./tools/Install-LocalGitHooks.ps1`.
The supported stack is intentionally small:

| Area | Technology |
| --- | --- |
| Runtime | .NET 10 with nullable reference types and implicit usings |
| Desktop UI | Avalonia 12.1 with Fluent controls and Inter fonts |
| Rendering | SkiaSharp 3.119 |
| Global input | SDL3 and SharpHook |
| VR support | OVRSharp binding with Valve OpenVR 2.15.6 clients |
| Storage | Newtonsoft.Json and application-owned JSON stores |
| Formatting and analysis | CSharpier, SDK NetAnalyzers and SonarAnalyzer.CSharp |

See [Development and validation](docs/DEVELOPMENT.md) for the repository layout,
release workflow and platform-specific development notes.

## Project status and feedback

SrvSurvey-XP is an active cross-platform conversion of SrvSurvey. Existing
profiles are supported through the verified importer, while Windows and Linux
packages use the independent XP release channel.

Please report defects and feature requests through the
[issue tracker](https://github.com/Fenris159/SrvSurvey/issues).

SrvSurvey is an independent third-party application and is not affiliated with
Frontier Developments.
