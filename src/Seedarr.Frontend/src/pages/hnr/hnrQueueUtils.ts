import type { HnrActiveQueueItem, HnrPluginCatalogItem } from "../../api/hnr";
import { formatAgo } from "./hnrViewUtils";

export function snapshotAudit(item: HnrActiveQueueItem): {
  label: string;
  tone: "good" | "warn" | "muted";
  detail: string;
} {
  const warning = item.parserWarnings?.[0];
  if (warning) return { label: "Snapshot warning", tone: "warn", detail: warning };
  if (item.snapshotComplete === false) {
    return { label: "Incomplete snapshot", tone: "warn", detail: "Tracker data was not complete when this row was synced." };
  }
  if (item.snapshotAt) return { label: "Audited snapshot", tone: "good", detail: `Tracker snapshot ${formatAgo(item.snapshotAt)}` };
  return { label: "Snapshot time unavailable", tone: "muted", detail: "No tracker snapshot timestamp was returned." };
}

export function isCleanupSelectable(item: HnrActiveQueueItem): boolean {
  const localState = item.localState?.trim().toLowerCase();
  return Boolean(
    item.cleanupEligible &&
      item.safetyEligible &&
      item.torrentId &&
      localState !== "missing" &&
      localState !== "unmatched",
  );
}

export function isCompletedSelectable(item: HnrActiveQueueItem): boolean {
  return Boolean(item.requirementMet && item.externalId);
}

export function cleanupSelectionState(
  items: HnrActiveQueueItem[],
  selectedKeys: ReadonlySet<string>,
  selectable = isCleanupSelectable,
): {
  selectableCount: number;
  selectedCount: number;
  checked: boolean;
  indeterminate: boolean;
} {
  const selectableItems = items.filter(selectable);
  const selectedCount = selectableItems.filter((item) => selectedKeys.has(item.queueKey)).length;
  const hasMixedEligibility = selectableItems.length < items.length;
  const allSelectableSelected = selectableItems.length > 0 && selectedCount === selectableItems.length;

  return {
    selectableCount: selectableItems.length,
    selectedCount,
    checked: allSelectableSelected && !hasMixedEligibility,
    indeterminate: selectedCount > 0 && (!allSelectableSelected || hasMixedEligibility),
  };
}

export function freshnessMessage(
  pluginList: HnrPluginCatalogItem[] | undefined,
): { tone: "good" | "warn" | "error"; text: string } | null {
  const plugins = Array.isArray(pluginList) ? pluginList.filter((plugin) => plugin.enabled) : [];
  if (plugins.length === 0) return { tone: "warn", text: "No enabled HnR tracker plugins are configured." };
  const failed = plugins.filter((plugin) => plugin.lastError || (plugin.lastHealth && !/^(ok|healthy|success)$/i.test(plugin.lastHealth)));
  const stale = plugins.filter((plugin) => {
    if (!plugin.lastScrapedAt) return true;
    const interval = (plugin.pollIntervalMinutes || plugin.stats?.pollIntervalMinutes || 60) * 60_000;
    return Date.now() - Date.parse(plugin.lastScrapedAt) > interval * 2;
  });
  if (failed.length > 0) return { tone: "error", text: `${failed.length} tracker${failed.length === 1 ? " has" : "s have"} an unhealthy or failed scrape. Data may be partial.` };
  if (stale.length > 0) return { tone: "warn", text: `${stale.length} tracker${stale.length === 1 ? " is" : "s are"} stale or has not completed a scrape yet.` };
  const scraped = plugins.map((plugin) => plugin.lastScrapedAt).filter(Boolean).sort();
  const latest = scraped[scraped.length - 1];
  return latest ? { tone: "good", text: `All enabled trackers healthy. Latest scrape ${formatAgo(latest)}.` } : null;
}
