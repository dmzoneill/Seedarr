import { describe, it, beforeEach, afterEach } from "node:test";
import assert from "node:assert/strict";

type StorageMap = Map<string, string>;

type AnalyticsModule = typeof import("./analytics");

function installBrowserStubs(storage: StorageMap) {
  const gtagCalls: unknown[][] = [];
  const win = globalThis as unknown as {
    localStorage: {
      getItem: (k: string) => string | null;
      setItem: (k: string, v: string) => void;
      clear: () => void;
    };
    window: { gtag?: (...args: unknown[]) => void };
    document: { title: string };
  };

  win.localStorage = {
    getItem: (key) => storage.get(key) ?? null,
    setItem: (key, value) => {
      storage.set(key, value);
    },
    clear: () => {
      storage.clear();
    },
  };

  win.document = { title: "Seedarr" };
  win.window = win as typeof win & { gtag?: (...args: unknown[]) => void };
  win.window.gtag = (...args: unknown[]) => {
    gtagCalls.push(args);
  };

  return { gtagCalls };
}

async function loadAnalytics(): Promise<AnalyticsModule> {
  return import("./analytics");
}

void describe("analytics", () => {
  let storage: StorageMap;
  let gtagCalls: unknown[][];

  beforeEach(() => {
    storage = new Map();
    const stubs = installBrowserStubs(storage);
    gtagCalls = stubs.gtagCalls;
  });

  afterEach(() => {
    gtagCalls.length = 0;
  });

  void it("tracks telemetry preference", async () => {
    const analytics = await loadAnalytics();
    assert.equal(analytics.isTelemetryEnabled(), true);
    analytics.setTelemetryEnabled(false);
    assert.equal(storage.get(analytics.STORAGE_KEY_TELEMETRY_ENABLED), "false");
    assert.equal(analytics.isTelemetryEnabled(), false);
  });

  void it("sanitizes error messages", async () => {
    const analytics = await loadAnalytics();
    const msg =
      "failed https://secret.example/path/to/file token=abc123 password=secret " +
      "hash abcdef0123456789abcdef0123456789";
    const sanitized = analytics.sanitizeErrorMessage(msg);
    assert.match(sanitized, /\[URL\]/);
    assert.match(sanitized, /\[HASH\]/);
    assert.match(sanitized, /\[REDACTED\]/i);
    assert.ok(sanitized.length <= 150);
    assert.equal(analytics.sanitizeErrorMessage(""), "Unknown error");
  });

  void it("sends events when telemetry enabled", async () => {
    const analytics = await loadAnalytics();
    analytics.trackPageView("/torrents?apikey=secret&tab=files", "Title");
    analytics.trackTorrentAdd("magnet", 2, "Movies", { sequential: true });
    analytics.trackTorrentAction("pause", 9);
    analytics.trackIndexerSearch("  title  ", 3, "tv");
    analytics.trackReleaseGrab("secret-name.mkv", "Indexer");
    analytics.trackThemeChange("dark");
    analytics.trackLanguageChange("en");
    analytics.trackModalOpen("add-torrent");
    analytics.trackTrackerBoostAction("boost_all", 4);
    analytics.trackEngineSwitch("libtorrent");
    analytics.trackBulkAction("pause", 10);
    analytics.trackSettingSave("network", { port: 6881 });
    analytics.trackDownloadClientAction("qbittorrent", "test", true);
    analytics.trackQuickSettingChange("max_connections", 200);
    analytics.trackViewModeChange("grid");
    analytics.trackFilterChange("category", "movies");
    analytics.trackException("Error: boom https://x.test", false, "unit");

    assert.ok(gtagCalls.length >= 10);
    const pageView = gtagCalls.find((c) => c[1] === "page_view");
    assert.ok(pageView);
    const params = pageView[2] as { page_path?: string };
    assert.equal(params.page_path, "/torrents?tab=files");
  });

  void it("no-ops when telemetry disabled", async () => {
    const analytics = await loadAnalytics();
    analytics.setTelemetryEnabled(false);
    analytics.trackEvent("test_event", { foo: "bar" });
    analytics.trackPageView("/torrents?apikey=secret");
    assert.equal(gtagCalls.length, 0);
  });
});

void describe("sanitizeErrorMessage path redaction", () => {
  const B = String.fromCharCode(92);

  void it("returns Unknown error for empty or non-string input", async () => {
    const analytics = await loadAnalytics();
    assert.equal(analytics.sanitizeErrorMessage(""), "Unknown error");
    assert.equal(
      analytics.sanitizeErrorMessage(null as unknown as string),
      "Unknown error",
    );
    assert.equal(
      analytics.sanitizeErrorMessage(undefined as unknown as string),
      "Unknown error",
    );
  });

  void it("redacts unix paths with two or more segments", async () => {
    const analytics = await loadAnalytics();
    assert.equal(
      analytics.sanitizeErrorMessage("failed /home/user/file.txt here"),
      "failed [PATH] here",
    );
    assert.equal(analytics.sanitizeErrorMessage("/a/b"), "[PATH]");
    assert.equal(analytics.sanitizeErrorMessage("a/b/c"), "a[PATH]");
    assert.equal(
      analytics.sanitizeErrorMessage("/usr/local/bin/app failed"),
      "[PATH] failed",
    );
  });

  void it("leaves a single unix segment and empty slash runs unchanged", async () => {
    const analytics = await loadAnalytics();
    assert.equal(analytics.sanitizeErrorMessage("/a"), "/a");
    assert.equal(analytics.sanitizeErrorMessage("//a/b"), "/[PATH]");
    assert.equal(analytics.sanitizeErrorMessage("/a//b/c"), "/a/[PATH]");
    assert.equal(analytics.sanitizeErrorMessage("/a/b/"), "[PATH]/");
    assert.equal(analytics.sanitizeErrorMessage("/./-"), "[PATH]");
  });

  void it("redacts repeated windows drive prefixes", async () => {
    const analytics = await loadAnalytics();
    assert.equal(
      analytics.sanitizeErrorMessage("C:" + B + "aD:" + B + "b"),
      "[PATH]",
    );
    assert.equal(
      analytics.sanitizeErrorMessage("C:" + B + "Users" + B + "bob"),
      "C:" + B + "Users" + B + "bob",
    );
    assert.equal(
      analytics.sanitizeErrorMessage("C:" + B + "a"),
      "C:" + B + "a",
    );
    assert.equal(analytics.sanitizeErrorMessage("C:" + B), "C:" + B);
  });

  void it("keeps the greedy windows split when a later drive letter is a path char", async () => {
    const analytics = await loadAnalytics();
    assert.equal(
      analytics.sanitizeErrorMessage("A:" + B + "aB:" + B + "bC:" + B + "c"),
      "[PATH]:" + B + "c",
    );
    assert.equal(
      analytics.sanitizeErrorMessage("xC:" + B + "aD:" + B + "b"),
      "x[PATH]",
    );
    assert.equal(
      analytics.sanitizeErrorMessage("see C:" + B + "abc end"),
      "see C:" + B + "abc end",
    );
    assert.equal(
      analytics.sanitizeErrorMessage("C:" + B + "aD:" + B + "bE:" + B + "c"),
      "[PATH]:" + B + "c",
    );
  });

  void it("still redacts urls, file urls, hashes, and secrets", async () => {
    const analytics = await loadAnalytics();
    assert.equal(
      analytics.sanitizeErrorMessage("see https://example.com/a/b/c now"),
      "see [URL] now",
    );
    assert.equal(
      analytics.sanitizeErrorMessage("file:///home/me/secret.txt"),
      "[PATH]",
    );
    assert.equal(
      analytics.sanitizeErrorMessage("hash " + "a".repeat(32)),
      "hash [HASH]",
    );
    assert.equal(
      analytics.sanitizeErrorMessage("token=secret-value"),
      "token=[REDACTED]",
    );
    assert.equal(analytics.sanitizeErrorMessage("x".repeat(200)).length, 150);
  });
});
