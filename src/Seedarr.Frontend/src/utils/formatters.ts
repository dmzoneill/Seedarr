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
  let unit = units[0];
  for (const [index, name] of units.entries()) {
    if (index === i) {
      unit = name;
    }
  }
  return `${isNegative ? "-" : ""}${val.toFixed(i > 0 ? 1 : 0)} ${unit}`;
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
  // Same result as trimmed.match(/^(?:[a-z0-9+.-]+:\/\/)?([^/:]+)/i),
  // found by scanning the string instead of with a regex.
  let start = 0;
  const schemeEnd = trimmed.indexOf("://");
  if (schemeEnd > 0) {
    let schemeValid = true;
    for (const c of trimmed.slice(0, schemeEnd).split("")) {
      if (!isSchemeChar(c)) {
        schemeValid = false;
        break;
      }
    }
    if (schemeValid) {
      start = schemeEnd + 3;
    }
  }
  const host = hostUntilDelimiter(trimmed, start);
  if (host.length > 0) return host.toLowerCase();
  if (start > 0) {
    // The scheme matched but nothing follows it, so match without the scheme
    const retry = hostUntilDelimiter(trimmed, 0);
    if (retry.length > 0) return retry.toLowerCase();
  }
  return "Unknown";
}

function hostUntilDelimiter(value: string, start: number): string {
  const rest = value.slice(start);
  let cut = rest.length;
  const slash = rest.indexOf("/");
  const colon = rest.indexOf(":");
  if (slash >= 0 && slash < cut) cut = slash;
  if (colon >= 0 && colon < cut) cut = colon;
  return rest.slice(0, cut);
}

function isSchemeChar(c: string): boolean {
  const lower = c.toLowerCase();
  return (
    (lower >= "a" && lower <= "z") ||
    (c >= "0" && c <= "9") ||
    c === "+" ||
    c === "." ||
    c === "-"
  );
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

const KNOWN_PRIVATE_TRACKER_HOSTS = new Set([
  "ssl.empirehost.me",
  "routing.bgp.technology",
  "localhost.stackoverflow.tec",
  "localhost.stackoverflow.tech",
  "iptorrents.com",
  "broadcasthe.net",
  "landof.tv",
  "tracker.privatehd.to",
  "privatehd.to",
]);

const PASSKEY_PATH = /\/(?:[a-fA-F0-9]{16,64})(?:\/|$)/;
const PASSKEY_QUERY = /(?:^|[?&])(?:passkey|authkey|torrent_pass|uk)=/i;

function hostMatchesKnownPrivate(host: string): boolean {
  const normalized = host.trim().toLowerCase().replace(/\.$/, "");
  if (!normalized || normalized === "unknown") {
    return false;
  }
  if (KNOWN_PRIVATE_TRACKER_HOSTS.has(normalized)) {
    return true;
  }
  for (const known of KNOWN_PRIVATE_TRACKER_HOSTS) {
    if (normalized.endsWith(`.${known}`)) {
      return true;
    }
  }
  return false;
}

export function isPrivateTrackerUrl(url?: string | null): boolean {
  if (!url || !url.trim()) {
    return false;
  }
  const host = extractTrackerDomain(url);
  if (hostMatchesKnownPrivate(host)) {
    return true;
  }
  const trimmed = url.trim();
  const lower = trimmed.toLowerCase();
  if (
    lower.startsWith("udp:") ||
    lower.startsWith("ws:") ||
    lower.startsWith("wss:")
  ) {
    return false;
  }
  try {
    const parsed = new URL(trimmed.includes("://") ? trimmed : `https://${trimmed}`);
    if (PASSKEY_QUERY.test(parsed.search)) {
      return true;
    }
    return PASSKEY_PATH.test(parsed.pathname);
  } catch {
    return PASSKEY_PATH.test(trimmed);
  }
}

export function isPrivateSwarm(torrent: TrackerSource & { isPrivate?: boolean }): boolean {
  if (torrent.isPrivate) {
    return true;
  }
  return getTorrentTrackerUrls(torrent).some((url) => isPrivateTrackerUrl(url));
}
