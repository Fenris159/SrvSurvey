# EDDN synchronization

SrvSurvey Avalonia can publish supported live Elite Dangerous data to the
Elite Dangerous Data Network (EDDN). This feature is disabled by default and is
independent of Spansh, Inara, Raven Colonial, Canonn, and every local journal
consumer.

## Consent and identity

Open **Configure EDDN Sharing** under Settings > Privacy to review the
disclosure and opt in. The button appears immediately above the Inara section.
EDDN does not require an account, application token, or personal API key. The
standard EDDN header contains the Commander name as its `uploaderID`; EDDN
obfuscates that value before distributing messages to listeners.

Each journal series, Commander name, and Frontier ID identifies one isolated
publishing session. The session tracks per-journal `gameversion`, `gamebuild`,
and expansion flags directly from each journal's `Fileheader` and `LoadGame`
events (preserving exact build strings and resetting across journal switches or
non-continuation headers so stale versions from an earlier or replayed journal
never carry over) and owns location, crew, batching, companion-file, and
deduplication state. Each queued message captures its header snapshot at event
time, and changing Commander or journal series disposes the old session and
cancels its unfinished companion-file reads. Messages already in the
application-owned outbox keep the header captured when they were created, so a
later Commander or journal cannot relabel them.

Disabling sharing immediately stops new queue entries and removes the local
pending-upload records. Startup journal history and multicrew activity are not
published. Each commander has an independent durable queue, allowing separate
SrvSurvey instances to upload concurrently. With multiple Elite clients, uploads
require a live binding for every client, distinct commander FIDs, and distinct
physical journal folders. Steam/Epic folder names alone do not prove ownership:
folder aliases resolving to the same location and shared folders remain blocked.
Pending uploads are preserved while attribution is uncertain. Companion files
are read only from the actual journal's verified parent folder; their existing
freshness and market checks remain in force. Legacy pending queues can still
drain with their original immutable uploader headers.

Enable EDDN uploads in only one application at a time, such as SrvSurvey or
EDMC. Running multiple EDDN uploaders can create duplicate submissions.

## Published schema families

The publisher maps source journal data to the current EDDN schema families:

- `journal/1`: Docked, FSDJump, CarrierJump, Scan, Location, and
  SAASignalsFound, adding only schema-allowed augmentations (`StarSystem` and
  `StarPos` when missing, never adding `Body` or `BodyType` to `Docked`).
- Dedicated journal schemas: CodexEntry, ScanOrganic (`Log` and `Sample`),
  ApproachSettlement, DockingGranted, DockingDenied, FSSAllBodiesFound,
  FSSBodySignals, FSSDiscoveryScan, NavBeaconScan, and ScanBaryCentre.
- `fsssignaldiscovered/1`: filtered, system-scoped signal batches.
- Companion-file schemas: commodity, outfitting, shipyard,
  `fcmaterials_journal`, and NavRoute.

Localized strings, null values, and commander-specific fields are removed
recursively. Unknown `horizons`/`odyssey` expansion flags are omitted rather
than sent as `false`, Legacy 3.x sessions omit `odyssey`, and beta/alpha game
clients are never uploaded to live EDDN. Companion files must match the
triggering event, timestamp, and MarketID before they can be queued. Repeated
station snapshots are deduplicated within a 55-minute window and `NavRoute` is
deduplicated within a session.

## Delivery and failure isolation

Every accepted payload is persisted as one atomic record under
`eddn-outbox-v1.json.d` before its first network attempt. The previous
single-array outbox is migrated when found. An exclusive cross-process lease
ensures that only one SrvSurvey process can read or write the outbox. A single
background sender uses gzip and exact HTTP/1.1 and spaces attempts by at least
400 milliseconds. First attempts retain durable creation order. A transiently
failing message waits at least one minute and backs off to thirty minutes while
other due messages remain eligible, so one bad payload cannot block the queue.
Invalid and permanently rejected payloads are removed independently. The
persisted backlog is capped at 4,096 messages and 64 MiB so a prolonged outage
cannot grow it without bound.

The journal reducer, overlays, local persistence, Raven Colonial, Canonn,
Spansh, and Inara integrations do not wait for an EDDN network request. Queue
logging occurs after synchronization locks are released, and shutdown cancels
workers without disposing synchronization primitives underneath them.

This release always uses EDDN's Live upload gateway with production schema
references. The mode is fixed internally and is not a user preference. Existing
queued records are normalized to remove any legacy `/test` suffix before
delivery.

Spansh remains a separate, read-only lookup integration. Its nearby setting
only chooses the source of system last-updated timestamps and never sends
journal data to Spansh or EDDN.
