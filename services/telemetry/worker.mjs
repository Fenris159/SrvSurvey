const CACHE_KEY = "__stats_cache";
const DAY_MS = 24 * 60 * 60 * 1000;
const HALF_DAY_MS = DAY_MS / 2;
const MAX_PING_BYTES = 1024;

function coordinator(env) {
  return env.TELEMETRY.get(env.TELEMETRY.idFromName("srvsurvey-telemetry"));
}

function normalizeOs(value) {
  const os = typeof value === "string" ? value.trim().toLowerCase() : "unknown";
  return os === "win" ? "windows" : os || "unknown";
}

function json(value, status = 200) {
  return Response.json(value, {
    status,
    headers: { "Cache-Control": "no-store" },
  });
}

async function readPingBody(request) {
  const reader = request.body?.getReader();
  if (!reader) return new Uint8Array();
  const buffer = new Uint8Array(MAX_PING_BYTES);
  let length = 0;
  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) return buffer.subarray(0, length);
      if (length + value.byteLength > MAX_PING_BYTES) {
        await reader.cancel().catch(() => {});
        return new Response("Request too large", { status: 413 });
      }
      buffer.set(value, length);
      length += value.byteLength;
    }
  } catch {
    return new Response("Bad request", { status: 400 });
  } finally {
    reader.releaseLock();
  }
}

function parseObject(raw) {
  try {
    const value = JSON.parse(raw);
    return value && typeof value === "object" && !Array.isArray(value) ? value : null;
  } catch {
    return null;
  }
}

function validStats(stats) {
  return stats && Number.isFinite(stats.cachedAt) &&
    [stats.totalUnique, stats.active7d, stats.active30d].every(value => Number.isSafeInteger(value) && value >= 0);
}

function compactBreakdown(counts, preferred = []) {
  const result = Object.create(null);
  const encoder = new TextEncoder();
  const priority = new Set(preferred);
  // Leave room for the overflow bucket; both maps fit below the client's 16 KiB limit.
  let remaining = 6 * 1024 - 64;
  let other = 0;
  const entries = Object.entries(counts || {})
    .filter(([, count]) => Number.isSafeInteger(count) && count > 0)
    .sort(([a, countA], [b, countB]) => Number(priority.has(b)) - Number(priority.has(a)) || countB - countA);
  for (const [key, count] of entries) {
    const bytes = encoder.encode(JSON.stringify(key)).byteLength + String(count).length + 2;
    if (bytes <= remaining) {
      result[key] = count;
      remaining -= bytes;
    } else {
      other += count;
    }
  }
  if (other) result.other = (result.other || 0) + other;
  return result;
}

function publicSnapshot(stats) {
  return {
    totalUnique: stats.totalUnique,
    active7d: stats.active7d,
    active30d: stats.active30d,
    byVersion: compactBreakdown(stats.byVersion),
    byOs: compactBreakdown(stats.byOs, ["linux", "windows", "unknown"]),
    cachedAt: stats.cachedAt,
  };
}

export default {
  async fetch(request, env) {
    const url = new URL(request.url);
    if (request.method === "POST" && url.pathname === "/ping") {
      const body = await readPingBody(request);
      if (body instanceof Response) return body;
      const headers = new Headers(request.headers);
      headers.delete("Content-Length");
      return coordinator(env).fetch(new Request("https://telemetry.internal/ping", {
        method: "POST", headers, body,
      }));
    }

    if (request.method === "GET" && ["/public", "/badge", "/stats"].includes(url.pathname)) {
      if (url.pathname === "/stats" &&
          (!env.STATS_SECRET || request.headers.get("Authorization") !== `Bearer ${env.STATS_SECRET}`)) {
        return new Response("Unauthorized", { status: 401 });
      }

      const response = await coordinator(env).fetch("https://telemetry.internal/public");
      if (!response.ok || url.pathname !== "/badge") return response;

      const stats = await response.json();
      const values = {
        "7d": stats.active7d,
        "30d": stats.active30d,
        total: stats.totalUnique,
        linux: stats.byOs?.linux || 0,
        windows: stats.byOs?.windows || 0,
      };
      const which = (url.searchParams.get("value") || "7d").toLowerCase();
      const value = Object.hasOwn(values, which) ? values[which] : stats.active7d;
      return json({
        schemaVersion: 1,
        label: url.searchParams.get("label") || "active users (7d)",
        message: String(value ?? stats.active7d),
        color: url.searchParams.get("color") || "blue",
      });
    }

    return new Response("SrvSurvey telemetry endpoint", { status: 404 });
  },

  async scheduled(controller, env) {
    const response = await coordinator(env).fetch("https://telemetry.internal/refresh", {
      method: "POST",
      headers: { "X-Scheduled-Time": String(controller.scheduledTime ?? "") },
    });
    if (!response.ok) throw new Error(`Statistics refresh failed (${response.status}).`);
  },
};

// SQLite-backed Durable Object: transactions make the reservations global and durable.
// The existing USERS namespace remains the installation-record store.
export class TelemetryCoordinator {
  constructor(state, env) {
    this.storage = state.storage;
    this.users = env.USERS;
    this.pendingPings = new Map();
  }

  async fetch(request) {
    const url = new URL(request.url);
    try {
      if (request.method === "POST" && url.pathname === "/ping") return await this.ping(request);
      if (request.method === "POST" && url.pathname === "/refresh") return await this.refresh(request);
      if (request.method === "GET" && url.pathname === "/public") return await this.publicStats();
      return new Response("Not found", { status: 404 });
    } catch (error) {
      // Log the error, never installation IDs, payloads, or authorization headers.
      console.error("Telemetry storage operation failed:", error.message);
      return new Response("Telemetry temporarily unavailable", { status: 503 });
    }
  }

  async reserve(key, period) {
    return this.storage.transaction(async transaction => {
      const previous = await transaction.get(key);
      if (previous !== undefined && previous >= period) return false;
      // Persist BEFORE external KV I/O. An uncertain outcome is never retried in this period.
      await transaction.put(key, period);
      return true;
    });
  }

  async ping(request) {
    const raw = await readPingBody(request);
    if (raw instanceof Response) return raw;
    let body;
    try {
      body = JSON.parse(new TextDecoder().decode(raw));
    } catch {
      return new Response("Bad request", { status: 400 });
    }
    const id = body?.id;
    // Released clients use a lower-case random GUID, retained across program updates.
    if (typeof id !== "string" || !/^[a-f0-9]{32}$/.test(id)) {
      return new Response("Bad id", { status: 400 });
    }

    const now = Date.now();
    // Keep a prior day's slow KV read/write from finishing after a newer report.
    const previous = this.pendingPings.get(id) ?? Promise.resolve();
    const pending = previous.catch(() => {}).then(() => this.recordPing(id, body, now));
    this.pendingPings.set(id, pending);
    try {
      return await pending;
    } finally {
      if (this.pendingPings.get(id) === pending) this.pendingPings.delete(id);
    }
  }

  async recordPing(id, body, now) {
    const day = Math.floor(now / DAY_MS);
    if (!(await this.reserve(`installation:${id}`, day))) return new Response("ok");

    const existing = parseObject(await this.users.get(id, "text"));
    // On migration, retain today's check-in from the previously deployed Worker.
    if (Number.isFinite(existing?.lastSeen) && Math.floor(existing.lastSeen / DAY_MS) >= day) {
      return new Response("ok");
    }
    await this.users.put(id, JSON.stringify({
      firstSeen: Number.isFinite(existing?.firstSeen) && existing.firstSeen > 0 ? existing.firstSeen : now,
      lastSeen: now,
      version: typeof body.version === "string" && body.version ? body.version.slice(0, 100) : "unknown",
      os: normalizeOs(body.os).slice(0, 64),
    }));
    return new Response("ok");
  }

  async publicStats() {
    let stats = await this.storage.get("stats");
    if (!validStats(stats)) {
      // Bootstrap from the deployed Worker's existing aggregate without scanning user records.
      const legacy = parseObject(await this.users.get(CACHE_KEY, "text"));
      stats = await this.storage.transaction(async transaction => {
        // A cron refresh may have completed while the legacy KV read was in flight.
        const current = await transaction.get("stats");
        if (validStats(current)) return current;
        if (!validStats(legacy)) return null;
        await transaction.put("stats", legacy);
        return legacy;
      });
    }
    if (!validStats(stats)) return json({ error: "Statistics await the next scheduled refresh." }, 503);
    return json(publicSnapshot(stats));
  }

  async refresh(request) {
    const scheduledTime = Number(request.headers.get("X-Scheduled-Time"));
    // Use the cron boundary if this host trails it; delayed events share the current slot.
    const now = Number.isFinite(scheduledTime) ? Math.max(Date.now(), scheduledTime) : Date.now();
    const slot = Math.floor(now / HALF_DAY_MS);
    if (!(await this.reserve("statistics-slot", slot))) return new Response("already refreshed");

    const stats = {
      totalUnique: 0,
      active7d: 0,
      active30d: 0,
      byVersion: Object.create(null),
      byOs: Object.create(null),
      cachedAt: now,
    };
    let cursor;
    do {
      const page = await this.users.list({ limit: 1000, cursor });
      const names = page.keys.map(key => key.name).filter(name => name !== CACHE_KEY);
      for (let i = 0; i < names.length; i += 100) {
        const records = await this.users.get(names.slice(i, i + 100), "text");
        for (const raw of records.values()) {
          const data = parseObject(raw);
          if (!data || !Number.isFinite(data.lastSeen) || data.lastSeen <= 0) continue;
          stats.totalUnique++;
          const age = now - data.lastSeen;
          if (age < 7 * DAY_MS) stats.active7d++;
          if (age < 30 * DAY_MS) stats.active30d++;
          const version = typeof data.version === "string" && data.version ? data.version : "unknown";
          const os = normalizeOs(data.os);
          stats.byVersion[version] = (stats.byVersion[version] || 0) + 1;
          stats.byOs[os] = (stats.byOs[os] || 0) + 1;
        }
      }
      cursor = page.list_complete ? undefined : page.cursor;
    } while (cursor);

    const snapshot = publicSnapshot(stats);
    await this.storage.put("stats", snapshot);
    // Keep the legacy aggregate usable if the Worker is rolled back.
    await this.users.put(CACHE_KEY, JSON.stringify(snapshot));
    return new Response("refreshed");
  }
}
