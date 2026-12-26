import { describe, it } from "node:test";
import assert from "node:assert/strict";

import { ownValue } from "./ownValue";

void describe("ownValue", () => {
  void it("returns own values by numeric or string key", () => {
    const record: Record<number, { progress: number }> = {
      7: { progress: 0.5 },
    };
    assert.deepStrictEqual(ownValue(record, 7), { progress: 0.5 });
    assert.deepStrictEqual(ownValue(record, "7"), { progress: 0.5 });
  });

  void it("returns undefined for missing keys", () => {
    const record: Record<number, number> = { 1: 10 };
    assert.strictEqual(ownValue(record, 2), undefined);
  });

  void it("ignores inherited prototype properties", () => {
    const record: Record<string, number> = {};
    assert.strictEqual(ownValue(record, "constructor"), undefined);
    assert.strictEqual(ownValue(record, "toString"), undefined);
  });
});
