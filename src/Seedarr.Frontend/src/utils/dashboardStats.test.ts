import { describe, it } from "node:test";
import assert from "node:assert/strict";

import {
  DEFAULT_STATUS_COLOR,
  categoryBreakdown,
  countBy,
  statusColor,
} from "./dashboardStats";

void describe("statusColor", () => {
  void it("returns the themed colour for known statuses", () => {
    assert.strictEqual(statusColor("Seeding"), "var(--color-success, #27ae60)");
    assert.strictEqual(statusColor("Error"), "#c0392b");
  });

  void it("falls back to the default colour for unknown statuses", () => {
    assert.strictEqual(statusColor("Checking"), DEFAULT_STATUS_COLOR);
    assert.strictEqual(statusColor("constructor"), DEFAULT_STATUS_COLOR);
  });
});

void describe("countBy", () => {
  void it("counts items per key in first-seen order", () => {
    const counts = countBy(["a", "b", "a", "c", "a"], (s) => s);
    assert.deepStrictEqual(counts, { a: 3, b: 1, c: 1 });
    assert.deepStrictEqual(Object.keys(counts), ["a", "b", "c"]);
  });

  void it("returns an empty object for no items", () => {
    assert.deepStrictEqual(
      countBy([] as string[], (s) => s),
      {},
    );
  });
});

void describe("categoryBreakdown", () => {
  void it("groups by trimmed category, defaults blanks and sorts by size", () => {
    const result = categoryBreakdown([
      { category: "tv", totalSize: 10 },
      { category: " movies ", totalSize: 50 },
      { category: null, totalSize: 5 },
      { category: "", totalSize: 1 },
      { category: "tv", totalSize: 30 },
    ]);
    assert.deepStrictEqual(result, [
      { category: "movies", count: 1, totalBytes: 50 },
      { category: "tv", count: 2, totalBytes: 40 },
      { category: "Uncategorized", count: 2, totalBytes: 6 },
    ]);
  });
});
