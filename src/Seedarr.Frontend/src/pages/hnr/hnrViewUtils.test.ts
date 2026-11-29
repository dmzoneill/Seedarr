import { describe, it } from "node:test";
import assert from "node:assert/strict";
import { clearanceLabel, pluginStats, type HnrViewMode, readHnrView } from "./hnrViewUtils";
import type { HnrPluginCatalogItem } from "../../api/hnr";

void describe("hnrViewUtils", () => {
  void it("falls back to catalog counts when stats are missing", () => {
    const plugin: HnrPluginCatalogItem = {
      id: "iptorrents",
      displayName: "IPTorrents",
      hosts: ["ssl.empirehost.me"],
      defaultHnrUrl: "https://www.iptorrents.com/seeding_required.php",
      enabled: true,
      lastRowCount: 4,
      cookiePresent: true,
      hasPassword: false,
      lastHealth: "ok",
      pollIntervalMinutes: 45,
    };
    const stats = pluginStats(plugin);
    assert.equal(stats.lastRowCount, 4);
    assert.equal(stats.queueCount, 0);
    assert.equal(stats.pollIntervalMinutes, 45);
    assert.equal(stats.cookiePresent, true);
  });

  void it("formats clearance rules from plugin stats", () => {
    assert.equal(
      clearanceLabel({
        lastRowCount: 1,
        obligatedCount: 1,
        missingCount: 0,
        filesMissingCount: 0,
        needsReviewCount: 0,
        queueCount: 1,
        pollIntervalMinutes: 45,
        autoAddTorrent: true,
        autoDownloadPayload: false,
        cookiePresent: true,
        clearanceMode: "time_or_ratio",
        requiredSeedSeconds: 336 * 3600,
        requiredRatio: 1,
      }),
      "time or ratio · 336h · 1.0 ratio",
    );
  });

  void it("only accepts list or card view modes", () => {
    const mode: HnrViewMode = readHnrView("seedarr.hnr.missing", "card");
    assert.equal(mode, "card");
  });
});
