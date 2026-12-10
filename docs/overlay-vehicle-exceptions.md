# Overlay vehicle exceptions and Firegroups

Requested behavior: rename Mining firegroups to Firegroups, move it to Status & utilities, remove its title header, show Group/Primary/Secondary vertically and default to the bottom-right. Each overlay settings page provides an Overlay Exceptions dialog with category allow lists grouped as Small, Medium, Large, Vessel / Vehicle, and Check All / Uncheck All controls.

## Behavior

Colonization defaults to allowing Small, Medium and Large ships, with every entry in Vessel / Vehicle unchecked: Nomad, SRVs, Rhino, Fighters, On foot and Other / unknown. Other categories default to allowing all their entries. Saved selections take precedence over these defaults. Filters use the current Status.json boarded flags and the shared JournalSessionState ship/SRV identity. On foot never falls back to a parked ship; fighters have one catch-all entry. Other / unknown lets users control unrecognized types or missing boarded information. Taxi and multicrew passenger contexts also use this entry because the journal can retain the player’s owned ship rather than identifying the vessel they are riding in; piloted fighters still use Fighters. Category settings persist in the existing UI settings document under OverlayVehicleAllowLists. An empty saved array disallows every entry, while an absent category uses its defaults.

The shared registry applies a distinct VehicleExcluded presentation reason, preserving domain intent and user visibility toggles. This affects separate/combined windows and the registry render sources used for stream/VR. Offline position previews do not use that runtime gate. A panel shared by multiple settings categories must be allowed by each. Global settings control the panels assigned to Global (Status & utilities); the Flight warning retains its existing Exploration settings ownership.

Legacy allow lists inherit Copperhead from their previous Other / unknown selection.
Reads normalize this in memory; the next explicit save persists the inherited choices.
Each category's array carries its own metadata object marking migration, so profile
sync transfers the choices and marker together as one atomic value. Later
Copperhead selections remain independent, including exclusions while unknown stays
allowed. Empty lists, missing-category defaults and other ship choices are preserved.

Firegroups retains its stable PlotMiningFiregroups identity, shortcut and commander settings. Existing custom placements remain intact; new/default placement is right/bottom with an eight-pixel margin. Firegroup bindings follow Status.json's current group for the identified boarded ship's saved loadout configuration, independently of mining-session and supercruise notification preferences. Firegroups now has its own settings and exceptions window; see [the Firegroups workspace](firegroups-workspace.md). Notifications retain their existing mining-only rules.

## Catalog sources

Catalog verified 2026-12-10: 50 ship types plus Nomad, Scarab SRV, Scorpion, Rhino, Fighters, On foot and Other / unknown. Journal symbols come from [EDCD FDevIDs shipyard.csv](https://github.com/EDCD/FDevIDs/blob/master/shipyard.csv); ship sizes and display names come from [EDCD coriolis-data ship definitions](https://github.com/EDCD/coriolis-data/tree/master/ships). The newer Lynx Highliner is Medium per [Frontier's official update announcement](https://steamcommunity.com/app/359320/announcements/). The Anaconda Mk II is Large per the pinned [EDSY reference data](research/anaconda-mkii-reference-data-2026-10-20.md). Copperhead (`MediumSmuggler01`) is Medium per the [Law and Disorder source audit](research/law-and-disorder-edcd-2026-12-10.md). No runtime download is required; unknown future types use the explicit fallback entry until the catalog is updated.

## Validation

Focused vehicle-exception checks cover boarded vehicle versus mothership selection, on-foot/fighter precedence, recent ship symbols, persistence, all/none selection, category isolation, registry visibility restoration and compact vertical presentation. Copperhead regressions cover inherited legacy choices and later exclusions surviving restart; a two-device profile merge and backup round-trip cover migration state staying with each category. The Colonization regression verifies unchecked Vessel / Vehicle defaults, both panels hiding on foot despite retained Docked flags, restoration when boarding, and saved overrides surviving restart. Headless dialog and overlay rendering supplement source checks; live gameplay remains a user validation step.

## Standards review

No confirmed documented-standard breach or consequential structural smell. Review found outdated Firegroups activation instructions in the workspace and Guides; both now describe global settings and the independent boarded-vessel eligibility. Registry lifecycle and user visibility gates remain separate.

## Spec review

The reviewer found the same outdated activation and vehicle guidance. It is corrected. No concrete defect was found in boarded resolution, category persistence, bulk selection, shared registry gating or compact presentation. Both reviewers inspected source only; gameplay was not validated.

Standards: 0 unresolved findings (1 guidance finding addressed). Spec: 0 unresolved findings (1 guidance finding addressed). No remaining worst issue in either axis.
