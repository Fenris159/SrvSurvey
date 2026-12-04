# EDDN session integration rewrite

## Goal

Keep Avalonia's EDDN behavior aligned with the accepted legacy design without
allowing uploader identity or mutable journal state to cross Commander
sessions. The integration must remain safe across Commander changes, multiple
SrvSurvey processes, multiple Elite clients, network failures, and application
restarts.

## Lifetime model

- `MainWindowViewModel` owns one application-lifetime `EddnPublisher`. It owns
  consent, runtime suspension, transport, the exclusive outbox lease, ordered
  persistence, and durable retry delivery.
- `EddnPublisher` creates one `EddnSessionPublisher` for the current journal
  session. The session tracks per-journal `gameversion`, `gamebuild`, and
  expansion flags from `Fileheader` and `LoadGame` events (`Fileheader`
  version/build takes precedence over `LoadGame` fallback), snapshots an
  immutable Commander/version header for every queued message, signal batch,
  and companion read, and owns location, crew, signal-batch, companion-read,
  and deduplication state. A journal series switch or non-continuation
  `Fileheader` resets version, build, and expansion flags and cancels
  unfinished companion reads so an earlier or replayed journal cannot leak
  metadata into a newer session. Any flushed tail record emitted on a journal
  switch is routed to its originating session before replacement (or dropped if
  origin cannot be verified).
- The session identity includes the journal series, Commander name, and
  Frontier ID. A change (including Commander account switches in
  `EddnCommanderPublisher`) retires/disposes the old session before processing
  the new session. A mismatched `LoadGame` stops the captured session safely.
- Disposing a session cancels its companion reads. Already queued messages
  remain owned by the application publisher and retain their captured header.
- No queued message consults the current Commander or journal session during
  delivery.

## Consent and user interface

- EDDN sharing defaults off and is configured from a dedicated **Configure
  EDDN Sharing** button in Settings immediately above the Inara section.
- The modal window provides the single opt-in checkbox and explains the
  journal and companion data sent, Commander uploader identifier and EDDN
  obfuscation, lack of an EDDN account or API key, local durable retry queue,
  deletion on opt-out, global scope, multi-client pause, and duplicate-upload
  risk.
- The warning says: **Enable EDDN uploads in only one application at a
  time—for example, SrvSurvey or EDMC—to avoid duplicate submissions.**
- A cancelled window does not change consent. Disabling sharing cancels active
  delivery and deletes pending uploads.

## EDDN policy

- Uploads use EDDN's live upload endpoint.
- Every upload uses a production schema reference. This is an internal release
  policy, not a persisted setting or user choice.
- Existing persisted environment/test-mode settings are removed when network
  privacy settings are next saved. Existing durable messages are normalized to
  remove any legacy `/test` suffix before delivery.
- Companion files are revalidated against the triggering journal event and
  session generation immediately before enqueueing.

## Delivery and batching

- Each immutable payload, including its captured session header, is durable
  before enqueue succeeds.
- Persistence uses one atomic record per message rather than rewriting the
  complete backlog for each journal event. The previous array store is migrated
  on first ownership.
- New messages receive their first attempt in creation order. A retryable
  failure uses per-message bounded exponential backoff and cannot block other
  due messages.
- Invalid durable entries are quarantined individually without preventing valid
  entries from loading or sending.
- `FSSSignalDiscovered` batches capture system, expansion flags, header, and
  safety generation with the first signal. A later jump flushes the batch with
  that captured origin context.
- Journal processing does not hold a session lock across disk or network I/O.

## Shared data quality

- Newly captured EDDN, EDSM, EDAstro, Inara and VoxStellar publications identify
  the full release version, including its RC suffix. Retained EDDN messages keep
  their original captured headers.
- Source-record receipts remain authoritative for replay and personal
  transactions. EDDN additionally stores a bounded content fingerprint beside
  the source identity. EDSM applies content suppression only to galaxy and
  travel observations; EDAstro collapses duplicate pending organic/Codex observations,
  preserving distinct docking and carrier-operation records. VoxStellar applies
  it to its existing observational feed. Inara's personal commands retain
  source-based identity.
- Accepted-content receipts are committed only when the provider acknowledges
  the data. Rejections and policy discards retire source records without blocking
  a later valid submission from new evidence. EDSM per-event 5xx processing
  failures do not count as accepted content; its top-level 5xx accepted-for-later
  response retains its separate meaning. EDAstro's aggregate 200 response proves
  only that at least one item was accepted, so its completed batches retain
  source receipts without claiming individual content acceptance.
- Fingerprints canonicalize object-key order while retaining arrays, values and
  event timestamps. A new timestamp, commander, game context or changed payload
  remains a distinct observation. No freshness cutoff is added for Stealth Mode.
- EDSM's own discard list remains authoritative. Its transient system/station
  metadata is added only when it agrees with the event, and a newly identified
  system never inherits the previous system's coordinates.
- `journal/1` events strip all schema-disallowed top-level and recursive
  personal-data keys and add only schema-allowed augmentations (`StarSystem`
  and `StarPos` when missing). `Docked` never adds `Body` or `BodyType`.
- `horizons` and `odyssey` flags are omitted whenever unknown (such as
  mid-session startup before `LoadGame`), `odyssey` is omitted on Legacy 3.x
  clients, and contradictory `horizons: false` with `odyssey: true`
  combinations are never emitted.
- Beta and alpha clients (matching `"beta"`/`"alpha"` or Frontier's known
  unlabeled beta builds, excluding the live-reused `4.4.0.0` `r330116/r0`) are
  suppressed at both session ingestion and transport layers.
- Non-Sol `[0, 0, 0]` `StarPos` coordinates and non-finite coordinates are
  rejected; invalid timestamps are rejected and valid timestamps normalize to
  UTC `Z`; `UInt64.MaxValue` no-market sentinels are handled without overflow
  (permitted on journal events, rejected on persistent-market companion
  schemas); `Shipyard` accepts both `PriceList` and `Pricelist` and both
  `Shipyard` and `Outfitting` rely exclusively on `LoadGame` session flags;
  `Commodity` skips `"drones"`, deduplicates canonical names, and validates
  brackets; `Outfitting` normalizes `*_Armour_*` and sorts `outfitting/3`
  deterministically; `NavRoute` rejects malformed routes while collapsing
  consecutive duplicate hops; timely station deduplication expires after 55
  minutes.
- EDDN does not publish temporary Operations stations with MarketIDs
  127000000 through 127999999. Their events still update local context before
  publication is considered. Personal journal APIs retain their own event rules.
- `LeaveBody` clears EDDN's tracked body. A verified Status body name can be
  supplied without an unverified body ID; explicit journal identity remains
  authoritative. A Status name must agree with current tracked-body evidence or
  match the event time after entering the current system. Cached Status from
  before a jump cannot supply a fallback name in the destination system.
- `ScanOrganic` uses `scanorganic/1` for `Log` and `Sample`, renaming `Body` to
  `BodyID` and including coordinates only with matching body context and an
  equal Status/event timestamp. Delayed observations keep their optional
  coordinates absent instead of borrowing a later sample's location. `Analyse`
  is excluded by that schema; the other providers retain their accepted journal
  formats and event policies.
- Complete outfitting catalogs use `outfitting/3`, including `id`, `Name`,
  `BuyPrice` and `BuyMercCoinsPrice` (zero when absent). Legacy name-only catalogs
  retain the supported version 2 format rather than inventing IDs or prices.
- There is no FCMaterials CAPI ingestion. The existing live journal/companion
  feed remains enabled under its own schema. Observed prices, names, population
  and physical values are not changed to match a validator's reference sample.

## Verification

- Regressions cover Commander A-to-B isolation, mismatched `LoadGame`, stale
  companion-read cancellation, captured signal-batch location, retry fairness,
  fixed production schemas, legacy queue migration, corruption isolation, consent
  deletion, exclusive ownership, and the dedicated disclosure window.
- Core and Desktop tests, formatting, Windows/Linux builds, and the reopened PR
  checks must pass before the branch is handed off for review.
