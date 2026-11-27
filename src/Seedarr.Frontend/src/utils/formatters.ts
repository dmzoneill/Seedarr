export function formatBytes(bytes: number): string {
  if (bytes === 0 || !Number.isFinite(bytes) || Number.isNaN(bytes)) return "0 B";
  const isNegative = bytes < 0;
  const absBytes = Math.abs(bytes);
  const units = ["B", "KB", "MB", "GB", "TB", "PB"];
  const i = Math.max(
    0,
    Math.min(units.length - 1, Math.floor(Math.log(absBytes) / Math.log(1024))),
  );
  const val = absBytes / Math.pow(1024, i);
  return `${isNegative ? "-" : ""}${val.toFixed(i > 0 ? 1 : 0)} ${units[i]}`;
}

export function formatSpeed(bytesPerSecond: number): string {
  return `${formatBytes(bytesPerSecond)}/s`;
}

export function formatRatio(ratio: number): string {
  if (!Number.isFinite(ratio) || Number.isNaN(ratio)) return "-";
  return ratio.toFixed(2);
}

export function formatDate(dateString: string | null): string {
  if (!dateString) return "-";
  return new Date(dateString).toLocaleString();
}

export function formatDuration(startDate: string): string {
  const start = new Date(startDate).getTime();
  const now = Date.now();
  const seconds = Math.floor((now - start) / 1000);
  const days = Math.floor(seconds / 86400);
  const hours = Math.floor((seconds % 86400) / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  if (days > 0) return `${days}d ${hours}h`;
  if (hours > 0) return `${hours}h ${minutes}m`;
  return `${minutes}m`;
}

export function formatSeconds(seconds: number): string {
  if (seconds <= 0) return "-";
  const h = Math.floor(seconds / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  const s = seconds % 60;
  if (h > 0) return `${h}h ${m}m ${s}s`;
  if (m > 0) return `${m}m ${s}s`;
  return `${s}s`;
}

export function formatEta(seconds: number): string {
  return formatSeconds(seconds);
}

export function formatUptime(seconds?: number): string {
  if (!seconds || seconds <= 0) return "0m";
  const days = Math.floor(seconds / 86400);
  const hours = Math.floor((seconds % 86400) / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  if (days > 0) return `${days}d ${hours}h ${minutes}m`;
  if (hours > 0) return `${hours}h ${minutes}m`;
  return `${minutes}m`;
}

export function extractTrackerDomain(url: string | null | undefined): string {
  if (!url || typeof url !== "string") return "Unknown";
  const trimmed = url.trim();
  if (!trimmed) return "Unknown";
  try {
    const parsed = new URL(trimmed);
    if (parsed.hostname) return parsed.hostname.toLowerCase();
  } catch {
    // Fallback to regex parser
  }
  const match = trimmed.match(/^(?:[a-z0-9+.-]+:\/\/)?([^/:]+)/i);
  if (match && match[1]) {
    return match[1].toLowerCase();
  }
  return "Unknown";
}

export interface TrackerSource {
  trackers?: string[] | null;
  trackerUrl?: string | null;
}

export function getTorrentTrackerUrls(torrent: TrackerSource): string[] {
  if (torrent.trackers && torrent.trackers.length > 0) {
    return torrent.trackers;
  }
  if (torrent.trackerUrl) {
    return [torrent.trackerUrl];
  }
  return [];
}

export function getTorrentTrackerDomains(torrent: TrackerSource): string[] {
  const domains = new Set(
    getTorrentTrackerUrls(torrent).map((url) => extractTrackerDomain(url)),
  );
  if (domains.size === 0) {
    domains.add("Unknown");
  }
  return [...domains];
}
