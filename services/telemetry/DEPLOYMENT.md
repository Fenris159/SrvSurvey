# SrvSurvey telemetry

This Worker keeps the existing anonymous installation IDs and KV user records.
It limits each installation to one reporting attempt per UTC calendar day and
rebuilds community statistics at most twice per UTC day, at 00:00 and 12:00 UTC.
These are calendar-day limits, rather than a rolling 24-hour interval.

## Validate and deploy

From this directory:

```console
npm ci --ignore-scripts
npm test
npm run check
npm run deploy
```

Deployment requires authentication to the Cloudflare account configured in
`wrangler.jsonc`. The configuration binds the existing `USERS` KV namespace,
creates a SQLite-backed `TelemetryCoordinator` Durable Object, and installs
the cron trigger. Deploy with this configuration; pasting only `worker.mjs`
into the dashboard does not create the binding, migration, or schedule.

Durable Objects with SQLite storage are available on Workers Free. Their
transactional storage supplies the global reservation that eventually
consistent Workers KV cannot supply on its own. See
[Durable Objects pricing](https://developers.cloudflare.com/durable-objects/platform/pricing/)
and [Durable Objects storage](https://developers.cloudflare.com/durable-objects/api/storage-api/).

## Reporting and cache behavior

- The client retains `usage/local-user.json` in its application data directory.
  Replacing the program or restarting it preserves the ID and daily checkpoint.
  Separate data directories or deletion of that file create separate installations.
- `/ping` reserves the ID's UTC day in a durable transaction before reading or
  writing its KV record. Concurrent requests and object restarts share this
  reservation. An uncertain failure can miss that day's report, but cannot cause
  another attempt to write it that day.
- Overlapping reports for one installation serialize their complete KV read/write,
  including across midnight, so an earlier report cannot replace a newer day.
- Ping bodies are limited to 1 KiB while streaming, before forwarding to the
  shared coordinator. Oversized bodies are cancelled and return 413 without
  accessing installation storage.
- On first use, an installation already seen today by the old Worker is left
  unchanged. Existing IDs and `firstSeen` values are retained.
- `/public` and `/badge` return the stored aggregate. They never scan installations,
  even when the aggregate is stale. On initial deployment, the old `__stats_cache`
  is reused until the next cron event. If no aggregate exists, reads return 503
  until a scheduled refresh succeeds, rather than displaying a false zero.
- Each half-day slot is reserved before scanning. Duplicate scheduled events,
  restarts, and failed scans cannot start another scan in the same slot. A failed
  refresh retains the previous aggregate until a later scheduled refresh succeeds.
- Scheduled timestamps protect the midnight/noon boundary from small clock skew;
  delayed events share the current slot instead of starting extra catch-up scans.
- KV values are read as text and parsed separately, so malformed records do not
  stop statistics refreshes or count as installations. Legacy cache bootstrap
  cannot overwrite statistics that a concurrent scheduled refresh has completed.
- Public responses stay below the desktop client's 16 KiB limit. Large version
  and OS breakdowns group overflow into `other`, preserving their totals and the
  individual Windows/Linux counts. Public active and total counts remain complete.
- `/stats` also reads the cache. It requires an optional `STATS_SECRET` Worker
  secret through `Authorization: Bearer ...`; query-string secrets are no longer
  accepted. If this endpoint is needed, set a new value with
  `npx wrangler secret put STATS_SECRET`. No credential is stored in the source.
  Observability redacts query strings, including credentials in old bookmarked URLs.

The new reservation guarantees apply once all production traffic is routed to
this deployment. Keep a single active deployment when migrating; an older Worker
version cannot honor reservations stored only by the new version. The transition
check against the old KV record is subject to KV's propagation delay.

Counts describe distinct saved installation IDs. Historical automated-test IDs
remain in KV and have no reliable test marker; this change does not delete them
or claim to recover an accurate historical human count.

## Verification

The **Telemetry validation** GitHub Actions workflow runs on relevant pushes and
pull requests. It checks the Worker limits, the daily client behavior, and the
composed desktop runtime using isolated network clients, including commander
replacement. Runtime tests never need to report to production telemetry.

`npm test` exercises the Worker routes with isolated storage boundaries, including
concurrent reports, uncertain writes, daily rollover, restarts, cache migration,
and the half-day scan limit. `npm run check` validates the Worker bundle and
deployment configuration without deploying or accessing production user records.

After deployment, confirm the cron is `0 0,12 * * *`, check that public requests
leave KV list operations unchanged, and observe `cachedAt` changing only at
scheduled refreshes. Inspect counters without sending synthetic production pings.
