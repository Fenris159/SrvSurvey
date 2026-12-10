# Law and Disorder: Spansh and Ardent contract audit

Audit window: **2026-12-08T13:54:54Z through 2026-12-10T13:54:54Z**.
Public-source observations: **2026-12-10T13:56:52Z–14:04:16Z**, after the
window closed. All times below are UTC. Code inspected in the existing
`journal-law-disorder-release` worktree, initially clean at
`2a12de81de7826e3f22b2c91a3e191cfbf8936cd`.

This research does not certify the whole application or live gameplay.
The research task wrote only this report; no implementation changes,
tests, installation, commits, pushes, PRs, merges, or workflow dispatches were
performed. Requests contained public system names, public market IDs, and public
filters only; no commander logs, journals, credentials, or account data were sent.
The two small search POSTs were database lookups with `size: 1`, not route-job
submissions. Other source/test edits were present at completion from concurrent
work; this task did not modify or revert them. Findings describe the inspected
baseline, before any subsequent parent fixes.

## Findings

1. **Live Spansh data already contains criminal security values and a new service
   token that its published schemas omit.** Exact search and dump examples are
   below. SrvSurvey's relevant parsers use strings and selected JSON properties,
   so these additions do not cause enum deserialization failures.
2. **A confirmed application presentation gap exists:** the station-information
   overlay's selected-service list excludes `UnderworldContact`, although the
   system-summary parser retains it. This is reproducible by tracing the public
   Shaw Holdings dump through the inspected code. No UI session was run.
3. **Two Spansh schema commits fall inside the window.** They add station
   popularity and bump the package to 3.7.0; they do not add Law and Disorder
   enums. The documentation server still served 3.5.0, and the live station
   searchable-field list did not expose the popularity fields during observation.
   A source commit called a release is not proof of deployment.
4. **No in-window commits were returned for the inspected Ardent API, collector,
   or website default branches.** Live API version 6.4.1 and sampled market,
   name-search, and material-trader payloads still match SrvSurvey's consumers.
   This does not rule out deployment, configuration, database, or filtering
   changes without public commits.
5. **No inspected provider contract establishes commander-specific bounty debt,
   unconfirmed bounties, crime tiers, notoriety, or payoff calculations.** Neither
   an ordinary market quote nor a nearby contact listing establishes what a
   particular commander can legally sell or pay off.

Evidence and exact sources follow; the source inventory also records negative
searches and scope limits.

Parent follow-up: the [EDCD audit](law-and-disorder-edcd-2026-12-10.md) found an
explicit EDDI resource mapping from `UnderworldContact` to Record Cleaner. The
release branch subsequently added that presentation mapping, Copperhead reference
data, and regression coverage. The baseline trace below remains a record of the
pre-fix source inspection; its display finding is now addressed. Provider tokens,
legality rules and the unresolved backend questions remain distinct.

## Window attribution and deployment status

| Evidence | Date or observation | Classification |
| --- | --- | --- |
| Frontier's official Steam announcement, author `PhilW_Frontier`, says the update is available; it describes criminal security, expanded bounty rules, and Copperhead | Published **2026-12-09T14:22:40Z**, inside the window | First-party game release statement, not an API specification. [Announcement](https://steamcommunity.com/games/elitedangerous/announcements/detail/676265139769446349), [publication metadata and content](https://api.steampowered.com/ISteamNews/GetNewsForApp/v2/?appid=359320&count=3&maxlength=0&format=json&feeds=steam_community_announcements) |
| Spansh schema commit `eae28c688524ca6de06d060a4d7cbe7375dd6961` | Author and committer **2026-12-10T09:19:17Z**, inside | Source change: station visit counters, `trending_24h`, `StationPopularity`, and the popularity-dump description. [Diff](https://github.com/spansh/elite_dangerous_schemas/commit/eae28c688524ca6de06d060a4d7cbe7375dd6961) |
| Spansh schema commit `a45b12f7d5875f2ce4886b4e84c9798a1fccd4d9` | Author and committer **2026-12-10T09:19:41Z**, inside | Changes only `package.json`, 3.6.0 → 3.7.0. [Diff](https://github.com/spansh/elite_dangerous_schemas/commit/a45b12f7d5875f2ce4886b4e84c9798a1fccd4d9) |
| Spansh 3.6.0 commits `5c22da2986928308d55569a4ad84b19c9a99b2e5` and `676eb63d0160cd55e4a5b76a6f9fdf35380c891f` | **2026-12-08T02:52:35Z** and **02:53:25Z**, before the window | Document `/stations?markets=1`; not an in-window change. [History](https://github.com/spansh/elite_dangerous_schemas/commits/main) |
| Spansh 3.4.0 documentation/Anaconda Mk II addition, `71188f4fc93a2cdc931ae66d0c8d44dbdc61b755` | **2026-12-07T19:41:34Z**, before | Documents lookups and planner requests/results. Do not report this as new in these 48 hours. [Commit](https://github.com/spansh/elite_dangerous_schemas/commit/71188f4fc93a2cdc931ae66d0c8d44dbdc61b755) |
| Served Spansh frontend reports `0.1.933+7d2cef2f`; its application JS has `Last-Modified: Wed, 09 Dec 2026 01:03:08 GMT` | Observed **13:57:54Z**, JS inspected **14:01:45Z** | Current served asset; its HTTP timestamp is inside the window, but is not a verified backend deployment timestamp or an independently dated commit. [Site](https://spansh.co.uk/), [application JS](https://spansh.co.uk/assets/elite-dangerous-gui-d40ba8fff36c1f579da20271a22d2d10.js) |
| Served Spansh documentation and model report **3.5.0** | Observed **13:57:56Z**, **14:00:28Z–14:00:29Z**; `Last-Modified: Tue, 08 Dec 2026 02:13:40 GMT`, before the window | Live documentation differs from newer repository source. [Docs](https://docs.spansh.co.uk/), [API JSON](https://docs.spansh.co.uk/api.openapi.json), [model JSON](https://docs.spansh.co.uk/model.openapi.json) |
| Ardent API default-branch head `8531e4cea1043c02465adc2430d980035ed8d43c` | Author **2026-07-13T12:27:31Z**, committer **12:32:36Z**, before | Dependency update. Live `/v2/version` reports 6.4.1, not a commit SHA. [History](https://github.com/iaincollins/ardent-api/commits/main), [live version](https://api.ardent-insight.com/v2/version) |
| Ardent collector head `3f9a12dfb99aa1580e54b0ed1b76211b9e33dae3` | **2026-09-06T23:41:28Z**, before | Restores commodity statistics; not a Law and Disorder change. [History](https://github.com/iaincollins/ardent-collector/commits/main) |
| Ardent website head `f8bf28180a466e3605098bde537ea7685572be6e` | **2026-10-22T20:04:19Z**, before | Map-scale fix. [History](https://github.com/iaincollins/ardent-www/commits/main) |
| Author's Ardent OpenAPI gist, revision `9aa967ba2dc71812abb47fa4d0f9e1d567aaba61` | Created/committed **2026-03-03T12:51:50Z**, updated **12:51:51Z**, before | Explicitly a **draft**, OpenAPI 3.0.0, API description version 2.0.0. Not the deployed software version. [Gist](https://gist.github.com/iaincollins/a6b0df68e01fa1a8c7a142e46f48c27f), [metadata](https://api.github.com/gists/a6b0df68e01fa1a8c7a142e46f48c27f) |

The bounded [Spansh commit query](https://github.com/spansh/elite_dangerous_schemas/commits/main?since=2026-12-08T13%3A54%3A54Z&until=2026-12-10T13%3A54%3A54Z)
returned exactly the two December 10 commits above. Equivalent
[Ardent API](https://github.com/iaincollins/ardent-api/commits/main?since=2026-12-08T13%3A54%3A54Z&until=2026-12-10T13%3A54%3A54Z),
[collector](https://github.com/iaincollins/ardent-collector/commits/main?since=2026-12-08T13%3A54%3A54Z&until=2026-12-10T13%3A54%3A54Z),
and [website](https://github.com/iaincollins/ardent-www/commits/main?since=2026-12-08T13%3A54%3A54Z&until=2026-12-10T13%3A54%3A54Z)
queries returned empty arrays. These cover those branches' reported commit
history, not all branches, private repositories, or deployments.

## Spansh: deployed taxonomy and examples

### Criminal security is already queryable

At **13:58:54Z**, [security field values](https://spansh.co.uk/api/systems/field_values/security)
returned the four existing values `Anarchy`, `High`, `Low`, `Medium`, plus:

| Exact wire value | Observed taxonomy count |
| --- | ---: |
| `$GALAXY_MAP_SECURITY_high_criminal;` | 89 |
| `$GALAXY_MAP_SECURITY_medium_criminal;` | 130 |
| `$GALAXY_MAP_SECURITY_low_criminal;` | 546 |

These are literal localization tokens, not the English labels in Frontier's
game announcement. The same observation's
[government taxonomy](https://spansh.co.uk/api/systems/field_values/government)
still includes `Anarchy` and does not include `Criminal`. Do not replace provider
filter values with game-facing wording. Frontier describes a renamed criminal
government, differentiated criminal security levels, and different enforcement;
that does not establish third-party wire names. [Official game notes](https://steamcommunity.com/games/elitedangerous/announcements/detail/676265139769446349).

A public **POST** to [systems/search](https://spansh.co.uk/api/systems/search) at
**14:01:28Z** used this complete request:

```json
{"filters":{"security":{"value":"$GALAXY_MAP_SECURITY_high_criminal;"}},"reference_system":"Sol","size":1,"page":0,"sort":[{"distance":{"direction":"asc"}}]}
```

It returned `count: 89`; the first result was **Xihe**, ID64 `1183364125402`,
`government: "Anarchy"`, the exact high-criminal security token, and
`updated_at: "2026-12-10T12:19:20Z"`. Public
[recall](https://spansh.co.uk/api/systems/search/recall/31D5A33E-F4A2-11F1-8140-EC06F1BDBBA3)
reference: `31D5A33E-F4A2-11F1-8140-EC06F1BDBBA3` (returned by the query;
not separately fetched and may expire).

The [Xihe dump](https://spansh.co.uk/api/dump/1183364125402), observed
**14:02:16Z**, independently returned the same token under `system.security`
and the same system observation time under `system.date`.
[Psi Capricorni's dump](https://spansh.co.uk/api/dump/525873432939), at the same
observation time, returned the medium-criminal token and `government: "Anarchy"`.
Its `system.date` was `2026-12-09T21:20:00Z`.

**Dating limit:** those embedded observation times are within the audit window.
They demonstrate recent database records, not when the API first started
accepting these values. There was no pre-window response capture for comparison.

### Underworld service is present in actual stations

At **13:58:57Z**, the live
[station-service taxonomy](https://spansh.co.uk/api/stations/field_values/services)
contained `UnderworldContact`, alongside existing values such as `Black Market`
and `Interstellar Factors Contact`.

A public **POST** to [stations/search](https://spansh.co.uk/api/stations/search)
at **14:01:30Z** used:

```json
{"filters":{"services":[{"name":{"value":["UnderworldContact"]}}]},"reference_system":"Sol","size":1,"page":0,"sort":[{"distance":{"direction":"asc"}}]}
```

It returned `count: 334`; the nearest result was **Shaw Holdings**, market ID
`3223935744`, in **Psi Capricorni**, system ID64 `525873432939`. Its `services`
contained `{"name":"UnderworldContact"}`, and `updated_at` was
`2026-12-09T18:17:52Z`. Returned public
[recall](https://spansh.co.uk/api/stations/search/recall/32A07AA0-F4A2-11F1-8470-F8D0D78D33F2)
reference: `32A07AA0-F4A2-11F1-8470-F8D0D78D33F2` (not separately fetched).

The **dump** representation instead contains service **strings**. The Psi
Capricorni dump lists `UnderworldContact` for Shaw Holdings; the Xihe dump lists
it for Zhen Dock (`3224133120`) and Langford Survey (`3513585152`). The
[station endpoint](https://spansh.co.uk/api/station/3223935744), observed
**14:03:06Z**, uses the search-style service objects. Preserve the endpoint's
representation rather than imposing one shape on all three APIs.

Frontier names a Record Cleaner contact in sufficiently criminal systems.
The token's relation to that named contact is plausible, but the inspected
Spansh documentation does **not explicitly establish the mapping**. Do not
silently equate it with Interstellar Factors or Black Market. Availability of a
service also does not prove a commander's eligibility or payoff price.

### Schemas lag live values; Copperhead support is unproven

Both the served 3.5.0 model and the repository model pinned at
`a45b12f7d5875f2ce4886b4e84c9798a1fccd4d9` restrict `Security` to the old four
values, omit `UnderworldContact` from `Service`, and omit Copperhead from `Ship`.
Thus strict validation against those enums would reject the observed criminal
security/service data. SrvSurvey does not perform that validation in these
clients. [Served model](https://docs.spansh.co.uk/model.openapi.json),
[pinned source model](https://github.com/spansh/elite_dangerous_schemas/blob/a45b12f7d5875f2ce4886b4e84c9798a1fccd4d9/model.openapi.json).

The live [station ship taxonomy](https://spansh.co.uk/api/stations/field_values/ships),
observed **13:58:55Z**, includes Anaconda Mk II but not Copperhead. This is a
station-offer catalogue observation: it does not demonstrate whether a planner
accepts a Copperhead SLEF build. No planner job or ship build was submitted.

The current served frontend still submits generic routes through
`/api/generic/route` and reads `/api/results/{job}`. Its form request helper
still uses POST form encoding. The served API documentation now describes
planner endpoints, unlike the older October research snapshot in this checkout.
This documentation expansion predates the audit window. Neither the inspected
app bundle nor provider schemas establishes a bounty-aware or criminal-safe
routing contract. [Served application JS](https://spansh.co.uk/assets/elite-dangerous-gui-d40ba8fff36c1f579da20271a22d2d10.js),
[served API definition](https://docs.spansh.co.uk/api.openapi.json).

The in-window popularity change adds `visits_6h`, `visits_12h`, `visits_24h`,
`visits_7d`, `visits_30d`, `visits_all_time`, and `trending_24h`. Those fields were
absent from the observed live
[station searchable fields](https://spansh.co.uk/api/stations/searchable_fields).
No popularity dump was downloaded. The source change and 3.7.0 package bump
remain distinct from demonstrated live deployment.

## Ardent Industry / Ardent Insight

The maintained API repository points to **Ardent Insight**, and documents
`https://api.ardent-insight.com/v2`. SrvSurvey already uses that origin. The
README documents anonymous access and existing trade/contact routes; it also
warns that filtering, retention, and response content can evolve. No migration
to a new version or a Law and Disorder contract was found in the inspected
window. The old `ardent-industry.com` hostname still appears in a few README
examples; that alone does not require changing SrvSurvey's current origin.
[Pinned README](https://github.com/iaincollins/ardent-api/blob/8531e4cea1043c02465adc2430d980035ed8d43c/README.md).

### Current public examples

All requests below returned HTTP 200. Observations describe payloads at the
specified time, not guaranteed future contents.

| Request | Observation | Relevant result |
| --- | --- | --- |
| [Version](https://api.ardent-insight.com/v2/version) | **13:58:56Z** | `{"version":"6.4.1"}`. Does not identify a deployed Git commit. |
| [Sol name suggestions](https://api.ardent-insight.com/v2/search/system/name/Sol) | **14:02:17Z** | Array, five results; includes `systemName: "Sol"`, `systemAddress: 10477373803`. |
| [Sol system](https://api.ardent-insight.com/v2/system/name/Sol), [Riedquat system](https://api.ardent-insight.com/v2/system/name/Riedquat) | **13:59:47Z** | System identity, coordinates, sector, and update time; no security classification or bounty information. |
| [Sol gold market](https://api.ardent-insight.com/v2/system/name/Sol/commodity/name/gold?maxDaysAgo=2) | **13:59:48Z** | Array, 12 rows; expected camel-case commodity, market/station, price, stock/demand, pad, coordinate, and timestamp fields. |
| [Nearest material traders](https://api.ardent-insight.com/v2/system/name/Sol/nearest/material-trader?minLandingPadSize=3) | **14:00:29Z** | Array, 20 rows; includes Patterson Enterprise/Sirius, `marketId: 128136952`, `maxLandingPadSize: 3`, integer service flags, and rounded `distance: 9`. |
| [Nearest Interstellar Factors](https://api.ardent-insight.com/v2/system/name/Sol/nearest/interstellar-factors?minLandingPadSize=3) | **13:59:49Z** | Array, 20 rows; existing `interstellarFactors` flag and standard station fields. This route is available upstream but is not SrvSurvey's material-trader route. |
| [Psi Capricorni stations](https://api.ardent-insight.com/v2/system/name/Psi%20Capricorni/stations) | **14:02:17Z** | Array, 31 rows. Shaw Holdings has `government: "Anarchy"`, standard service flags, and `updatedAt: "2026-12-09T18:13:47.081Z"`; no underworld-service flag. |

The inspected API source's `/nearest/:serviceType` allowlist contains the
existing named services, but no underworld/record-cleaner entry. The collector
stores a fixed set of station-service columns, deriving `interstellarFactors`
from the journal service token `facilitator`; it has no underworld column or
assignment in these files. This is an **upstream capability limit**, not a
failure of a route SrvSurvey currently requests. [API handler](https://github.com/iaincollins/ardent-api/blob/8531e4cea1043c02465adc2430d980035ed8d43c/router/api/systems.js),
[collector station schema](https://github.com/iaincollins/ardent-collector/blob/3f9a12dfb99aa1580e54b0ed1b76211b9e33dae3/lib/db/stations-db.js),
[collector station ingestion](https://github.com/iaincollins/ardent-collector/blob/3f9a12dfb99aa1580e54b0ed1b76211b9e33dae3/lib/event-handlers/journal-event/docked-event.js).

The author's OpenAPI gist must not be treated as a deployed schema. For example,
it describes `/version` as a JSON string, whereas both the inspected handler and
live response return an object with a `version` property. Its version 2.0.0 also
differs from deployed software 6.4.1. [Draft](https://gist.github.com/iaincollins/a6b0df68e01fa1a8c7a142e46f48c27f),
[actual handler](https://github.com/iaincollins/ardent-api/blob/8531e4cea1043c02465adc2430d980035ed8d43c/router/index.js).

Neither sampled Ardent trade rows nor Spansh's sampled `market` rows/marketplace
filter catalogue establish a separate stolen/illegal-goods valuation or
criminal-commodity-market query. That is a limitation of this audit's evidence,
not a claim that such gameplay or another upstream interface does not exist.
[Ardent commodity handlers](https://github.com/iaincollins/ardent-api/blob/8531e4cea1043c02465adc2430d980035ed8d43c/router/api/systems/commodity.js),
[Spansh station record](https://spansh.co.uk/api/station/3223935744),
[Spansh marketplace fields](https://spansh.co.uk/api/stations/searchable_fields).

## Trace to SrvSurvey RC77.33

All code references below describe the inspected local revision, not a modified
implementation. “Compatible” means the inspected contract shape is accepted;
no test or full live workflow was executed.

| Consumer | Assessment and consequence |
| --- | --- |
| [ArdentApi.cs:9](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/ArdentApi.cs#L9), [origin at line 63](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/ArdentApi.cs#L63) | **Already compatible:** centralized v2 origin and existing commodity/name/material-trader route shapes match inspected source/docs. Bounded JSON reads, request concurrency control, and selected-property consumers accommodate additive fields. |
| [ArdentSystemNameSuggestionClient.cs:40](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/ArdentSystemNameSuggestionClient.cs#L40) | **Already compatible:** reads the observed array's `systemName` and integer `systemAddress`; unrelated metadata is ignored. |
| [MiningSearchClient.cs:1079](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/MiningSearchClient.cs#L1079), [trader parser at line 1738](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/MiningSearchClient.cs#L1738), [ColonizationMarketSearchClient.cs:195](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Colonization/ColonizationMarketSearchClient.cs#L195) | **Already compatible for sampled shapes:** buying uses `buyPrice`/`stock`, selling uses `sellPrice`/`demand`; timestamps, market IDs, pads, and coordinates still exist. These paths do not use government/security enums or model criminal trade legality. |
| [MiningSearchClient.cs:1577](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/MiningSearchClient.cs#L1577), [result parser at line 1648](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/MiningSearchClient.cs#L1648) | **Already tolerant:** security/government are strings. The security filter is sent exactly as supplied, matching the successful raw-token request above. No current runtime enum rejection was found. **Capability/semantic limit:** friendly labels require explicit mapping back to wire values. `High` and the high-criminal token are distinct values; there is no demonstrated requirement that one filter should include both. |
| [PowerplayAcquireSearch.cs:35](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/PowerplayAcquireSearch.cs#L35), [MiningSearchViewModel.cs:2255](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Desktop/ViewModels/MiningSearchViewModel.cs#L2255) | Exact, case-insensitive security/government comparisons preserve raw-token semantics for forced/reference targets. Do not normalize only the displayed result while leaving query and local-filter values inconsistent. A current UI control offering criminal labels was not established by this inspection. |
| [SystemSummaryClient.cs:666](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Navigation/SystemSummaryClient.cs#L666) → [StationInfoViewModel.cs:12](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Desktop/ViewModels/StationInfoViewModel.cs#L12), [selection at line 481](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Desktop/ViewModels/StationInfoViewModel.cs#L481) | **Confirmed display gap:** dump services are retained as strings, including `UnderworldContact`, but the overlay intersects them with `InterestingServices`, which omits this token. Public Shaw Holdings/Zhen Dock data therefore cannot produce that service in the selected overlay list. Mapping to the user-facing Record Cleaner term still requires authoritative evidence. |
| [SpanshApi.cs:9](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/SpanshApi.cs#L9), [SystemBodyDataClient.cs:95](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Exploration/SystemBodyDataClient.cs#L95), [SpanshBoxelClient.cs](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/SpanshBoxelClient.cs), [NearestSystemsClient.Landmarks.cs](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Search/NearestSystemsClient.Landmarks.cs) | Searches/dumps still use their existing endpoints and selected-property parsing. New security/service/popularity properties do not introduce a required enum there. No Law and Disorder body/landmark/boxel contract change was found in the inspected sources; these flows were not exercised live. |
| [SpanshPlannerClient.cs:51](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Routes/SpanshPlannerClient.cs#L51), [SpanshRouteClient.cs:201](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Routes/SpanshRouteClient.cs#L201) | **Source-level continuity:** form submission, job polling, and existing route families remain represented by the served frontend/docs. The importer accepts `system_jumps`, `jumps`, or the relevant result arrays. Route-result contents were not revalidated by creating jobs. |
| [SpanshShipBuild.cs:33](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/src/SrvSurvey.Core/Routes/SpanshShipBuild.cs#L33) | Does not require a known hull name: jump inputs derive from SLEF mass/fuel, fitted FSD, engineering, and booster data. Thus Copperhead's absence from Spansh's ship enum does **not** itself prove local route failure. Correct new hull/module reference data and backend acceptance remain for the parent's separate EDCD audit and an authorized later validation. |
| [spansh-planner-search-contract.md](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/docs/research/spansh-planner-search-contract.md), [colonization-shopping-market-search.md](https://github.com/Fenris159/SrvSurvey/blob/2a12de81de7826e3f22b2c91a3e191cfbf8936cd/docs/research/colonization-shopping-market-search.md) | **Documentation drift, not a newly proved regression:** these are October snapshots. The former's statement that OpenAPI describes only the core GETs no longer describes the served 3.5.0 API docs. Preserve the old snapshot's date; use current sources for release claims. |

Suggested parent follow-up is narrow: decide whether to surface the retained
underworld service, verify its label, and keep provider tokens distinct from
game-facing security/government labels. Any later verification should protect
observable string retention, exact filter values, and the selected station's
service display. This report adds no tests and makes no implementation decision.

## Source inventory and reproducibility

### Official source repositories and documentary sources

The citations above cover the specific pinned files inspected. Additional
inventory/discovery surfaces inspected were:

- [Spansh schema repository tree](https://github.com/spansh/elite_dangerous_schemas/tree/main),
  [pinned README/version history](https://github.com/spansh/elite_dangerous_schemas/blob/a45b12f7d5875f2ce4886b4e84c9798a1fccd4d9/README.md),
  [pinned API template](https://github.com/spansh/elite_dangerous_schemas/blob/a45b12f7d5875f2ce4886b4e84c9798a1fccd4d9/api.openapi.json).
  The template's `info.version` is `0.0.1`; the served generated document reports
  3.5.0. Do not conflate template, package, frontend, and deployment versions.
- [Spansh published GitHub releases](https://github.com/spansh/elite_dangerous_schemas/releases):
  the returned latest published release was **3.2.0**, published
  `2026-10-26T03:50:09Z`; a 3.7.0 commit is not a GitHub Release record.
- [Spansh public issue tracker](https://github.com/spansh/elite-dangerous-issues/issues):
  inspected open-issue listing showed no Law and Disorder contract announcement;
  the most recent listed issue was dated October 24. This is not a complete
  historical search of closed issues, comments, or private channels.
- [Ardent API repository](https://github.com/iaincollins/ardent-api),
  [API router tree](https://github.com/iaincollins/ardent-api/tree/8531e4cea1043c02465adc2430d980035ed8d43c/router/api),
  [router registration/version handler](https://github.com/iaincollins/ardent-api/blob/8531e4cea1043c02465adc2430d980035ed8d43c/router/index.js),
  [system lookup](https://github.com/iaincollins/ardent-api/blob/8531e4cea1043c02465adc2430d980035ed8d43c/lib/utils/get-system.js),
  [search handlers](https://github.com/iaincollins/ardent-api/blob/8531e4cea1043c02465adc2430d980035ed8d43c/router/api/search.js),
  [galaxy commodity handlers](https://github.com/iaincollins/ardent-api/blob/8531e4cea1043c02465adc2430d980035ed8d43c/router/api/commodities.js),
  [limits/sort constants](https://github.com/iaincollins/ardent-api/blob/8531e4cea1043c02465adc2430d980035ed8d43c/lib/consts.js).
  [Published releases](https://github.com/iaincollins/ardent-api/releases) returned
  an empty array. No dedicated new-feature changelog was found in the inspected
  root; README and commit history were the available primary evidence.
- [Ardent collector](https://github.com/iaincollins/ardent-collector/commits/main),
  [collector event-handler inventory](https://github.com/iaincollins/ardent-collector/tree/3f9a12dfb99aa1580e54b0ed1b76211b9e33dae3/lib/event-handlers/journal-event),
  [Ardent website](https://github.com/iaincollins/ardent-www/commits/main),
  [live homepage](https://ardent-insight.com/), and
  [author's gist index](https://gist.github.com/iaincollins).
  Ardent's related authentication repository is linked by its README but was
  not audited: these SrvSurvey integrations use public anonymous routes.

### Observed document and payload identities

SHA-256 values identify the exact response bytes observed here. Dynamic API
counts, timestamps, object-key order, and response hashes can change without a
contract change. Only compact facts and examples are retained in this report;
no full external captures were written into the repository.

| Source | Observed at on December 10 | Bytes | SHA-256 |
| --- | --- | ---: | --- |
| [Spansh homepage](https://spansh.co.uk/) | 13:57:54Z | 3,811 | `8d2cbdbba3e5c170146a4534e92a91d9975d792f916df9b7148b508c342415cf` |
| [Served application JS](https://spansh.co.uk/assets/elite-dangerous-gui-d40ba8fff36c1f579da20271a22d2d10.js) | 14:01:45Z | 1,268,665 | `b606f1f52ee54ed7e2411c3c2da0433360bafdcc6a72b467e65d36e4e4a8b6dd` |
| [Spansh docs HTML](https://docs.spansh.co.uk/) | 13:57:56Z | 352,648 | `acc84f9501e75514dd71c2f104a96752605d3f92455144e39d3847ae6ae4373a` |
| [Served API JSON](https://docs.spansh.co.uk/api.openapi.json) | 14:00:28Z | 72,623 | `8d074186cde5e4f5d5be0a1f51a9890f21fef5c56902b7346599ba60b14b0c60` |
| [Served model JSON](https://docs.spansh.co.uk/model.openapi.json) | 14:00:29Z | 160,232 | `013dba6e3facefac0a07582448db25b8be7cece716549b5ee846bfd1a3a2020c` |
| [Security taxonomy](https://spansh.co.uk/api/systems/field_values/security) | 13:58:54Z | 357 | `96544e468fa6e517a8d394e2b6f9af37a31c628973fc719eedbbb5c965961123` |
| [Government taxonomy](https://spansh.co.uk/api/systems/field_values/government) | 13:58:54Z | 403 | `56df5c0f9248652addbc4c8ce8afeb61a99f875b6611d3c136a8a7001539113d` |
| [Service taxonomy](https://spansh.co.uk/api/stations/field_values/services) | 13:58:57Z | 750 | `0774aaaa6ff028cf49780673ca6633a9b5187886107db2bd1f4f33d0bd99e9ec` |
| [Ship taxonomy](https://spansh.co.uk/api/stations/field_values/ships) | 13:58:55Z | 913 | `01c7c0905fb0359b65aeeca4fc079dc9b74d2997a1062a5b6ba520a66cf1c943` |
| [System searchable fields](https://spansh.co.uk/api/systems/searchable_fields) | 13:58:23Z | 4,067 | `7590f2238ce886196317f488e9fb75dc7998209a0508ba209271de343a56680a` |
| [Station searchable fields](https://spansh.co.uk/api/stations/searchable_fields) | 14:00:29Z | 4,092 | `ed03b6492cbd75b5141ec4e57defcf3e01cb295a92d9363d9ee53379c41da7e9` |
| [Xihe dump](https://spansh.co.uk/api/dump/1183364125402) | 14:02:16Z | 506,845 | `0bf457a51f5b10a324aabc2638dd6c3ce5cc0daf92bb7dbe4ac59aaf8864a8d1` |
| [Psi Capricorni dump](https://spansh.co.uk/api/dump/525873432939) | 14:02:16Z | 756,657 | `a2bd04980daabe231180313ff6639abc0caffcaea13a6b755c8985456c38d281` |
| [Shaw Holdings station](https://spansh.co.uk/api/station/3223935744) | 14:03:06Z | 75,603 | `bd5f48088a45cce09ef64349e34fbb3f1a08302152c5d4deae9bf5efe08b9427` |
| [Ardent version](https://api.ardent-insight.com/v2/version) | 13:58:56Z | 19 | `48c2514c1f34db87da7dae8d0f8cde9403375792a5bc187c15ba3d6da6062970` |

The system and station search responses above had SHA-256
`84c83135d601bee1ec4a4b57a552710df9ffd9793a8b15f0009a8173daeb08b8`
and `694f1d35bd28d9a59e2929d06f7a9e346ccbf7aaa56e1623d5dcdb6dbd0da105`,
respectively. Their full request bodies, IDs, observation times, and returned
record timestamps are recorded above.

Other public requests inspected were
[Riedquat name lookup](https://spansh.co.uk/api/search/systems?q=Riedquat)
and [Riedquat system](https://spansh.co.uk/api/system/3657399571170), observed
13:59:49Z and 14:00:28Z; the latter returned ordinary `security: "Medium"`.
All Ardent example request URLs and observation times are inventoried in the
earlier table. `/api` on the Ardent website returned 404; it was a documentation
discovery attempt, not an API-route compatibility test. A guessed Frontier
website article URL and browser-tool rendering of the gist raw/revisions pages
were unavailable; the report uses the official Steam feed and GitHub gist
metadata instead. SteamDB and search-engine results were discovery aids only,
not authority for the game/API conclusions.

## Limits and unresolved questions

- Live reads were made **after** the requested end time. There is no archived
  before/after pair proving the first deployment time of the criminal tokens or
  underworld service. Provider-record timestamps inside the window do not supply
  that proof.
- No evidence was found in the inspected public sources of an in-window Ardent
  breaking route change or a newly documented Spansh/Ardent bounty API. **Lack of
  a public changelog or matching commit does not prove an API did not change.**
- Backend deployment SHAs, private announcements/Discord discussions, all
  branches/forks, closed issue histories, and the live services' internal
  configurations were not audited. GitHub release listings can lag commits.
- Spansh's newer source schema and older served docs disagree with parts of its
  live data. Do not treat either enum list as a complete runtime allowlist.
- A service token is not proof of legality rules, fee, bounty eligibility, or
  commander-specific availability. Spansh's inspected docs did not establish
  the localized name; the parent's subsequent EDDI resource check establishes
  `UnderworldContact` → Record Cleaner for presentation, as recorded above.
- No submitted route, private SLEF, game session, bounty transaction, criminal
  market sale, or actual Copperhead loadout was tested. Ship catalogue absence
  cannot distinguish early-access availability, missing reports, stale schema,
  and genuine planner incompatibility.
- This audit does not re-audit EDCD or journal-schema repositories. The parent
  owns that work, new ship/module reference-data validation, and any production
  changes or release decision.
