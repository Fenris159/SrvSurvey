import assert from "node:assert/strict";
import { test } from "node:test";
import worker, { TelemetryCoordinator } from "./worker.mjs";

const INSTALLATION = "0123456789abcdef0123456789abcdef";
const DAY = 86_400_000;
const START = Date.parse("2026-12-08T01:00:00Z");

// Only the Cloudflare storage boundary is simulated. Requests exercise the real Worker.
function fixture(t, initial = []) {
  const records = new Map(initial);
  const durable = new Map();
  const calls = { reads: 0, writes: 0, lists: 0 };
  let now = START;
  let failWrite = false;
  let failList = false;
  let staleInstallationReads = false;
  let transactionTail = Promise.resolve();
  t.mock.method(Date, "now", () => now);
  t.mock.method(console, "error", () => {});

  const storage = {
    async get(key) { return structuredClone(durable.get(key)); },
    async put(key, value) { durable.set(key, structuredClone(value)); },
    transaction(callback) {
      const pending = transactionTail.then(async () => {
        const staged = new Map(structuredClone([...durable]));
        const result = await callback({
          async get(key) { return staged.get(key); },
          async put(key, value) { staged.set(key, structuredClone(value)); },
        });
        durable.clear();
        for (const [key, value] of staged) durable.set(key, value);
        return result;
      });
      transactionTail = pending.catch(() => {});
      return pending;
    },
  };
  const env = {
    STATS_SECRET: "local-test-secret",
    USERS: {
      async get(keys) {
        calls.reads += Array.isArray(keys) ? keys.length : 1;
        if (Array.isArray(keys)) return new Map(keys.map(key => [key, structuredClone(records.get(key))]));
        if (staleInstallationReads && keys === INSTALLATION) return undefined;
        return structuredClone(records.get(keys));
      },
      async put(key, value) {
        calls.writes++;
        records.set(key, JSON.parse(value));
        // Simulate the uncertain result where storage accepted a write but the caller saw failure.
        if (failWrite) throw new Error("Connection lost after accepting write");
      },
      async list({ limit, cursor }) {
        calls.lists++;
        if (failList) throw new Error("Storage unavailable");
        const names = [...records.keys()].sort();
        const start = Number(cursor ?? 0);
        return {
          keys: names.slice(start, start + limit).map(name => ({ name })),
          list_complete: start + limit >= names.length,
          cursor: String(start + limit),
        };
      },
    },
  };
  let object = new TelemetryCoordinator({ storage }, env);
  env.TELEMETRY = {
    idFromName: name => name,
    get: () => ({ fetch: (input, init) => object.fetch(input instanceof Request ? input : new Request(input, init)) }),
  };
  return {
    env, records, calls,
    setTime(value) { now = value; },
    restart() { object = new TelemetryCoordinator({ storage }, env); },
    failWrite(value) { failWrite = value; },
    failList(value) { failList = value; },
    staleReads(value) { staleInstallationReads = value; },
    get(path, headers) { return worker.fetch(new Request(`https://telemetry.test${path}`, { headers }), env); },
    ping(version = "release-before-update") {
      return worker.fetch(new Request("https://telemetry.test/ping", {
        method: "POST", body: JSON.stringify({ id: INSTALLATION, version, os: "win" }),
      }), env);
    },
    refresh() { return worker.scheduled({}, env); },
  };
}

test("public statistics, badges, and authorized stats never scan users, even with an old cache", async t => {
  const f = fixture(t, [["__stats_cache", {
    totalUnique: 10, active7d: 3, active30d: 7,
    byVersion: { previous: 10 }, byOs: { linux: 6, windows: 4 }, cachedAt: START - 3 * DAY,
  }]]);
  assert.equal((await (await f.get("/public")).json()).active30d, 7);
  for (const [value, expected] of [["7d", "3"], ["30d", "7"], ["total", "10"], ["linux", "6"], ["windows", "4"]]) {
    assert.equal((await (await f.get(`/badge?value=${value}`)).json()).message, expected);
  }
  assert.equal((await f.get("/stats?secret=local-test-secret")).status, 401);
  assert.equal((await f.get("/stats", { Authorization: "Bearer local-test-secret" })).status, 200);
  assert.deepEqual(f.calls, { reads: 1, writes: 0, lists: 0 });
});

test("concurrent refreshes and object restarts permit only two scans in a UTC day", async t => {
  const population = Array.from({ length: 1001 }, (_, i) => [String(i).padStart(32, "0"), {
    lastSeen: START - (i < 700 ? 1 : i < 950 ? 10 : 40) * DAY,
    version: "release", os: "linux",
  }]);
  const f = fixture(t, population);
  await Promise.all([f.refresh(), f.refresh(), f.refresh()]);
  let stats = await (await f.get("/public")).json();
  assert.equal(stats.totalUnique, 1001);
  assert.equal(stats.active7d, 700);
  assert.equal(stats.active30d, 950);
  assert.deepEqual(f.calls, { reads: 1001, writes: 1, lists: 2 });

  f.restart();
  f.setTime(Date.parse("2026-12-08T11:59:59Z"));
  await f.refresh();
  assert.equal(f.calls.lists, 2);
  f.setTime(Date.parse("2026-12-08T12:00:00Z"));
  await Promise.all([f.refresh(), f.refresh()]);
  assert.deepEqual(f.calls, { reads: 2002, writes: 2, lists: 4 });
  f.restart();
  f.setTime(START);
  await f.refresh();
  assert.equal(f.calls.lists, 4);
  f.setTime(Date.parse("2026-12-09T00:00:00Z"));
  await f.refresh();
  stats = await (await f.get("/public")).json();
  assert.equal(stats.cachedAt, Date.parse("2026-12-09T00:00:00Z"));
  assert.equal(f.calls.lists, 6);
});

test("one installation is accepted once per UTC day across concurrent requests, upgrades, and restarts", async t => {
  const f = fixture(t);
  const first = await Promise.all([f.ping(), f.ping(), f.ping()]);
  assert.deepEqual(first.map(response => response.status), [200, 200, 200]);
  assert.equal(f.calls.writes, 1);
  assert.deepEqual(f.records.get(INSTALLATION), {
    firstSeen: START, lastSeen: START, version: "release-before-update", os: "windows",
  });
  f.restart();
  f.setTime(START - DAY);
  assert.equal((await f.ping("new-release")).status, 200);
  f.setTime(START + 1000);
  assert.equal((await f.ping("new-release")).status, 200);
  assert.equal(f.calls.writes, 1);
  f.setTime(START + DAY);
  await f.ping("new-release");
  assert.equal(f.calls.writes, 2);
  assert.equal(f.records.size, 1);
  assert.deepEqual(f.records.get(INSTALLATION), {
    firstSeen: START, lastSeen: START + DAY, version: "new-release", os: "windows",
  });
});

test("an uncertain installation write is never attempted twice that day", async t => {
  const f = fixture(t);
  f.failWrite(true);
  assert.equal((await f.ping()).status, 503);
  f.restart();
  f.failWrite(false);
  // KV can still return the pre-write value after a transport failure.
  f.staleReads(true);
  assert.equal((await f.ping()).status, 200);
  assert.equal(f.calls.writes, 1);
  assert.equal(f.records.get(INSTALLATION).lastSeen, START);
  f.staleReads(false);
  f.setTime(START + DAY);
  await f.ping();
  assert.equal(f.calls.writes, 2);
});

test("deployment retains the previous Worker's already-recorded check-in for today", async t => {
  const record = { firstSeen: START - DAY, lastSeen: START - 1000, version: "previous", os: "linux" };
  const f = fixture(t, [[INSTALLATION, record]]);
  await f.ping();
  assert.equal(f.calls.writes, 0);
  assert.deepEqual(f.records.get(INSTALLATION), record);
  f.setTime(START + DAY);
  await f.ping("updated");
  assert.equal(f.calls.writes, 1);
  assert.equal(f.records.get(INSTALLATION).firstSeen, START - DAY);
});

test("failed statistics scans retain the previous count and cannot retry in the same half-day", async t => {
  const f = fixture(t, [["__stats_cache", { totalUnique: 9, active7d: 5, active30d: 8, cachedAt: START - DAY }]]);
  f.failList(true);
  await assert.rejects(f.refresh(), /503/);
  f.restart();
  f.failList(false);
  await f.refresh();
  assert.equal(f.calls.lists, 1);
  assert.equal((await (await f.get("/public")).json()).active7d, 5);
  f.setTime(Date.parse("2026-12-08T12:00:00Z"));
  await f.refresh();
  assert.equal((await (await f.get("/public")).json()).totalUnique, 0);
  assert.equal(f.calls.lists, 2);
});

test("invalid reports and unavailable initial statistics never create users or start scans", async t => {
  const f = fixture(t);
  assert.equal((await f.get("/public")).status, 503);
  for (const body of ["{", "null", JSON.stringify({ id: "__stats_cache" }), JSON.stringify({ id: "not-a-guid" })]) {
    const response = await worker.fetch(new Request("https://telemetry.test/ping", { method: "POST", body }), f.env);
    assert.equal(response.status, 400);
  }
  assert.equal((await f.get("/refresh")).status, 404);
  assert.equal(f.records.size, 0);
  assert.equal(f.calls.writes, 0);
  assert.equal(f.calls.lists, 0);
});
