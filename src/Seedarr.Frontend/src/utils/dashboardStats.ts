/** Colour for a torrent status in the dashboard donut and legend. */
const STATUS_COLORS = new Map<string, string>([
  ["Seeding", "var(--color-success, #27ae60)"],
  ["Stopped", "var(--color-danger, #e74c3c)"],
  ["Queued", "var(--color-warning, #f39c12)"],
  ["Error", "#c0392b"],
]);

export const DEFAULT_STATUS_COLOR = "#666";

export function statusColor(status: string): string {
  return STATUS_COLORS.get(status) ?? DEFAULT_STATUS_COLOR;
}

/** Counts items by the key returned for each one, preserving first-seen order. */
export function countBy<T>(
  items: readonly T[],
  keyOf: (item: T) => string,
): Record<string, number> {
  const counts = new Map<string, number>();
  for (const item of items) {
    const key = keyOf(item);
    counts.set(key, (counts.get(key) ?? 0) + 1);
  }
  return Object.fromEntries(counts);
}

export interface CategoryUsage {
  category: string;
  count: number;
  totalBytes: number;
}

/** Groups torrents by category (blank -> "Uncategorized"), largest total size first. */
export function categoryBreakdown(
  torrents: readonly { category?: string | null; totalSize: number }[],
): CategoryUsage[] {
  const byCategory = new Map<string, CategoryUsage>();
  for (const t of torrents) {
    const category = t.category?.trim() || "Uncategorized";
    const entry = byCategory.get(category) ?? {
      category,
      count: 0,
      totalBytes: 0,
    };
    entry.count += 1;
    entry.totalBytes += t.totalSize;
    byCategory.set(category, entry);
  }
  return [...byCategory.values()].sort((a, b) => b.totalBytes - a.totalBytes);
}
