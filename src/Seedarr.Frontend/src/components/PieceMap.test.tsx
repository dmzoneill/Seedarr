import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
(globalThis as unknown as { React: typeof React }).React = React;
import { renderToStaticMarkup } from "react-dom/server";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import PieceMap, {
  calculateBlocks,
  calculatePieceStates,
  calculatePieceStats,
  NUM_BLOCKS,
  valueAt,
  binnedStatusColor,
  binnedRarityAverage,
} from "./PieceMap";

function createQueryClient() {
  return new QueryClient({
    defaultOptions: {
      queries: {
        retry: false,
      },
    },
  });
}

void describe("PieceMap: Prevent False 100% Verified Grid on Seeding (Issue #207)", () => {
  void describe("Block-level piece calculation (calculateBlocks)", () => {
    void it("when isSeeding is true but progress is 0.0, blocks are NOT marked complete", () => {
      const blocks = calculateBlocks(NUM_BLOCKS, 100, 0.0, true);
      const completeBlocks = blocks.filter((b) => b.status === "complete");

      assert.equal(completeBlocks.length, 0);
      assert.equal(blocks.length, NUM_BLOCKS);
      assert.ok(blocks.every((b) => b.status !== "complete"));
    });

    void it("when isSeeding is true but progress is 0.5, only blocks up to 50% are marked complete", () => {
      const blocks = calculateBlocks(NUM_BLOCKS, 100, 0.5, true);
      const completeBlocks = blocks.filter((b) => b.status === "complete");

      assert.equal(completeBlocks.length, NUM_BLOCKS * 0.5); // exactly 60 blocks
      for (const [i, block] of blocks.entries()) {
        if (i < 60) {
          assert.equal(block.status, "complete");
        } else {
          assert.notEqual(block.status, "complete");
        }
      }
    });

    void it("when progress is 1.0, all blocks are marked complete", () => {
      const blocks = calculateBlocks(NUM_BLOCKS, 100, 1.0, false);
      const completeBlocks = blocks.filter((b) => b.status === "complete");

      assert.equal(completeBlocks.length, NUM_BLOCKS);
      assert.ok(blocks.every((b) => b.status === "complete"));

      // Also when isSeeding is true
      const seedingBlocks = calculateBlocks(NUM_BLOCKS, 100, 1.0, true);
      assert.equal(
        seedingBlocks.filter((b) => b.status === "complete").length,
        NUM_BLOCKS,
      );
    });

    void it("default isSeeding does not force 100% complete when progress is 0", () => {
      const blocks = calculateBlocks(NUM_BLOCKS, 100, 0.0); // default isSeeding
      const completeBlocks = blocks.filter((b) => b.status === "complete");

      assert.equal(completeBlocks.length, 0);
    });

    void it("supports simplified signature calculateBlocks(progress, isSeeding)", () => {
      const zeroBlocks = calculateBlocks(0.0, true);
      assert.equal(zeroBlocks.filter((b) => b.status === "complete").length, 0);

      const halfBlocks = calculateBlocks(0.5, true);
      assert.equal(
        halfBlocks.filter((b) => b.status === "complete").length,
        NUM_BLOCKS * 0.5,
      );

      const fullBlocks = calculateBlocks(1.0, false);
      assert.equal(
        fullBlocks.filter((b) => b.status === "complete").length,
        NUM_BLOCKS,
      );

      const defaultBlocks = calculateBlocks(0.0);
      assert.equal(
        defaultBlocks.filter((b) => b.status === "complete").length,
        0,
      );
    });
  });

  void describe("Piece states simulation (calculatePieceStates)", () => {
    void it("when isSeeding is true but progress is 0.0, pieces are NOT marked complete", () => {
      const states = calculatePieceStates(100, 0.0, true);
      const verifiedCount = Array.from(states).filter((s) => s === 2).length;

      assert.equal(verifiedCount, 0);
      assert.equal(states.length, 100);
    });

    void it("when isSeeding is true but progress is 0.5, only 50% of pieces are marked complete", () => {
      const states = calculatePieceStates(100, 0.5, true);
      const verifiedCount = Array.from(states).filter((s) => s === 2).length;

      assert.equal(verifiedCount, 50);
      for (const state of states.slice(0, 50)) {
        assert.equal(state, 2);
      }
      for (const state of states.slice(50, 100)) {
        assert.notEqual(state, 2);
      }
    });

    void it("when progress is 1.0, all pieces are marked complete", () => {
      const states = calculatePieceStates(100, 1.0, false);
      const verifiedCount = Array.from(states).filter((s) => s === 2).length;

      assert.equal(verifiedCount, 100);
      assert.ok(Array.from(states).every((s) => s === 2));
    });

    void it("default isSeeding (false) does not force complete pieces when progress is 0", () => {
      const states = calculatePieceStates(100, 0.0);
      const verifiedCount = Array.from(states).filter((s) => s === 2).length;

      assert.equal(verifiedCount, 0);
    });
  });

  void describe("Piece stats calculation (calculatePieceStats)", () => {
    void it("correctly reflects completeCount, remainingCount, and verifiedPercent", () => {
      const statesZero = calculatePieceStates(100, 0.0, true);
      const statsZero = calculatePieceStats(statesZero, 100, 0.0);
      assert.equal(statsZero.completeCount, 0);
      assert.equal(statsZero.remainingCount, 100);
      assert.equal(statsZero.verifiedPercent, "0.0");

      const statesHalf = calculatePieceStates(100, 0.5, true);
      const statsHalf = calculatePieceStats(statesHalf, 100, 0.5);
      assert.equal(statsHalf.completeCount, 50);
      assert.equal(statsHalf.remainingCount, 50);
      assert.equal(statsHalf.verifiedPercent, "50.0");

      const statesFull = calculatePieceStates(100, 1.0, false);
      const statsFull = calculatePieceStats(statesFull, 100, 1.0);
      assert.equal(statsFull.completeCount, 100);
      assert.equal(statsFull.remainingCount, 0);
      assert.equal(statsFull.verifiedPercent, "100.0");
    });
  });

  void describe("PieceMap Component DOM rendering", () => {
    void it("renders progressbar and badge matching progress 0.0 even if isSeeding is passed true", () => {
      const qc = createQueryClient();
      const html = renderToStaticMarkup(
        React.createElement(
          QueryClientProvider,
          { client: qc },
          React.createElement(PieceMap, {
            pieceCount: 100,
            pieceLength: 262144,
            progress: 0.0,
            isSeeding: true,
          }),
        ),
      );

      assert.ok(html.includes("0.0% Verified"));
      assert.ok(html.includes('aria-valuenow="0"'));
      assert.ok(html.includes("0 / 100 Complete"));
      assert.ok(!html.includes("100 / 100 Complete"));
    });

    void it("renders progressbar and badge matching 100% when progress is 1.0", () => {
      const qc = createQueryClient();
      const html = renderToStaticMarkup(
        React.createElement(
          QueryClientProvider,
          { client: qc },
          React.createElement(PieceMap, {
            pieceCount: 100,
            pieceLength: 262144,
            progress: 1.0,
            isSeeding: true,
          }),
        ),
      );

      assert.ok(html.includes("100.0% Verified"));
      assert.ok(html.includes('aria-valuenow="100"'));
      assert.ok(html.includes("100 / 100 Complete"));
    });
  });
});

void describe("valueAt", () => {
  void it("reads in-range values from Uint8Array and Uint16Array", () => {
    assert.strictEqual(valueAt(new Uint8Array([4, 5, 6]), 1), 5);
    assert.strictEqual(valueAt(new Uint16Array([300, 65535]), 0), 300);
  });

  void it("returns undefined for out-of-range indices like bracket access", () => {
    const arr = new Uint8Array([1, 2]);
    assert.strictEqual(valueAt(arr, 2), undefined);
    assert.strictEqual(valueAt(arr, -1), undefined);
    assert.strictEqual(valueAt(new Uint8Array(0), 0), undefined);
  });
});

void describe("calculatePieceStats edge cases", () => {
  void it("counts each state and treats indices beyond the array as missing", () => {
    const stats = calculatePieceStats(new Uint8Array([2, 1, 3, 0]), 6, 0.25);
    assert.strictEqual(stats.verified, 1);
    assert.strictEqual(stats.inFlight, 1);
    assert.strictEqual(stats.corrupted, 1);
    assert.strictEqual(stats.missing, 3);
    assert.strictEqual(stats.remainingCount, 5);
  });
});

void describe("calculatePieceStates fallback", () => {
  void it("marks completed, in-flight and missing pieces from progress", () => {
    const states = calculatePieceStates(4, 0.3, false);
    assert.deepStrictEqual(Array.from(states), [2, 1, 0, 0]);
  });
});

void describe("binnedStatusColor", () => {
  const states = new Uint8Array([2, 2, 1, 0, 3, 2, 2, 2, 0, 0, 2, 0]);
  void it("prioritises corrupted, then fully verified, then in-flight", () => {
    assert.strictEqual(binnedStatusColor(states, 3, 4), "#e74c3c");
    assert.strictEqual(binnedStatusColor(states, 5, 7), "#27ae60");
    assert.strictEqual(binnedStatusColor(states, 1, 3), "#c8a84e");
  });

  void it("shades partially verified spans and falls back to missing", () => {
    assert.strictEqual(binnedStatusColor(states, 9, 10), "#1e824c");
    assert.strictEqual(binnedStatusColor(states, 9, 11), "#1a5336");
    assert.strictEqual(binnedStatusColor(states, 8, 9), "#282520");
  });
});

void describe("binnedRarityAverage", () => {
  void it("returns the rounded mean availability of the span", () => {
    const rarity = new Uint16Array([1, 2, 4, 0, 9]);
    assert.strictEqual(binnedRarityAverage(rarity, 0, 2), 2);
    assert.strictEqual(binnedRarityAverage(rarity, 3, 4), 5);
    assert.strictEqual(binnedRarityAverage(rarity, 4, 4), 9);
  });
});
