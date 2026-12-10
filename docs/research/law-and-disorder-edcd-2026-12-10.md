# Law and Disorder: EDCD compatibility audit

Checked on 2026-12-10. The rolling two-day window is **2026-12-08 13:54:54 UTC through 2026-12-10 13:54:54 UTC**. This records public upstream evidence and its implications for SrvSurvey RC77.33. The research records source and API behavior; it does not certify live gameplay.

## Coverage

Enumerated every public repository returned by the [EDCD organization repository API](https://api.github.com/orgs/EDCD/repos?type=all&per_page=100), including forks and archives: **16 repositories**. Enumerated all **105 branch references** and queried each branch's reachable commits in the fixed window. Checked release collections for every repository and organization-wide recently updated PRs/issues. Every collection fit its requested page size; no branch commit query reached its 100-result cap. Release collections may contain older pagination beyond the newest 100; none of the inspected newest releases was in the window.

The audit found activity in three repositories. No GitHub release was published in the window. The PR search returned 15 updated PRs; the issue-only search returned zero. Recent EDDI open PRs concern orbital-period reporting and translations, rather than an unmerged game-data contract. Commit counts below are per branch, not a sum of unique commits across branches.

| Repository | Branch refs checked | Commits in the window | Repository status |
| --- | ---: | --- | --- |
| [EDDN](https://github.com/EDCD/EDDN) | 14 | None on any branch | Not archived |
| [EDMarketConnector](https://github.com/EDCD/EDMarketConnector) | 14 | 5 merges on `develop`; dependencies only | Not archived |
| [EDCD.github.io](https://github.com/EDCD/EDCD.github.io) | 1 | None on any branch | Not archived |
| [FDevIDs](https://github.com/EDCD/FDevIDs) | 4 | None on any branch | Not archived |
| [coriolis-data](https://github.com/EDCD/coriolis-data) | 4 | None on any branch | Fork |
| [coriolis](https://github.com/EDCD/coriolis) | 5 | None on any branch | Fork |
| [EDDI](https://github.com/EDCD/EDDI) | 5 | 25 on `develop`; 56 on `l10n_develop` (overlap possible) | Not archived |
| [EDDP](https://github.com/EDCD/EDDP) | 1 | None on any branch | Not archived |
| [TCE-Relay](https://github.com/EDCD/TCE-Relay) | 1 | None on any branch | Archived |
| [Orbis](https://github.com/EDCD/Orbis) | 40 | None on any branch | Archived |
| [ed-forge](https://github.com/EDCD/ed-forge) | 7 | None on any branch | Not archived |
| [EDSY](https://github.com/EDCD/EDSY) | 2 | None on any branch | Archived |
| [EDDP-API](https://github.com/EDCD/EDDP-API) | 2 | None on any branch | Archived |
| [TickDetector](https://github.com/EDCD/TickDetector) | 3 | None on any branch | Not archived |
| [EliteCustomButtonNames](https://github.com/EDCD/EliteCustomButtonNames) | 1 | None on any branch | Not archived |
| [EDMC-Plugin-Registry](https://github.com/EDCD/EDMC-Plugin-Registry) | 1 | 9 on `main`; plugin registry maintenance | Not archived |

[EDMC development commits](https://github.com/EDCD/EDMarketConnector/commits/develop/), [EDDI development commits](https://github.com/EDCD/EDDI/commits/develop/), and [plugin registry commits](https://github.com/EDCD/EDMC-Plugin-Registry/commits/main/) support the active-repository findings. Raw inventory, exact query responses, upstream source downloads and hashes are retained outside tracked paths under the local release-work area.

## Changes inside the two-day window

EDDI's development branch contains these game-specific changes on December 9; these commits are **development source**, not evidence of a new released EDDI binary:

- [Government display changes from Anarchy to Criminal](https://github.com/EDCD/EDDI/commit/225ced9975d60b733f73424f57ab777f4511b7ca). The underlying government resource key remains `Anarchy`; consumers must not assume that a display rename implies a new journal identifier.
- [Criminal security handling](https://github.com/EDCD/EDDI/commit/f7dcd9c9bbb94beff27d0605d08a30518eccfa04) and [the subsequent token correction](https://github.com/EDCD/EDDI/commit/7afb67c6c0a3a470cb07d4449a293f6c880e66ad): `$GALAXY_MAP_SECURITY_low_criminal;`, `$GALAXY_MAP_SECURITY_medium_criminal;`, `$GALAXY_MAP_SECURITY_high_criminal;`, with `$GALAXY_MAP_INFO_state_lawless;` for unpoliced.
- [Record Cleaner replaces Facilitator / Interstellar Factors](https://github.com/EDCD/EDDI/commit/809111730156ad36e46c1871212680ffe22710a2). EDDI explicitly maps the `UnderworldContact` station-service resource to the English display name `Record Cleaner`. The live Spansh contract uses the raw `UnderworldContact` token, rather than that English label; the separate API audit records a real station example.
- [Ship and module Hot handling removed](https://github.com/EDCD/EDDI/commit/db042d99ac10d761b8824c73399e2ede4b7f7f7b). SrvSurvey must accept missing legacy fields; it must not equate the new ship notoriety mechanic with the retired module Hot state.
- [1E corrosion-resistant rack capacity correction](https://github.com/EDCD/EDDI/commit/415ae556ad4edb2f32c315b957d5c6ea3423f660). SrvSurvey uses journal-reported cargo capacity, rather than this EDDI calculation.

The maintained Brighter-Applications Coriolis [app](https://api.github.com/repos/Brighter-Applications/coriolis/commits?sha=live&since=2026-12-08T13%3A54%3A54Z&until=2026-12-10T13%3A54%3A54Z&per_page=100) and [data](https://api.github.com/repos/Brighter-Applications/coriolis-data/commits?sha=live&since=2026-12-08T13%3A54%3A54Z&until=2026-12-10T13%3A54%3A54Z&per_page=100) `live` branches were also checked as the upstreams of the EDCD forks; neither had commits in the window. These additional checks do not change the 16-repository EDCD inventory.

Other EDDI activity covers probability/body-report work, scripts, Selenium filtering, translations, merges and tests. EDMC's five December 9 development merges update types-requests, flake8, mistune, pytest and CodeQL; they do not establish a new journal or EDDN contract. Registry changes update plugin metadata and add ModernOverlayVR.

[Frontier's official 4.5.0.0 notes](https://www.elitedangerous.com/news/updates/4-5-0-0) confirm criminal systems, expanded security bands, unconfirmed and confirmed bounties, ship notoriety, Record Cleaners and the removal of Interstellar Factors. The official page was retrieved directly after the web reader failed; no secondary article is used to establish these facts.

## EDDN: game data versus network schema

The [live journal/1 schema](https://eddn.edcd.io/schemas/journal/1) was inspected directly. Its public event enum remains Docked, FSDJump, Scan, Location, SAASignalsFound, CarrierJump and CodexEntry. Message additional properties are allowed; government and security strings are not restricted to old enumerations. Personal `Wanted`, `ActiveFine`, localized strings and faction-specific private fields are disallowed.

No EDDN branch had commits in the window. The [live branch](https://github.com/EDCD/EDDN/tree/4ad669bb7bbe1eae080e4c354e786dca4db91f35) last moved June 17; master's December 5 update is a dependency bump. The three open EDDN PRs inspected are dependency updates, not bounty/criminal schemas. Thus the observed change is to the game's crime and security data; **no new EDDN bounty-message schema or deployment was verified**.

SrvSurvey already passes public government/security strings through the sanitizer and excludes unsupported crime events. Synthetic regression cases cover all three criminal security tokens plus unpoliced, preserve the raw government key, remove localized/personal values, and reject CommitCrime, CrimeVictim, CrimeConfirm, CrimeBountyPayoff and ShipTargeted for EDDN publication. These tests invoke the preparation boundary only: no data is uploaded.

The release branch's existing journal work separately retains the full new jurisdiction arrays and target fine/bounty fields for local use. It invalidates Inara's inferred credit balance after CrimeBountyPayoff until the journal supplies an exact balance. See the [pinned journal schemas](https://github.com/jixxed/ed-journal-schemas/tree/1d8bf3d2b9d6e4591e59ec43afdc8ef232693c55). Historical events and old Hot fields remain readable.

## Copperhead and modules: relevant changes before the window

A strict two-day-only scan would miss essential preparation. [EDDI added Copperhead and modules on December 6](https://github.com/EDCD/EDDI/commit/ddadd25254e907908a722b876c3b17dcdca647b9). The verified journal symbol is `MediumSmuggler01`, with a **Medium** landing pad. EDSY's maintained repository is [taleden/EDSY](https://github.com/taleden/EDSY), rather than the archived EDCD/EDSY repository.

EDSY added [Copperhead](https://github.com/taleden/EDSY/commit/e68443df87d04bcb49a09be0a52279dda788b8b0), [four new module families](https://github.com/taleden/EDSY/commit/bba248e4c6167d075149b02e0160359f2b076c72), and [the size-5 Mk II rack and Copperhead fitting exception](https://github.com/taleden/EDSY/commit/d3bcdf215105a497f052be32e4e5207950926dad) on December 6. The newest checked revision is `d3bcdf215105a497f052be32e4e5207950926dad`.

The module families are FSD Destabiliser Mine Launcher, Scanner Scrambler, Manifest Scan Neutraliser and Emissions Sink Stabiliser. The latter two are Copperhead-specific. Copperhead accepts Mk II cargo racks in its **second and third optional internal slots**, even though these are ordinary optional slots; other modules remain eligible there. General ship permission alone would incorrectly permit other slots, while the old cargo-only-slot rule would incorrectly reject both valid slots.

The existing importer is repinned to this immutable revision and records verified source hashes:

- `eddb.js`: `086537af2a0032ecb9f9ea7d3c4d6af83500a2ebb863bac2f2bf7a762dcc447c`
- `edsy.js`: `b4152bbe085e88aa1bc35e83ce1b30bcbaebdab90d3a37117dab70c7c0ea6543`

The refreshed snapshot contains **50 ships, 1,214 module records and 25 MercGear presets**. The release branch adds the Copperhead name to CAPI and the Medium overlay catalogue, adds its rack exception, and retains upstream equipment restrictions. No unverified ship Frontier ID, cockpit offset, module blueprint or statistical simulation value is invented. New MercGear announced in the official patch notes is not automatically a verified preset in this source snapshot; unknown journal module/engineering fields remain preserved.

## Spansh and Ardent

See the separate [Spansh and Ardent API audit](law-and-disorder-spansh-ardent-2026-12-10.md) for live endpoint evidence, terminology and limitations on dating API deployments. The API audit distinguishes observed current values from changes proven to fall within the two-day window.

Spansh added station popularity fields and a 3.7.0 source-package bump on December 10; served API documentation still reports 3.5.0. Live criminal security tokens and `UnderworldContact` already exceed its published enum lists. SrvSurvey reads these fields as strings, preserves provider filter values, and ignores additive popularity data. The station overlay now maps a reported `UnderworldContact` to Record Cleaner, using the EDDI resource mapping cited above; it also accepts the readable label and maps historical `Interstellar Factors Contact` reports to Interstellar Factors. This closes the API audit's baseline presentation finding without rewriting provider values or assuming payoff eligibility.

Ardent's sampled current routes/payloads remain compatible, with no in-window public commit found on the three inspected default branches. This does not prove there were no server-side changes. Copperhead acceptance by Spansh's backend and a bounty-aware planner or Ardent API remain unverified; no real commander build or route job was submitted.

## Validation scope

New tests use synthetic public-contract fixtures. Copperhead lookup and CAPI display tests were run against the old code first and failed for the expected missing identity. Fitting tests cover allowed slots, the adjacent excluded slots, size bounds, ordinary racks and exclusive modules on another ship. Source and unit checks do not establish live gameplay; release publication is verified separately by the protected-branch and packaging workflows.

Final validation on the prepared local changes: `pwsh ./tools/Test-ChangedCodeQuality.ps1` passed CSharpier, localization freshness, the warnings-as-errors Sonar profile build, 4,135 Core tests and 6,671 Desktop tests, with six expected platform/opt-in skips. The required journal-upload matrix passed all 66 mandatory cases. Measured changed-production coverage was 100% (49/49 line/branch points), above the 80% gate; this is not a claim of 100% whole-application coverage.

Deliberately disabling the Copperhead rack exception and bounty filtering made six focused Core cases fail. Removing the overlay identity and raw contact mapping made three focused Desktop cases fail. The intended source was restored before the final full gate. Repeating the pinned importer produced identical snapshot bytes. Private captures and validation logs remain outside the tracked tree. Release publication follows the protected-branch and packaging workflows.


Follow-up regressions also protect warning recovery after a Status.json metadata-access error with unchanged content/stamps, and verify legacy module/ship `isHot` values as well as omission when absent. The metadata recovery and historical provider-alias cases failed before their fixes. The legacy Hot assertions detect both dropped values and invented false values under deliberate mapper mutations.
