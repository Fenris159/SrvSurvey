# Spansh route searches

The **Spansh Search** button in the Route Workspace header opens a dedicated
search window. Choose a planner, fill its inputs, and select **Search**. SrvSurvey
submits the form, waits for the Spansh job, and automatically loads the result
into the navigation itinerary through the existing route importer. The search
window closes on success. Results become the active working route. SrvSurvey
automatically retains this itinerary, its progress, notes, and tracking settings
when the workspace closes or the application restarts. **Save As** separately
adds a named copy to the route library. Clipboard imports behave the same way.

Working routes are separate for each commander and for the ship, FC Routes, and
SC Routes workspaces. Reopening or reloading a workspace restores its working route.
A successful new search or import replaces it; an empty, failed, or cancelled
search preserves it. **New** clears the working route, **Reset** restarts its
progress, and **Undo** restores the saved baseline. Retaining a working copy
does not overwrite a saved route's definition or add an unnamed library entry.

The ship workspace offers Neutron Plotter, Road to Riches, Tourist Planner,
Galaxy Plotter, Expressway to Exomastery, and Colonisation Plotter. Ammonia,
Earth-like, rocky/high-metal-content, and trade searches are excluded.

The FC Route Workspace has its own header button and search window, offering
Fleet Carrier Router exclusively. Results retain the carrier logistics columns
and cannot be loaded into the ship itinerary. Carrier inputs include player
or squadron type, ordered destinations, used capacity, automatic starting-fuel
calculation, refuelling destinations, and manual tank/market Tritium when
automatic fuel calculation is off. Refuelling destinations must be included
among the route destinations. Capacity validation follows the selected type.

Carrier results read the API's `fuel_in_tank` column and numeric `0`/`1`
restock flags, while retaining support for older `fuel_remaining` and boolean
fields. Required restocks show **YES** and the recommended tonnage beside it.
Stops without a restock leave both restock cells blank; missing or zero
recommendations are stored as null. A genuine zero fuel balance still shows
**0**. Clipboard imports and searches share this parser and are tested against
the same captured 46-stop Sol → Colonia route, including its 953 t and 937 t
restocks.

The FC workspace's **Restock only when low** behavior optionally reinterprets
the imported logistics. Each arrival spends that jump's reported fuel cost.
Only when the remaining tank cannot fund the next jump does the plan transfer
market tritium, up to a full 1,000 t tank or the remaining market stock,
whichever is smaller. That stop shows **YES**, the amount transferred, and
the tank and market balances **after** the transfer. An exact fuel match
does not trigger a transfer, and the final stop never receives an unnecessary
top-up. After market stock runs out, the plan spends the remaining tank fuel.
If that cannot fund a jump, the workspace identifies the first unfunded
destination and leaves subsequent tank predictions unavailable. Missing
starting balances or jump costs keep the source table visible with an explanation.

The checkbox starts off for a newly imported or searched route. It retains
its setting with that working route across closes and restarts, and with
named routes when saved. Source rows remain unchanged in storage, so turning
the option off restores their exact original fuel/restock values and notes.
The overlay follows the same displayed fuel plan. Progress updates recalculate
from the original starting balances without charging earlier jumps twice.
This changes transfer timing using the supplied jump costs; it does not
recalculate the carrier's mass-dependent fuel cost or assume future mining.

Travel has adjacent **FC Routes** and **SC Routes** tabs for personal and squadron
carriers. They share saved itineraries, favorites, notes, imports and exports,
while each carrier keeps its own selected itinerary, progress, fuel plan and
working copy. The carrier identity is fixed by the workspace.

Each tab opens its own **Overlay settings** window with panel availability,
shortcut assignment and a next-jump information switch. These shortcuts use the
same saved bindings as Settings → Input. Both carrier overlays can appear at
once and have independent positions and appearance overrides. The existing
Travel overlay settings also retain access to both panels.

Next-jump information is enabled by default for each carrier. Its overlay can
follow a journal `CarrierJumpRequest` without an active route, including the
destination, pad lockdown, departure, arrival, cooldown and cancellation. An
off-route jump temporarily takes precedence over the planned destination
without changing the itinerary. Turn off that carrier's next-jump switch to
hide passive tracking while retaining its active-route overlay.

FC and SC auto-copy can remain enabled together. Opening the Galaxy Map copies
from the most recently selected enabled carrier route; each carrier's own
arrival events advance its itinerary separately. Both `CarrierJump` and
`CarrierLocation` observations can mark a waypoint reached when the carrier
identity and destination match, including jumps scheduled remotely. A commander's
ship jumps and countdown expiry alone do not advance a carrier itinerary.
Enabling auto-copy in Route Manager or Boxel turns both carrier auto-copy
settings off. Enabling a carrier's
auto-copy turns off regular-route and boxel auto-copy.


Carrier identity learned from typed journal events is retained when later stats omit the type, keeping squadron and personal observations separate even without CAPI.

Passive tritium values come from attributable carrier journal/CAPI observations. When origin and destination coordinates, tank fuel, and used capacity are known, the existing mass-dependent carrier fuel formula estimates the jump cost and remaining depot fuel; these values are labeled as estimates. **LOW TRITIUM** appears only when the projected post-jump depot falls below 200 t. Missing values and their labels are omitted. Spansh destination data can add **ICY RING**, **PRISTINE ICY RING**, and **ICY BODY** badges; pristine reserves must belong to the body with the icy ring. The editor includes a **Carrier next jump** variation using the same presentation. Departure-time expiry indicates transit; arrival requires a journal arrival event rather than being inferred from the departure timer.

Fleet-carrier route displays also show **ETR** at 20 minutes per remaining
jump, formatted as days, hours, and minutes with zero-valued units omitted
(for example, `ETR: 14h 40min` for 44 jumps or `ETR: 1d` for 72 jumps).
The estimate follows the overlay's remaining-jump count and
refreshes when route progress or the route itself changes. It stays fixed
between jumps, including while the separate departure/cooldown timer ticks.
It appears after the overlay's jumps-left text with the same typography, below
progress in the FC Route Workspace, and below the filename as the fourth line
of the main window's current FC route card. The position-editor preview uses
the same calculation. Paused routes retain their estimate. When no jumps
remain, all three displays hide the ETR, including its separator in the overlay.
Empty workspaces also hide the estimate.

Source fields start with the current system. Individual system fields and the
reusable waypoint entry use SrvSurvey's existing `SystemNameEntry` autocomplete.
Choose or type a system, select **+ Add**, and it appears in the ordered list
below; the entry clears for the next destination. Each row offers edit, remove,
move up, and move down. Edit loads the name into the same autocomplete entry;
**Save** or Enter commits it, and **Cancel edit** keeps the original. A pending
entry must be added or saved before submitting the search.

Neutron Plotter, Road to Riches, Tourist Planner, and Expressway to Exomastery
autofill **Range (LY)** from the current ship's journal `Loadout.MaxJumpRange`.
Opening the search window refreshes every retained planner's range. Ship changes
and fresh loadouts update the ranges as well; invalidating the ship clears its
previous range until a new complete loadout arrives. The fields remain editable,
and switching planners retains manual changes until the ship's range changes or
search reopens. Without a reported range, manual input remains available.
This is the journal's maximum with no cargo and only enough fuel for one jump,
rather than the ship's current laden range. Galaxy Plotter continues to use the
complete ship build; Colonisation Plotter and Fleet Carrier Router have no ship
jump-range field.
The range-based planners accept 10–100 LY. A reported range outside those bounds
leaves the field blank for manual entry instead of silently clamping the ship's
range to a different value.

Fleet-carrier destinations include per-row **Refuel** checkboxes while automatic
starting-fuel calculation is enabled. Removing or renaming a destination also
updates its refuelling selection. Carrier type and neutron supercharge options
use radio buttons; the website's boolean options retain their checkbox defaults.
Numeric inputs have a compact width, system entries fill the available width,
and long destination names wrap in their rows. The search footer remains visible
while the parameter area scrolls. Forms are tested at 560×500 and 720×820.

Galaxy and carrier submissions resolve exact system names to Spansh ID64s;
other planners submit names, following the website's current contract.

## Galaxy Plotter and the equipped ship

**Use current equipped ship** is enabled by default. The Ship Build field
automatically follows the current ship's EDSY SLEF export, including actual
journal engineering modifiers. It becomes available after a complete Loadout
for the identified commander's current main ship. Refitting, changing ships,
or leaving the main ship disables this automatic build until the journal
confirms a usable snapshot. Uncheck the option to paste an EDSY SLEF manually.

Spansh receives the original SLEF plus its required jump inputs: EDSY FSD fuel
coefficients, optimal mass, maximum fuel per jump, Guardian range boost, and
the journal's unladen mass and main/reserve fuel capacity. Actual engineering
values override base FSD values. The Mk II SCO drive uses Spansh's special
supercharge multiplier. Engineering mass changes update the cached unladen
mass by the difference between actual old/new module masses; an unverifiable
change waits for another complete Loadout.
Missing drive, mass, or fuel information produces an
error instead of guessed jump calculations.

Cargo, reserved fuel, the six supercharge/injection/refuelling checkboxes,
and all five routing algorithms remain editable. Searches follow Spansh's
anonymous form: Galaxy computation time is 60 seconds. Spansh account login,
saved website ship profiles, and account-only calculation-time controls are
not integrated.

## Cancellation and verification

**Cancel search** or closing the search window cancels submission/result polling.
Commander changes also cancel the operation. Failed, empty, or cancelled
searches preserve the existing itinerary. Search inputs remain available for
correction. Nothing overwrites a saved route automatically.

Request tests cover all seven planner endpoints, repeated waypoint fields,
checkbox/default parameters, exact ID64 resolution, ship calculations,
validation, cancellation, and workspace isolation. Avalonia interaction tests
exercise the header launcher, all forms, success handoff, and window lifecycle.
Two short live jobs verified Galaxy SLEF and carrier submission/polling on
2026-10-14, using synthetic data for Sol → Alpha Centauri. Game interaction
was not exercised.

The pre-commit hook runs
`pwsh ./tools/Test-ChangedCodeQuality.ps1 -BaseRef origin/SrvSurvey-Avalonia`.
It checks formatting, localization freshness, scoped Sonar/style rules, the
Core and Desktop test suites, mandatory journal-upload scenarios, and the
80% changed-code line/branch coverage gate. The standard Release build treats
warnings as errors. Current run-specific counts and results are recorded in
PR evidence and CI reports.

For the current website contracts and primary sources, see
[Spansh planner search contract](research/spansh-planner-search-contract.md).
The existing SLEF/data refresh workflow is described in
[Ship module data](ship-module-data.md).
