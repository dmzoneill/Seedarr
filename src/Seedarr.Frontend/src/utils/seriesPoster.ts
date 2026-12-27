import type { DownloadHistoryEntry } from "../api/types";

function isSep(c: string): boolean {
  return c === " " || c === "." || c === "_" || c === "-";
}

function isDigit(c: string): boolean {
  return c >= "0" && c <= "9";
}

function readDigits(s: string, i: number, max: number): number {
  let n = 0;
  while (n < max && i + n < s.length && isDigit(s.charAt(i + n))) {
    n++;
  }
  return n;
}

// Same match as /[ ._-]S\d{1,2}(?:E\d{1,4})?(?:[ ._-]|$)/i at the S.
function episodeAt(s: string, i: number): boolean {
  const c = s.charAt(i);
  if (c !== "S" && c !== "s") return false;
  const digits = readDigits(s, i + 1, 2);
  if (digits < 1) return false;
  let j = i + 1 + digits;
  if (j < s.length && (s.charAt(j) === "E" || s.charAt(j) === "e")) {
    const episodeDigits = readDigits(s, j + 1, 4);
    if (episodeDigits >= 1) {
      j = j + 1 + episodeDigits;
    }
  }
  return j === s.length || isSep(s.charAt(j));
}

// Same match as /[ ._-]Season[ ._-]+\d{1,2}(?:[ ._-]|$)/i at the S of Season.
function seasonWordAt(s: string, i: number): boolean {
  if (s.slice(i, i + 6).toLowerCase() !== "season") return false;
  let j = i + 6;
  let seps = 0;
  while (j < s.length && isSep(s.charAt(j))) {
    seps++;
    j++;
  }
  if (seps < 1) return false;
  const digits = readDigits(s, j, 2);
  if (digits < 1) return false;
  j += digits;
  return j === s.length || isSep(s.charAt(j));
}

function hasMarkedPattern(
  s: string,
  at: (value: string, index: number) => boolean,
): boolean {
  for (let i = 1; i < s.length; i++) {
    if (isSep(s.charAt(i - 1)) && at(s, i)) return true;
  }
  return false;
}

// Same capture as /^(.*?)[ ._-]+<marker>/ : text before the separator run
// immediately preceding the leftmost marker that has a separator before it.
function prefixBeforeMarker(
  s: string,
  at: (value: string, index: number) => boolean,
): string | undefined {
  for (let i = 1; i < s.length; i++) {
    if (!at(s, i) || !isSep(s.charAt(i - 1))) continue;
    let k = i - 1;
    while (k > 0 && isSep(s.charAt(k - 1))) {
      k--;
    }
    return s.slice(0, k);
  }
  return undefined;
}

export function normalizeSeriesTitle(title?: string | null): string | null {
  if (!title) return null;
  const cleaned = title
    .replace(/\.(torrent|mkv|mp4|avi|ts)$/i, "")
    .replace(/['\u2019`]/g, "")
    .replace(/[^\p{L}\p{N}]+/gu, " ")
    .replace(/\s+/g, " ")
    .trim()
    .toLowerCase();
  const withoutYear = cleaned.replace(/\s+(?:19|20)\d{2}$/, "").trim();
  const key = withoutYear.length >= 3 ? withoutYear : cleaned;
  return key.length >= 3 ? key : null;
}

export function seriesKeyFromRelease(title?: string | null): string | null {
  if (!title) return null;
  const trimmed = title.trim();
  if (
    !hasMarkedPattern(trimmed, episodeAt) &&
    !hasMarkedPattern(trimmed, seasonWordAt)
  ) {
    return null;
  }

  const episodePrefix = prefixBeforeMarker(trimmed, episodeAt);
  const captured =
    episodePrefix === undefined
      ? prefixBeforeMarker(trimmed, seasonWordAt)
      : episodePrefix;
  if (!captured) return null;
  return normalizeSeriesTitle(captured);
}

export function buildSeriesPosterIndex(
  history?: Iterable<DownloadHistoryEntry> | null,
): Map<string, string> {
  const index = new Map<string, string>();
  if (!history) return index;

  for (const entry of history) {
    const poster = entry.metadata?.posterUrl?.trim();
    if (!poster) continue;
    const type = (entry.metadata?.mediaType || "").toLowerCase();
    if (
      type &&
      type !== "series" &&
      type !== "tv" &&
      !type.includes("sonarr") &&
      !type.includes("whisparr")
    ) {
      continue;
    }

    for (const key of [
      normalizeSeriesTitle(entry.metadata?.title),
      seriesKeyFromRelease(entry.metadata?.title),
      seriesKeyFromRelease(entry.title),
    ]) {
      if (key && !index.has(key)) {
        index.set(key, poster);
      }
    }
  }

  return index;
}

export function resolveSeriesPoster(
  torrentName: string | null | undefined,
  index: Map<string, string>,
): string | undefined {
  const key = seriesKeyFromRelease(torrentName);
  if (!key) return undefined;
  return index.get(key);
}

export function resolveTorrentPoster(
  torrent: { name?: string | null; posterUrl?: string | null },
  historyPoster?: string | null,
  index?: Map<string, string>,
): string | undefined {
  return (
    historyPoster ||
    torrent.posterUrl ||
    (index ? resolveSeriesPoster(torrent.name, index) : undefined) ||
    undefined
  );
}
