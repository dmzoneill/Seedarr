import assert from "node:assert/strict";
import { describe, it } from "node:test";
import type { HnrActiveQueueItem, HnrPluginCatalogItem } from "../../api/hnr";
import {
  cleanupSelectionState,
  freshnessMessage,
  isCompletedSelectable,
  latestTimestamp,
  isCleanupSelectable,
  snapshotAudit,
} from "./hnrQueueUtils";

const item = (overrides: Partial<HnrActiveQueueItem> = {}): HnrActiveQueueItem => ({
  id: 1, pluginId: "tracker", name: "release", state: "Obligated",
  remainingSeedSeconds: 60, remainingLabel: "1m", requiredSeedSeconds: 120,
  queueKey: "tracker:1", externalId: "1", isActive: true, requirementMet: false,
  cleanupEligible: true, safetyEligible: true, torrentId: 42, ...overrides,
});

const plugin = (overrides: Partial<HnrPluginCatalogItem> = {}): HnrPluginCatalogItem => ({
  id: "tracker", displayName: "Tracker", hosts: [], defaultHnrUrl: "https://tracker.test/hnr",
  enabled: true, lastRowCount: 1, cookiePresent: true, hasPassword: false,
  pollIntervalMinutes: 30, ...overrides,
});

void describe("hnrQueueUtils", () => {
  void it("prioritizes parser warnings and incomplete snapshots in audit status", () => {
    assert.deepEqual(snapshotAudit(item({ parserWarnings: ["missing ratio column"] })), {
      label: "Snapshot warning", tone: "warn", detail: "missing ratio column",
    });
    assert.equal(snapshotAudit(item({ snapshotComplete: false })).label, "Incomplete snapshot");
    assert.equal(snapshotAudit(item({ snapshotAt: "2026-12-17T15:00:00Z" })).tone, "good");
  });

  void it("only allows cleanup selection with all safety gates and a torrent id", () => {
    assert.equal(isCleanupSelectable(item()), true);
    assert.equal(isCleanupSelectable(item({ safetyEligible: false })), false);
    assert.equal(isCleanupSelectable(item({ cleanupEligible: false })), false);
    assert.equal(isCleanupSelectable(item({ torrentId: null })), false);
    assert.equal(isCleanupSelectable(item({ localState: "missing" })), false);
    assert.equal(isCleanupSelectable(item({ localState: "unmatched" })), false);
  });

  void it("allows manual removal selection for completed tracker rows without a local torrent", () => {
    assert.equal(isCompletedSelectable(item({ requirementMet: true, torrentId: null })), true);
    assert.equal(isCompletedSelectable(item({ requirementMet: false })), false);
    assert.equal(isCompletedSelectable(item({ requirementMet: true, externalId: null })), false);
  });

  void it("shows a mixed header state when selected cleanup rows are only part of the visible queue", () => {
    const eligible = item({ queueKey: "eligible" });
    const locked = item({ queueKey: "locked", cleanupEligible: false });
    const state = cleanupSelectionState([eligible, locked], new Set(["eligible"]));

    assert.deepEqual(state, {
      selectableCount: 1,
      selectedCount: 1,
      checked: false,
      indeterminate: true,
    });
  });

  void it("checks the header when every visible row is cleanup-selectable and selected", () => {
    const first = item({ queueKey: "first" });
    const second = item({ queueKey: "second" });

    assert.deepEqual(
      cleanupSelectionState([first, second], new Set(["first", "second"])),
      { selectableCount: 2, selectedCount: 2, checked: true, indeterminate: false },
    );
  });

  void it("treats twice the configured poll interval as stale", () => {
    const recent = new Date(Date.now() - 59 * 60_000).toISOString();
    const stale = new Date(Date.now() - 61 * 60_000).toISOString();
    assert.equal(freshnessMessage([plugin({ lastHealth: "ok", lastScrapedAt: recent })])?.tone, "good");
    assert.equal(freshnessMessage([plugin({ lastHealth: "ok", lastScrapedAt: stale })])?.tone, "warn");
    assert.equal(freshnessMessage([plugin({ lastHealth: "error", lastScrapedAt: recent })])?.tone, "error");
  });

  void it("picks the chronologically latest timestamp across timezone offsets and ignores empty entries", () => {
    assert.equal(latestTimestamp([]), null);
    assert.equal(latestTimestamp([null, undefined, ""]), null);
    assert.equal(
      latestTimestamp([
        "2026-12-21T10:00:00Z",
        "2026-12-21T11:30:00+02:00",
        "2026-12-21T10:15:00Z",
      ]),
      "2026-12-21T10:15:00Z",
    );
    assert.equal(
      latestTimestamp(["not-a-date-a", "not-a-date-b"]),
      "not-a-date-b",
    );
  });

  void it("reports the latest scrape across multiple healthy plugins", () => {
    const older = new Date(Date.now() - 20 * 60_000).toISOString();
    const newer = new Date(Date.now() - 2 * 60_000).toISOString();
    const result = freshnessMessage([
      plugin({ id: "p1", lastHealth: "ok", lastScrapedAt: older }),
      plugin({ id: "p2", lastHealth: "ok", lastScrapedAt: newer }),
    ]);
    assert.equal(result?.tone, "good");
    assert.match(result?.text ?? "", /2m ago|1m ago|just now/);
  });
});
