import type { HnrPluginCatalogItem, HnrPluginStats } from "../../api/hnr";

export type HnrViewMode = "list" | "card";

export function readHnrView(key: string, fallback: HnrViewMode = "card"): HnrViewMode {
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
      obligatedCount: 0,
      missingCount: 0,
      filesMissingCount: 0,
      needsReviewCount: 0,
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
  if (value.includes("fail") || value.includes("error") || value.includes("expired")) {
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
    stats.requiredRatio && stats.requiredRatio > 0 ? `${stats.requiredRatio.toFixed(1)} ratio` : null;
  return [mode, hours, ratio].filter(Boolean).join(" · ");
}
