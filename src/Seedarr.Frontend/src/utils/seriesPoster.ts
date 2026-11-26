import type { DownloadHistoryEntry } from "../api/types";

const EPISODE_PATTERN = /[ ._-]S\d{1,2}(?:E\d{1,4})?(?:[ ._-]|$)/i;
const SEASON_WORD_PATTERN = /[ ._-]Season[ ._-]+\d{1,2}(?:[ ._-]|$)/i;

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
  if (!EPISODE_PATTERN.test(trimmed) && !SEASON_WORD_PATTERN.test(trimmed)) {
    return null;
  }

  const match =
    trimmed.match(/^(.*?)[ ._-]+S\d{1,2}(?:E\d{1,4})?(?:[ ._-]|$)/i) ||
    trimmed.match(/^(.*?)[ ._-]+Season[ ._-]+\d{1,2}(?:[ ._-]|$)/i);
  if (!match?.[1]) return null;
  return normalizeSeriesTitle(match[1]);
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
