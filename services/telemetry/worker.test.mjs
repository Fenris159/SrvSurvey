import assert from "node:assert/strict";
import { test } from "node:test";
import worker, { TelemetryCoordinator } from "./worker.mjs";

const INSTALLATION = "0123456789abcdef0123456789abcdef";
const DAY = 86_400_000;
const START = Date.parse("2026-12-08T01:00:00Z");

// Only the Cloudflare storage boundary is simulated. Requests exercise the real Worker.
function fixture(t, initial = []) {
  const records = new Map(initial.map(([key, value]) => [key, JSON.stringify(value)]));
  const durable = new Map();
  const calls = { reads: 0, writes: 0, lists: 0 };
  let now = START;
  let failWrite = false;
  let failList = false;
  let staleInstallationReads = false;
  let transactionTail = Promise.resolve();
  let cacheReadPause;
  let forwardedRequests = 0;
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
      async get(keys, type) {
        calls.reads += Array.isArray(keys) ? keys.length : 1;
        const decode = raw => raw == null ? null : type === "json" ? JSON.parse(raw) : raw;
        if (Array.isArray(keys)) return new Map(keys.map(key => [key, decode(records.get(key))]));
        if (staleInstallationReads && keys === INSTALLATION) return null;
        const raw = records.get(keys);
        if (keys === "__stats_cache" && cacheReadPause) {
          const pause = cacheReadPause;
          cacheReadPause = undefined;
          pause.started.resolve();
          await pause.resumed.promise;
        }
        return decode(raw);
      },
      async put(key, value) {
        calls.writes++;
        records.set(key, value);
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
    get: () => ({ fetch: (input, init) => {
      forwardedRequests++;
      return object.fetch(input instanceof Request ? input : new Request(input, init));
    } }),
  };
  return {
    env, records, calls,
    get forwardedRequests() { return forwardedRequests; },
    setTime(value) { now = value; },
    restart() { object = new TelemetryCoordinator({ storage }, env); },
    failWrite(value) { failWrite = value; },
    failList(value) { failList = value; },
    staleReads(value) { staleInstallationReads = value; },
    raw(key, value) { records.set(key, value); },
    pauseCacheRead() {
      const started = Promise.withResolvers();
      const resumed = Promise.withResolvers();
      cacheReadPause = { started, resumed };
      return { started: started.promise, resume: () => resumed.resolve() };
    },
    get(path, headers) { return worker.fetch(new Request(`https://telemetry.test${path}`, { headers }), env); },
    ping(version = "release-before-update") {
      return worker.fetch(new Request("https://telemetry.test/ping", {
        method: "POST", body: JSON.stringify({ id: INSTALLATION, version, os: "win" }),
      }), env);
    },
    refresh(scheduledTime) { return worker.scheduled({ scheduledTime }, env); },
  };
}

test("public statistics, badges, and authorized stats never scan users, even with an old cache", async t => {
  const f = fixture(t, [["__stats_cache", {
    totalUnique: 10, active7d: 3, active30d: 7,
    byVersion: { previous: 10 }, byOs: { linux: 6, windows: 4 }, cachedAt: START - 3 * DAY,
  }]]);
  assert.equal((await (await f.get("/public")).json()).active30d, 7);
  for (const [value, expected] of [["7d", "3"], ["30d", "7"], ["total", "10"], ["linux", "6"], ["windows", "4"], ["constructor", "3"]]) {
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
  assert.deepEqual(JSON.parse(f.records.get(INSTALLATION)), {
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
  assert.deepEqual(JSON.parse(f.records.get(INSTALLATION)), {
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
  assert.equal(JSON.parse(f.records.get(INSTALLATION)).lastSeen, START);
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
  assert.deepEqual(JSON.parse(f.records.get(INSTALLATION)), record);
  f.setTime(START + DAY);
  await f.ping("updated");
  assert.equal(f.calls.writes, 1);
  assert.equal(JSON.parse(f.records.get(INSTALLATION)).firstSeen, START - DAY);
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

test("corrupt KV records cannot block valid counts or an installation's next report", async t => {
  const f = fixture(t, [["valid-installation", { lastSeen: START, version: "release", os: "linux" }]]);
  f.raw("broken", "not-json");
  f.raw("primitive", '"not a record"');
  f.raw("array", "[]");
  f.raw("incomplete", "{}");
  f.raw(INSTALLATION, "{broken");
  await f.refresh();
  const stats = await (await f.get("/public")).json();
  assert.equal(stats.totalUnique, 1);
  assert.equal(stats.active7d, 1);
  assert.equal(stats.active30d, 1);
  assert.equal((await f.ping()).status, 200);
  assert.equal(JSON.parse(f.records.get(INSTALLATION)).firstSeen, START);
  f.setTime(Date.parse("2026-12-08T12:00:00Z"));
  await f.refresh();
  assert.equal((await (await f.get("/public")).json()).totalUnique, 2);
});

test("malformed cached statistics return unavailable without scanning users", async t => {
  const f = fixture(t, [["__stats_cache", { totalUnique: 9, active7d: 5, active30d: 8 }]]);
  assert.equal((await f.get("/public")).status, 503);
  f.restart();
  f.raw("__stats_cache", "not-json");
  assert.equal((await f.get("/public")).status, 503);
  assert.deepEqual(f.calls, { reads: 2, writes: 0, lists: 0 });
});

test("a delayed legacy bootstrap cannot overwrite a completed statistics refresh", async t => {
  const f = fixture(t, [
    ["__stats_cache", { totalUnique: 9, active7d: 5, active30d: 8, cachedAt: START - DAY }],
    [INSTALLATION, { lastSeen: START, version: "release", os: "linux" }],
  ]);
  const pause = f.pauseCacheRead();
  const publicRequest = f.get("/public");
  await pause.started;
  await f.refresh();
  pause.resume();
  assert.equal((await (await publicRequest).json()).totalUnique, 1);
  assert.equal((await (await f.get("/public")).json()).totalUnique, 1);
});

test("cron boundaries tolerate clock skew and delayed events cannot start extra scans", async t => {
  const f = fixture(t);
  await f.refresh(START);
  const noon = Date.parse("2026-12-08T12:00:00Z");
  f.setTime(noon - 50);
  await f.refresh(noon);
  assert.equal(f.calls.lists, 2);
  assert.equal((await (await f.get("/public")).json()).cachedAt, noon);
  f.setTime(noon + 1000);
  await f.refresh(noon);
  await f.refresh(START);
  assert.equal(f.calls.lists, 2);
});

test("large metadata breakdowns keep accurate counts within the desktop response limit", async t => {
  const population = Array.from({ length: 200 }, (_, i) => [String(i).padStart(32, "0"), {
    lastSeen: START,
    version: `${i}${"\u0001".repeat(94)}`,
    os: i < 10 ? "windows" : i < 20 ? "linux" : `os${i}${"\u0001".repeat(54)}`,
  }]);
  const f = fixture(t, population);
  await f.refresh();
  const text = await (await f.get("/public")).text();
  assert.ok(new TextEncoder().encode(text).byteLength <= 16 * 1024);
  const stats = JSON.parse(text);
  assert.equal(stats.totalUnique, 200);
  assert.equal(stats.active7d, 200);
  assert.equal(stats.active30d, 200);
  assert.equal(stats.byOs.windows, 10);
  assert.equal(stats.byOs.linux, 10);
  assert.equal(Object.values(stats.byVersion).reduce((sum, count) => sum + count, 0), 200);
  assert.equal(Object.values(stats.byOs).reduce((sum, count) => sum + count, 0), 200);
});

test("oversized streamed pings cancel before forwarding and never reach storage", async t => {
  const f = fixture(t);
  let chunksRead = 0;
  let cancelled = false;
  const body = new ReadableStream({
    pull(controller) {
      chunksRead++;
      controller.enqueue(new Uint8Array(600).fill(32));
    },
    cancel() { cancelled = true; },
  }, { highWaterMark: 0 });
  const response = await worker.fetch(new Request("https://telemetry.test/ping", {
    method: "POST", body, duplex: "half",
  }), f.env);
  assert.equal(response.status, 413);
  assert.equal(chunksRead, 2);
  assert.equal(cancelled, true);
  assert.equal(f.forwardedRequests, 0);
  assert.deepEqual(f.calls, { reads: 0, writes: 0, lists: 0 });
});

test("a valid ping exactly at the byte limit is accepted", async t => {
  const f = fixture(t);
  const body = JSON.stringify({ id: INSTALLATION, version: "v".repeat(970) });
  assert.equal(new TextEncoder().encode(body).byteLength, 1024);
  const response = await worker.fetch(new Request("https://telemetry.test/ping", {
    method: "POST", body,
  }), f.env);
  assert.equal(response.status, 200);
  assert.equal(f.calls.writes, 1);
  assert.equal(JSON.parse(f.records.get(INSTALLATION)).version.length, 100);
});

test("overlapping reports at midnight retain the newer day's record", async t => {
  const f = fixture(t);
  const beforeMidnight = Date.parse("2026-12-08T23:59:59.999Z");
  const afterMidnight = Date.parse("2026-12-09T00:00:00Z");
  const readStarted = Promise.withResolvers();
  const resumeRead = Promise.withResolvers();
  const read = f.env.USERS.get.bind(f.env.USERS);
  let holdFirstRead = true;
  t.mock.method(f.env.USERS, "get", async (...args) => {
    const result = await read(...args);
    if (args[0] === INSTALLATION && holdFirstRead) {
      holdFirstRead = false;
      readStarted.resolve();
      await resumeRead.promise;
    }
    return result;
  });
  try {
    f.setTime(beforeMidnight);
    const older = f.ping("before-midnight");
    await readStarted.promise;
    f.setTime(afterMidnight);
    const newer = f.ping("after-midnight");
    // Drain ready request/transaction work while the earlier storage read is held.
    await new Promise(resolve => setImmediate(resolve));
    resumeRead.resolve();
    assert.deepEqual((await Promise.all([older, newer])).map(r => r.status), [200, 200]);
    const record = JSON.parse(f.records.get(INSTALLATION));
    assert.equal(record.lastSeen, afterMidnight);
    assert.equal(record.version, "after-midnight");
    assert.equal(record.firstSeen, beforeMidnight);
    assert.equal((await f.ping("same-day-retry")).status, 200);
    assert.equal(f.calls.writes, 2);
  } finally {
    resumeRead.resolve();
  }
});
