# Development and Validation

Last updated: 2026-12-23

## Branch purpose

`SrvSurvey-Avalonia` is the standalone converted application branch. It builds
without the WinForms project, Windows Application Packaging Project, helper
executables, or source-comparison tree. The pre-cleanup implementation and its
full porting audit remain recoverable on `cross-platform-development`.

## Current release candidate

The branch is versioned as **SrvSurvey-XP 2.1.3.0-rc.77.45**. Its development tag
is `xp2-v2.1.3.0-rc.77.45`, package manifests use `SrvSurvey.XP`, and distributable
filenames begin with `SrvSurvey-XP-2.1.3.0-rc.77.45`. The assembly
`FileVersion` remains numeric at `2.1.3.0` for Windows compatibility.

RC51 is the permanent legacy update anchor. Its release index is schema 1 and
contains only `win-x64` and `linux-x64`, even though the workflow also publishes
the AppImage and `.zsync` assets. The application in RC51 reads both schema 1
and schema 2 and scans both `xp-v` and `xp2-v` tags. RC52 and every later build
must use `xp2-v` and schema 2. Never publish a tag above RC51 with the `xp-v`
prefix: pre-RC51 clients choose the highest `xp-v` version before parsing the
index, so such a tag would permanently shadow the bridge.

## Build contract

The supported solution is `SrvSurvey.slnx` and requires the .NET
10 SDK. Release validation uses:

```console
dotnet tool restore
dotnet restore SrvSurvey.slnx
pwsh ./tools/Test-ChangedCodeQuality.ps1
dotnet build SrvSurvey.slnx --configuration Release --no-restore
dotnet test SrvSurvey.slnx --configuration Release --no-build --no-restore
```

`Test-ChangedCodeQuality.ps1` runs the same pre-build gates as CI: CSharpier,
Avalonia localization catalog verification, the `.editorconfig` type-style
rules and `tools/SonarCloud.ruleset` profile on changed C# lines, then
Coverlet OpenCover against the mapped test projects so changed production
lines/branches stay at SonarCloud's 80% new-code coverage minimum. Linux PRs use
`-FullTestSuite -ResultsDirectory artifacts/TestResults/quality` to retain a single
full-solution test run for coverage, required scenarios, and diagnostics; Windows
keeps its independent platform run. See [test lanes](../tests/README.md). Run
`dotnet csharpier format .` to format C# before committing. When user-facing
desktop text or Desktop source files change, regenerate catalogs with
`./tools/Generate-AvaloniaLocalization.ps1` (add `-TranslateMissing` for new
strings); the verification gate rejects stale catalogs.

Install the versioned git hook once per clone so those gates also block commit:

```console
pwsh ./tools/Install-LocalGitHooks.ps1
```

That sets local `core.hooksPath` to `.githooks`, where `pre-commit` restores
tools/solution packages and runs `Test-ChangedCodeQuality.ps1`. Use
`pwsh ./tools/Install-LocalGitHooks.ps1 -Uninstall` to remove the local hook
path.

`SonarAnalyzer.CSharp` is referenced centrally by `Directory.Build.props`, so
it runs in editors and every `dotnet build`. Analyzer warnings are treated as
build errors. Rule-specific exceptions belong in `.editorconfig` and require a
short rationale. `tools/SonarCloud.ruleset` mirrors the current SonarCloud C#
quality profile; `Test-ChangedCodeQuality.ps1` enables that full profile and
treats all build warnings as errors, including pre-existing warnings. Only the
separate `.editorconfig` style check is scoped to changed C# lines. The gate also
requires 80% line/branch coverage on changed production C#; an analyzer build
alone does not measure coverage. It also checks null-guarded event subscriptions explicitly
because SonarCloud can recognize newer null-conditional assignment syntax
before the installed SDK analyzer does.

The desktop language selector supports English, German, Spanish, French,
Brazilian Portuguese, Russian, Simplified Chinese, and pseudo-localization.

The Docker build runs the same solution build and test before exporting a
self-contained `linux-x64` publish directory. GitHub Actions additionally
creates checksum-indexed Windows and Linux archives, SPDX SBOMs, and an AppImage
validated for metadata, native dependency closure, extraction, and isolated
XWayland startup. Release AppImages are built on Ubuntu 24.04 to preserve their
native compatibility baseline, then the exact packaged artifact must pass the
same dependency and startup validation on Ubuntu 26.04 before publication.

The Mac jobs build `SrvSurvey.app` for Apple silicon and Intel, put each on a
disk image, and install, open and quit the packaged app before upload. Keep the
`.dmg` files out of `release-index.json`: released versions reject a schema 2
index that does not hold exactly three packages. A Mac checks the release's
assets instead and links to the release page. The app has an ad-hoc signature
because notarizing it needs a paid Apple Developer account.

## Release dependency caches

Linux release builds cache NuGet's downloaded packages with OS and architecture
keys. Project/tool manifests and SDK
configuration invalidate the key; a partial match can still supply unchanged
packages. `dotnet tool restore` and `dotnet restore` continue to run on fresh
runners to recreate project assets. No build output or embedded application
credentials are cached.

Windows release and SonarQube jobs keep NuGet's parallel network restore. On
GitHub, saving the expanded Windows package cache took 133 seconds; restoring
it took 39 seconds plus 9 seconds for project restore, compared with about
33 seconds for an uncached project restore. Excluding that cache avoids making
Windows setup slower and avoids transferring a 1 GB cache archive each run.

Ubuntu setup installs only missing required packages, without recommendations.
It caches `.deb` archives separately for Ubuntu 24.04/26.04 and the build/runtime
package sets. Runner image changes and a weekly key refresh permit updated
archives to be saved; APT always refreshes signed indexes and selects packages
from those current indexes. Installed OS directories and package databases are
never restored from a cache. An already provisioned runner skips APT entirely.
Index/archive downloads prefer Ubuntu's official HTTPS archive with a bounded
Azure mirror fallback. Only downloads are timed out, never an active package
installation. These helpers are intended for disposable Ubuntu x64 CI runners.

The pinned AppImage tools have a separate cache invalidated by their download
script. Every use verifies SHA-256 checksums, including cache hits. Missing or
corrupt entries are downloaded to temporary files and promoted only after
verification. Packages are already compressed, so artifact upload uses
`compression-level: 0` to avoid compressing them a second time. Builds, tests,
Sonar checks, journal scenarios, native OpenXR tests, SBOM generation, metadata
checks, and both Ubuntu runtime checks remain required.

Packaging and metadata jobs check out only the workflow's source commit. Linux
PR validation and Sonar analysis retain full history for merge-base checks and
analysis. Every release job uses that same commit. Choose a manual release's
branch or tag with GitHub's **Run workflow** selector or `gh workflow run --ref`.
The legacy `source_ref` input is an optional compatibility check and must match
the selected branch/tag or its commit SHA. A conflicting revision is rejected
before checkout, so manual dispatch cannot execute an arbitrary source revision
using another branch's cache permissions.

Exercise cache reuse, corruption recovery, failed downloads, mirror fallback,
and installation failures without changing the host:

```console
python3 -m unittest discover -s tests/scripts -v
```

Caches are an optimization; an eviction or dependency change can still require
a fresh download. Compare step timings on the next cold and warm GitHub runs
before attributing a total release-time improvement to these changes. In the
RC70 baseline run (`39795098591`), installing AppImage validation tools took
601 seconds, including 594 seconds to download 26.2 MB. That is the primary
regression this setup addresses; compiler and test execution still take time.

Local validation in fresh Ubuntu 24.04 containers took 77.0 seconds with empty
package caches and 7.9 seconds with restored archives (no package downloads).
Repeating setup in the provisioned container took 0.025 seconds. AppImage tool
setup took 10.5 seconds cold and 0.03 seconds with verified cached tools. These
measure setup under local network conditions, not total GitHub release times.

## RC70 release sequence

RC51 remains the permanent legacy bridge and RC69.8 is the preceding release
candidate. Do not dispatch RC70 until its pull request has merged into
`SrvSurvey-Avalonia` and the external publishing step has been explicitly
approved. Then update the local branch and verify the checked-in release
contract before starting the workflow:

```console
git switch SrvSurvey-Avalonia
git pull --ff-only origin SrvSurvey-Avalonia
pwsh ./scripts/Resolve-CrossPlatformReleaseContract.ps1 -Version 2.1.3.0-rc.70
gh workflow run build-srvsurvey-xp.yml \
  --repo Fenris159/SrvSurvey \
  --ref SrvSurvey-Avalonia \
  -f source_ref=SrvSurvey-Avalonia \
  -f release_channel=development
run_id=$(gh run list \
  --repo Fenris159/SrvSurvey \
  --workflow build-srvsurvey-xp.yml \
  --event workflow_dispatch \
  --limit 1 \
  --json databaseId \
  --jq '.[0].databaseId')
gh run watch "$run_id" --repo Fenris159/SrvSurvey --exit-status
```

The resolver output must report `xp2-v2.1.3.0-rc.70` and schema 2. After the
workflow succeeds, verify rather than replace its published assets:

```console
gh release view xp2-v2.1.3.0-rc.70 \
  --repo Fenris159/SrvSurvey \
  --json tagName,isDraft,isPrerelease,targetCommitish,assets
gh release download xp2-v2.1.3.0-rc.70 \
  --repo Fenris159/SrvSurvey \
  --pattern release-index.json \
  --dir artifacts/verify-rc70
pwsh -Command '$index = Get-Content artifacts/verify-rc70/release-index.json -Raw | ConvertFrom-Json; if ($index.schemaVersion -ne 2 -or $index.packages.Count -ne 3) { throw "RC70 release index contract failed." }'
```

Confirm that legacy clients still select `xp-v2.1.3.0-rc.51` and an RC51 client
selects `xp2-v2.1.3.0-rc.70`. Continue sequential RC version increments in the
`xp2-v` namespace; do not create any additional `xp-v` tag.

## User-facing release notes

Maintain the release notes in `CurrentReleaseNotes.md`. Start with the version
heading and a short introduction, followed by one `## What's changed` section.
Use flat bullets that name the affected workflow and explain the observable
improvement. Avoid commit links and generic statements such as "various fixes."

The in-app viewer extracts the introduction and this section, stopping at the
next second-level heading. Keep package details and testing notices in later
sections so they do not become additional change bullets. The publishing
workflow uses these checked-in notes for both new and repaired releases;
automatically generated commit lists are disabled.

The desktop build also embeds `CurrentReleaseNotes.md`. **Diagnostics > Updates >
Installed release notes** opens that installed copy without an update check or
network connection. **Available release notes** continues to show the newer
release returned by an update check. **Copy details**, beside the installed
version, copies the app version, selected release channel, OS description,
OS/app architectures, and .NET runtime for bug reports.

## Journal compatibility: Law and Disorder

The [EDCD audit](research/law-and-disorder-edcd-2026-12-10.md) covers every EDCD
repository and branch in the two-day window ending December 10, plus older
Copperhead preparation. The offline EDSY catalogue now includes Copperhead,
the new module families, and its second/third optional-slot Mk II rack rule.
The Medium overlay entry and CAPI name use `MediumSmuggler01`.

The [Spansh/Ardent audit](research/law-and-disorder-spansh-ardent-2026-12-10.md)
records current public contracts. Provider security/government values remain
strings; game-facing names must not replace provider filter tokens. Station
information displays `UnderworldContact` as Record Cleaner and historical
`Interstellar Factors Contact` reports as Interstellar Factors. No bounty-aware
API or Copperhead planner acceptance is claimed from catalogue/schema presence alone.

The 2026-12-09 compatibility baseline is
[ed-journal-schemas commit 1d8bf3d](https://github.com/jixxed/ed-journal-schemas/commit/1d8bf3d2b9d6e4591e59ec43afdc8ef232693c55).
The comparison starts at `e4976b5f`, before the Law and Disorder schema changes.
`LawAndDisorderJournalTests` uses synthetic events covering all 12 affected
event types through live monitoring, startup reads, historical reads, quest
payload resolution, and Inara mapping.

- `CommitCrime` and `CrimeVictim` retain their new `Jurisdictions` arrays,
  including faction/power IDs and localized names. `CrimeConfirm` and
  `CrimeBountyPayoff` pass through the journal reader like other events.
- `ShipTargeted` retains the global and unconfirmed local fine/bounty fields.
- `Statistics` retains the new crime, piracy, and separate stolen/illegal-goods
  statistics. Inara receives the current statistics without requiring the
  removed smuggling fields.
- `Loadout`, `MassModuleStore`, `ModuleRetrieve`, `ModuleStore`, `StoredModules`,
  and `StoredShips` accept the removal of `Hot`. Inara's stored-ship and
  stored-module snapshots omit unavailable `isHot` values and preserve explicit
  values from older journals.

`CrimeBountyPayoff` identifies cleared liabilities but supplies no total payment
amount. Inara credit reconstruction pauses after this event so later activity
cannot upload the pre-payment balance. It resumes when `LoadGame.Credits` or
`CarrierBankTransfer.PlayerBalance` supplies an authoritative balance. Crime
notices and confirmation events do not debit credits; older `PayBounties`,
`PayFines`, and `PayLegacyFines` events still apply their explicit `Amount`.
Multicrew activity remains excluded from the local commander's balance.

Unknown events and additional fields remain valid journal data. The envelope
keeps the original JSON and full payload, while projections consume the fields
they need. Do not add a strict schema allowlist to the runtime reader.

Status snapshots containing only `timestamp`, `event: "Status"`, and `Flags: 0`
are valid reader inputs; optional status fields remain at their default values.
Empty or incomplete writes still use the bounded retry and warning policy and
retain the last successfully read status. A failed read invalidates the cached
file metadata so a later readable snapshot is retried even if its size and
timestamps match the earlier successful read. Metadata-access failures likewise
invalidate the stamp and mark the reported error for recovery. Recovery is signaled even when
the restored payload is unchanged, allowing the journal-status warning to clear.
Missing files retain the pending recovery state; only a successful content read
can report that Status.json is readable again.

## Regression contract

- Journal coverage is a checked-in 74-event inventory. Each event needs a
  production consumer and event-specific assertions.
- Network coverage inventories all runtime surfaces and every `HttpClient`
  owner, including bounded streaming requirements.
- Overlay source inventories name the registered contracts and their source/test files.
  These are lint/navigation contracts; runtime rendering and interaction tests verify behavior.
  See the [behavior map and test lanes](../tests/README.md).
- Profile import remains backup-first, hash-verified, staged, and recoverable.
  Compatibility code and tests are part of the converted product, not a build
  dependency on the previous implementation.
  The [profile import audit](PROFILE_IMPORT_COMPATIBILITY.md) records the upstream
  save formats, Wine/Proton source detection, preservation of current progress,
  partial recovery warnings, and exclusion of imported overlay layouts.

## Upstream parity baseline

The latest source comparison was completed on 2026-08-23 against upstream
commit `b9cac22183f00d846fbbaca4c47a40d1677532c4`. Of the last five upstream
commits, the port absorbed the Guardian survey publication, Gamma T9 template
correction, and screenshot game-client-width correction. The WinForms
`FormMultiFloatie` static-instance cleanup has no corresponding static form in
the port. Preferred-commander startup and API-key management already use the
port's profile/settings workflows. The Guardian body-radius null guard is
already present in the proximity path, and biology predictions publish
method-local snapshot arrays rather than enumerating a shared mutable
collection. Focused data and screenshot tests lock the absorbed behavior; the
Guardian backend contract is recorded in
[`GUARDIAN_SURVEY_PARITY.md`](GUARDIAN_SURVEY_PARITY.md).

An additional delta review on 2026-09-05 covers upstream
[#1051](https://github.com/njthomson/SrvSurvey/pull/1051), merged as
`347846175ad531b68d0ce797a08d375483cefc10`. The port now keeps Fileheader
galaxy classification separate from LoadGame expansion flags throughout
profile selection, journey context, scan rewards, and network options.
EDDN retains nullable expansion flags and sends known `false` values; it does
not copy the legacy patch's truthiness filter. Inara already guards absent
commander identity, excludes Legacy uploads, and ignores object-valued
`Statistics.Multicrew`. Regression coverage includes Live Horizons profiles,
exploration/journey/system/boxel rewards, and EDDN session flag resets. This
targeted review does not advance the broader upstream baseline above.

A further delta review on 2026-09-05 covers upstream
[#1055](https://github.com/njthomson/SrvSurvey/pull/1055), merged as
`91e07f84b98f658fe662fe2d89cf44ff9ac59dce`. Rhino geometry and rig tracking
are adapted into a dedicated, theme-aware Surface mining panel, with the
existing Surface Survey panels suppressed while operating the Rhino or returning
to it on foot. The vehicle row provides separate Ship and Rhino guidance, with
an untracked X for the Rhino while aboard.
Demolished RavenColonial sites are recognized by the API model; the existing
Plan-only project picker excludes them. Unknown Guardian sites already use
nullable catalog/profile handling and site-type guidance in this port.
Spansh Fleet Carrier routes are deliberately excluded from this delta because
the port has its own implementation. Details and regression evidence are in
[`RHINO_MINING_PARITY.md`](RHINO_MINING_PARITY.md).

Because this branch intentionally excludes the previous application source,
future upstream commits must receive an explicit delta review rather than being
assumed covered by the standalone journal, network, and overlay inventories.

## Runtime verification

RC43 local validation on 2026-09-05 passed the Release solution build with
zero warnings/errors, formatting verification, and 3,243 tests (Core 1,423;
Desktop 1,807; Replay Controller 13). Guide search and automatic rig cleanup
on ship boarding are covered. Sidebar collapse/restore preserves workspace
selection and window size in dark/light themes and at increased application scale.
Named-resource coverage includes chat bookmarks, live bearings/distances,
near/far cues, rig isolation, and two-column layouts with 3, 7, and 21 targets.
The joined stream overlay's focus-loss and tracker-override regressions pass.
Production-template previews were inspected for the sidebar, mining layout,
and Monochrome Companion palette. This records
automated and headless validation; the native checks below remain separate.

Automated builds do not replace native testing with a live Elite Dangerous
session. Before promoting a release, verify on clean supported systems:

1. Windows portable startup, upgrade, rollback, and removal.
2. Linux AppImage startup on native X11 and XWayland. On Wayland, force an X11
   capture failure and verify the ScreenCast picker, Elite-window selection,
   restored selection, cancellation message, the Settings capture-source reset,
   capture diagnostics, and the rig-calibration **Test** path.
3. Journal attachment, game-window tracking, click-through overlays, global
   input, capture-dependent features, and overlay update cost during play.
4. Backup/import/restart using a representative existing profile.
5. On Windows, enable joined streaming with Elite running, switch to OBS, and
   select `[SrvSurvey.Desktop.exe]: SrvSurveyWindowOne overlay` in Window Capture.
   Verify that switching focus preserves the capture source, returning to Elite
   resumes overlay content, and disabling joined streaming removes its window.
   Also verify transparent capture and click-through behavior with the user's
   OBS capture method; headless lifecycle/style tests do not exercise native OBS.

Overlay runtime testing must cover both presentation backends. Leave
`SRVSURVEY_OVERLAY_HOST` unset to verify the established separate-window path
on Windows and ordinary X11/XWayland. Set it to `combined` before process
startup to exercise the shared host; set it to `separate` to verify the
fallback. For the combined host, verify dynamic-height panels, per-panel and
global opacity and scale, stream/OpenVR projection, edit-preview suppression,
live drag, transparent-gap click-through, game resize, and mixed-DPI monitor
movement. Route-specific validation must also exercise the shared route-body
preview/live presentation, body completion and scrolling while interaction is
enabled, Fleet Carrier route progression, and every carrier countdown phase.

Record release-specific runtime results in the release notes or issue tracker;
do not reintroduce the previous application source as a test oracle.
