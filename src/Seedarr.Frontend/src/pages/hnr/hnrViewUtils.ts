import type { HnrPluginCatalogItem, HnrPluginStats } from "../../api/hnr";

export type HnrViewMode = "list" | "card";

export function readHnrView(
  key: string,
  fallback: HnrViewMode = "card",
): HnrViewMode {
  try {
    const value = localStorage.getItem(key);
    if (value === "list" || value === "card") {
      return value;
    }
  } catch {
    // ignore
  }
  return fallback;
}

export function writeHnrView(key: string, value: HnrViewMode) {
  try {
    localStorage.setItem(key, value);
  } catch {
    // ignore
  }
}

export function formatAgo(iso?: string | null): string {
  if (!iso) {
    return "never";
  }
  const then = new Date(iso).getTime();
  if (!Number.isFinite(then)) {
    return "never";
  }
  const seconds = Math.max(0, Math.floor((Date.now() - then) / 1000));
  if (seconds < 60) {
    return "just now";
  }
  if (seconds < 3600) {
    return `${Math.floor(seconds / 60)}m ago`;
  }
  if (seconds < 86400) {
    return `${Math.floor(seconds / 3600)}h ago`;
  }
  return `${Math.floor(seconds / 86400)}d ago`;
}

export function pluginStats(plugin: HnrPluginCatalogItem): HnrPluginStats {
  return (
    plugin.stats || {
      lastRowCount: plugin.lastRowCount || 0,
      trackerTorrentCount: 0,
      obligatedCount: 0,
      missingCount: 0,
      filesMissingCount: 0,
      needsReviewCount: 0,
      cleanupPendingCount: 0,
      queueCount: 0,
      lastScrapedAt: plugin.lastScrapedAt,
      lastHealth: plugin.lastHealth,
      lastError: plugin.lastError,
      pollIntervalMinutes: plugin.pollIntervalMinutes || 45,
      autoAddTorrent: true,
      autoDownloadPayload: false,
      cookiePresent: plugin.cookiePresent,
    }
  );
}

export function healthTone(health?: string | null): string {
  const value = (health || "").toLowerCase();
  if (!value || value.includes("never")) {
    return "var(--text-muted, #888)";
  }
  if (value.includes("ok") || value.includes("success")) {
    return "#4ade80";
  }
  if (
    value.includes("fail") ||
    value.includes("error") ||
    value.includes("expired")
  ) {
    return "#f87171";
  }
  return "#fbbf24";
}

export function clearanceLabel(stats: HnrPluginStats): string {
  const mode = (stats.clearanceMode || "time").replace(/_/g, " ");
  const hours =
    stats.requiredSeedSeconds && stats.requiredSeedSeconds > 0
      ? `${Math.round(stats.requiredSeedSeconds / 3600)}h`
      : null;
  const ratio =
    stats.requiredRatio && stats.requiredRatio > 0
      ? `${stats.requiredRatio.toFixed(1)} ratio`
      : null;
  return [mode, hours, ratio].filter(Boolean).join(" · ");
}

export function formatRatioTarget(
  current?: number | null,
  required?: number | null,
): string {
  const left = Number.isFinite(current)
    ? (current as number).toFixed(2)
    : "0.00";
  if (required && required > 0) {
    return `${left} / ${required.toFixed(2)}`;
  }
  return left;
}

export function remainingPercent(
  progress?: number | null,
  remaining = 0,
  required = 0,
): number {
  if (progress != null && Number.isFinite(progress)) {
    return Math.max(0, Math.min(100, Math.round(progress * 100)));
  }
  if (required > 0) {
    return Math.max(
      0,
      Math.min(100, Math.round(((required - remaining) / required) * 100)),
    );
  }
  return 0;
}

export function stateBadgeClass(state: string): string {
  const value = (state || "").toLowerCase().replace(/[\s_]+/g, "");
  if (value === "obligated" || value === "seedinglock") {
    return "hnr-state-badge lock";
  }
  if (value === "missing") {
    return "hnr-state-badge missing";
  }
  if (value === "filesmissing") {
    return "hnr-state-badge files";
  }
  if (value === "needsreview") {
    return "hnr-state-badge review";
  }
  if (value === "cleanuppending" || value === "readytoremove") {
    return "hnr-state-badge cleanup";
  }
  return "hnr-state-badge";
}
