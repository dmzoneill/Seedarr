import type { DownloadHistoryEntry, Torrent } from "../api/types";

export function formatMediaDisplayTitle(
  title: string | null | undefined,
  year: number | null | undefined,
): string | undefined {
  const trimmed = title?.trim();
  if (!trimmed) {
    return undefined;
  }

  if (!year || year <= 0) {
    return trimmed;
  }

  const yearStr = String(year);
  if (trimmed.includes(`(${yearStr})`)) {
    return trimmed;
  }

  const yearSuffix = new RegExp(`(?:[\\s._-]+)${yearStr}$`);
  if (yearSuffix.test(trimmed)) {
    return `${trimmed.replace(yearSuffix, "").trim()} (${yearStr})`;
  }

  return `${trimmed} (${yearStr})`;
}

function normalizeRelease(value: string): string {
  return value
    .toLowerCase()
    .replace(/[._+]+/g, " ")
    .replace(/\s+/g, " ")
    .trim();
}

function isSameName(a: string, b: string): boolean {
  return normalizeRelease(a) === normalizeRelease(b);
}

function isReleaseLikeTitle(title: string, rawName: string): boolean {
  if (isSameName(title, rawName)) {
    return true;
  }

  return /s\d{2}e\d{2}/i.test(title) || /\d{3,4}p/i.test(title);
}

export function mediaTitleMatchesRelease(
  mediaTitle: string,
  rawName: string,
): boolean {
  const title = normalizeRelease(mediaTitle);
  const raw = normalizeRelease(rawName);
  if (!title || !raw) {
    return false;
  }

  return raw.includes(title) || title.includes(raw);
}

export function getTorrentNameDisplay(
  torrent: Pick<Torrent, "name" | "mediaTitle" | "year">,
  historyMatch?: Pick<DownloadHistoryEntry, "title" | "metadata">,
): { cleanedName: string; rawName?: string } {
  const rawName = (torrent.name || historyMatch?.title || "").trim();
  const metaTitle = historyMatch?.metadata?.title?.trim();
  const torrentMediaTitle =
    torrent.mediaTitle && torrent.mediaTitle !== torrent.name
      ? torrent.mediaTitle.trim()
      : undefined;
  const cleanedSource = metaTitle || torrentMediaTitle;
  const year = historyMatch?.metadata?.year ?? torrent.year ?? undefined;

  if (
    cleanedSource &&
    !isReleaseLikeTitle(cleanedSource, rawName) &&
    mediaTitleMatchesRelease(cleanedSource, rawName)
  ) {
    const cleanedName =
      formatMediaDisplayTitle(cleanedSource, year) || rawName;
    if (
      !isSameName(cleanedName, rawName) &&
      !isSameName(cleanedSource, rawName)
    ) {
      return { cleanedName, rawName };
    }

    return { cleanedName };
  }

  return { cleanedName: rawName || torrent.name };
}
