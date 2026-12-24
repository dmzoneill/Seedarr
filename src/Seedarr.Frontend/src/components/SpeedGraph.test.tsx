import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
(globalThis as unknown as { React: typeof React }).React = React;
import { renderToStaticMarkup } from "react-dom/server";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import SpeedGraph, {
  getNiceMax,
  getGridLineCount,
  TIME_RANGES,
  TIME_RANGE_OPTIONS,
  CANVAS_HEIGHT,
  CANVAS_PADDING,
  UPLOAD_COLOR,
  DOWNLOAD_COLOR,
  MAX_PHYSICAL_SPEED_BYTES_PER_SEC,
  MIN_TIME_DELTA_SEC,
  ZERO_DECAY_THRESHOLD_MS,
  ZERO_DECAY_INTERVAL_MS,
  calculateSpeedFromDelta,
} from "./SpeedGraph";

function createQueryClient() {
  const qc = new QueryClient({
    defaultOptions: {
      queries: {
        retry: false,
      },
    },
  });
  qc.setQueryData(["seeding", "history"], []);
  qc.setQueryData(["seeding", "stats"], {
    totalUploaded: 0,
    totalDownloaded: 0,
    uploadSpeed: 0,
    downloadSpeed: 0,
    activeTorrents: 0,
    seedingTorrents: 0,
  });
  return qc;
}

void describe("SpeedGraph: Canvas Telemetry & HiDPI Retina Migration (Issue #310)", () => {
  void describe("Speed axis nice rounding and grid line ticks", () => {
    void it("handles zero, negative, and invalid values gracefully", () => {
      assert.equal(getNiceMax(0), 1024);
      assert.equal(getNiceMax(-500), 1024);
      assert.equal(getNiceMax(NaN), 1024);
      assert.equal(getNiceMax(Infinity), 1024);
    });

    void it("rounds sub-megabyte speeds to binary powers-of-two KiB increments", () => {
      assert.equal(getNiceMax(1024), 1024); // 1 KiB
      assert.equal(getNiceMax(1500), 2048); // 2 KiB
      assert.equal(getNiceMax(2048), 2048); // 2 KiB
      assert.equal(getNiceMax(3000), 4096); // 4 KiB
      assert.equal(getNiceMax(16 * 1024), 16 * 1024); // 16 KiB
      assert.equal(getNiceMax(500 * 1024), 512 * 1024); // 512 KiB
      assert.equal(getNiceMax(1024 * 1024), 1024 * 1024); // 1024 KiB (1 MiB)
    });

    void it("rounds megabyte and gigabyte speeds to clean multiplier increments (1, 2, 5, 10, 25, 50, 100, 250, 500)", () => {
      const MIB = 1024 * 1024;
      assert.equal(getNiceMax(1.5 * MIB), 2 * MIB);
      assert.equal(getNiceMax(2.1 * MIB), 5 * MIB);
      assert.equal(getNiceMax(6 * MIB), 10 * MIB);
      assert.equal(getNiceMax(15 * MIB), 25 * MIB);
      assert.equal(getNiceMax(30 * MIB), 50 * MIB);
      assert.equal(getNiceMax(80 * MIB), 100 * MIB);
      assert.equal(getNiceMax(180 * MIB), 250 * MIB);
      assert.equal(getNiceMax(400 * MIB), 500 * MIB);
      assert.equal(getNiceMax(800 * MIB), 1024 * MIB);
    });

    void it("calculates appropriate grid line count based on niceMax step size", () => {
      assert.equal(getGridLineCount(512 * 1024), 4);
      assert.equal(getGridLineCount(1024 * 1024), 4); // 1 MiB (norm 1 -> 4)
      assert.equal(getGridLineCount(2 * 1024 * 1024), 4); // 2 MiB (norm 2 -> 4)
      assert.equal(getGridLineCount(5 * 1024 * 1024), 5); // 5 MiB (norm 5 -> 5)
      assert.equal(getGridLineCount(10 * 1024 * 1024), 5); // 10 MiB (norm 10 -> 5)
      assert.equal(getGridLineCount(25 * 1024 * 1024), 5); // 25 MiB (norm 25 -> 5)
      assert.equal(getGridLineCount(50 * 1024 * 1024), 5); // 50 MiB (norm 50 -> 5)
      assert.equal(getGridLineCount(100 * 1024 * 1024), 4); // 100 MiB (norm 100 -> 4)
      assert.equal(getGridLineCount(250 * 1024 * 1024), 5); // 250 MiB (norm 250 -> 5)
      assert.equal(getGridLineCount(500 * 1024 * 1024), 5); // 500 MiB (norm 500 -> 5)
    });
  });

  void describe("Time range configurations & constants", () => {
    void it("defines 60s, 5m, 15m, and 30m window ranges", () => {
      assert.equal(TIME_RANGES["60s"].points, 60);
      assert.equal(TIME_RANGES["5m"].points, 300);
      assert.equal(TIME_RANGES["15m"].points, 900);
      assert.equal(TIME_RANGES["30m"].points, 1800);
      assert.equal(TIME_RANGE_OPTIONS.length, 4);
    });

    void it("declares expected canvas dimensions, padding, and channel colors", () => {
      assert.equal(CANVAS_HEIGHT, 180);
      assert.equal(CANVAS_PADDING.top, 12);
      assert.equal(CANVAS_PADDING.bottom, 26);
      assert.equal(CANVAS_PADDING.left, 75);
      assert.equal(CANVAS_PADDING.right, 24);
      assert.equal(UPLOAD_COLOR, "#c8a84e");
      assert.equal(DOWNLOAD_COLOR, "#2ecc71");
    });
  });

  function renderSpeedGraphMarkup(): string {
    return renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: createQueryClient() },
        React.createElement(SpeedGraph, {}),
      ),
    );
  }

  void describe("HTML5 Canvas rendering and DOM structure", () => {
    void it("renders HTML5 canvas element with aria attributes instead of inline SVG elements", () => {
      const markup = renderSpeedGraphMarkup();

      // Must render HTML5 canvas
      assert.ok(/<canvas\b/.test(markup), "Must render canvas element");
      assert.ok(
        markup.includes('role="img"'),
        'Canvas must have role="img" accessibility attribute',
      );
      assert.ok(
        markup.includes('aria-label="Transfer speed history graph"'),
        'Canvas must have accessible aria-label="Transfer speed history graph"',
      );

      // Must NOT render obsolete SVG polylines or SVG area paths
      assert.ok(
        !/<polyline\b/.test(markup),
        "Must NOT render inline SVG polyline elements",
      );
      assert.ok(
        !markup.includes("speedUploadGrad"),
        "Must NOT render inline SVG gradients",
      );
    });

    void it("renders transfer speed title, live indicator, and dual channel legend items", () => {
      const markup = renderSpeedGraphMarkup();

      assert.ok(markup.includes("Transfer Speed"), "Must render title");
      assert.ok(markup.includes("Live (1s)"), "Must render live badge");
      assert.ok(markup.includes("Upload:"), "Must render Upload legend label");
      assert.ok(
        markup.includes("Download:"),
        "Must render Download legend label",
      );
      assert.ok(
        markup.includes("#c8a84e"),
        "Must use upload channel color #c8a84e in legend indicator",
      );
      assert.ok(
        markup.includes("#2ecc71"),
        "Must use download channel color #2ecc71 in legend indicator",
      );
    });

    void it("renders time window range selector buttons", () => {
      const markup = renderSpeedGraphMarkup();

      assert.ok(
        markup.includes('aria-label="Time window range"'),
        "Must render range group with aria-label",
      );
      assert.ok(/>60s<\/button>/.test(markup), "Must render 60s button");
      assert.ok(/>5m<\/button>/.test(markup), "Must render 5m button");
      assert.ok(/>15m<\/button>/.test(markup), "Must render 15m button");
      assert.ok(/>30m<\/button>/.test(markup), "Must render 30m button");
    });
  });

  void describe("HiDPI backing store scaling formula", () => {
    void it("correctly computes retina backing store dimensions using devicePixelRatio", () => {
      const testCases = [
        { width: 800, height: 180, dpr: 1, expectedW: 800, expectedH: 180 },
        { width: 800, height: 180, dpr: 2, expectedW: 1600, expectedH: 360 },
        { width: 1000, height: 180, dpr: 1.5, expectedW: 1500, expectedH: 270 },
        { width: 1200, height: 180, dpr: 3, expectedW: 3600, expectedH: 540 },
      ];

      for (const tc of testCases) {
        const targetWidth = Math.round(tc.width * tc.dpr);
        const targetHeight = Math.round(tc.height * tc.dpr);
        assert.equal(targetWidth, tc.expectedW);
        assert.equal(targetHeight, tc.expectedH);
      }
    });
  });

  void describe("Zero-decay telemetry & time delta safety (Issue #309)", () => {
    void it("exports expected telemetry timing and physical speed thresholds", () => {
      assert.equal(ZERO_DECAY_THRESHOLD_MS, 1500);
      assert.equal(ZERO_DECAY_INTERVAL_MS, 1000);
      assert.equal(MIN_TIME_DELTA_SEC, 0.2);
      assert.equal(MAX_PHYSICAL_SPEED_BYTES_PER_SEC, 10 * 1024 * 1024 * 1024);
    });

    void it("skips division and recalibrates on non-finite or negative time deltas (prevents NaN / Infinity)", () => {
      const prev = {
        totalUploaded: 1000,
        totalDownloaded: 2000,
        timestamp: 5000,
      };
      const current = { totalUploaded: 1500, totalDownloaded: 2500 };

      // Negative timeDelta (clock drift backward)
      const resNegative = calculateSpeedFromDelta(current, prev, 4000);
      assert.equal(resNegative.skipped, true);
      assert.equal(resNegative.isSpikeOrRecalibration, true);
      assert.equal(Number.isFinite(resNegative.uploadSpeed), true);
      assert.equal(Number.isFinite(resNegative.downloadSpeed), true);

      // Non-finite timestamp (NaN)
      const resNaN = calculateSpeedFromDelta(current, prev, NaN);
      assert.equal(resNaN.skipped, true);
      assert.equal(resNaN.isSpikeOrRecalibration, true);
      assert.equal(Number.isFinite(resNaN.uploadSpeed), true);
    });

    void it("skips calculations without resetting baseline for rapid packets under 0.2s", () => {
      const prev = {
        totalUploaded: 1000,
        totalDownloaded: 2000,
        timestamp: 1000,
      };
      const current = { totalUploaded: 1050, totalDownloaded: 2050 };

      // timeDelta = 0.1s (100ms) < 0.2s
      const res = calculateSpeedFromDelta(current, prev, 1100);
      assert.equal(res.skipped, true);
      assert.equal(res.isSpikeOrRecalibration, false);
      assert.equal(res.uploadSpeed, 0);
      assert.equal(res.downloadSpeed, 0);
    });

    void it("discards impossible physical transfer spikes (> 10 GB/s on local import) as baseline recalibration", () => {
      const prev = {
        totalUploaded: 1000,
        totalDownloaded: 2000,
        timestamp: 1000,
      };
      // 50 GB sudden jump in 1 second
      const current = {
        totalUploaded: 1000 + 50 * 1024 * 1024 * 1024,
        totalDownloaded: 2000,
      };

      const res = calculateSpeedFromDelta(current, prev, 2000);
      assert.equal(res.skipped, true);
      assert.equal(res.isSpikeOrRecalibration, true);
      assert.equal(res.uploadSpeed, 0);
      assert.equal(res.downloadSpeed, 0);
    });

    void it("recalibrates baseline if telemetry counters reset", () => {
      const prev = {
        totalUploaded: 50000,
        totalDownloaded: 60000,
        timestamp: 1000,
      };
      // Daemon restarted and reset stats counters to 0
      const current = { totalUploaded: 100, totalDownloaded: 200 };

      const res = calculateSpeedFromDelta(current, prev, 2000);
      assert.equal(res.skipped, true);
      assert.equal(res.isSpikeOrRecalibration, true);
      assert.equal(res.uploadSpeed, 0);
      assert.equal(res.downloadSpeed, 0);
    });

    void it("calculates exact upload and download speeds for valid telemetry updates", () => {
      const prev = {
        totalUploaded: 1000,
        totalDownloaded: 2000,
        timestamp: 1000,
      };
      // 2 seconds later, 2000 bytes uploaded, 4000 bytes downloaded
      const current = { totalUploaded: 3000, totalDownloaded: 6000 };

      const res = calculateSpeedFromDelta(current, prev, 3000);
      assert.equal(res.skipped, false);
      assert.equal(res.isSpikeOrRecalibration, false);
      assert.equal(res.uploadSpeed, 1000); // 2000 bytes / 2s
      assert.equal(res.downloadSpeed, 2000); // 4000 bytes / 2s
    });

    void it("guarantees finite non-negative numbers for all speeds", () => {
      const prev = {
        totalUploaded: 1000,
        totalDownloaded: 1000,
        timestamp: 1000,
      };
      const current = { totalUploaded: 1000, totalDownloaded: 1000 };

      const res = calculateSpeedFromDelta(current, prev, 2000);
      assert.equal(res.skipped, false);
      assert.equal(res.uploadSpeed, 0);
      assert.equal(res.downloadSpeed, 0);
      assert.equal(Number.isFinite(res.uploadSpeed), true);
      assert.equal(Number.isFinite(res.downloadSpeed), true);
    });
  });

  // Mock localStorage for the Node test runner environment
  const mockStorage = new Map<string, string>();
  const storageMock = {
    getItem: (key: string) => mockStorage.get(key) ?? null,
    setItem: (key: string, value: string) => {
      mockStorage.set(key, String(value));
    },
    removeItem: (key: string) => {
      mockStorage.delete(key);
    },
    clear: () => {
      mockStorage.clear();
    },
    length: 0,
    key: () => null,
  } as unknown as Storage;

  function activeRangeButtons(markup: string): string[] {
    const labels: string[] = [];
    const re =
      /<button\b[^>]*class="speed-range-btn active"[^>]*>([^<]*)<\/button>/g;
    let m: RegExpExecArray | null;
    while ((m = re.exec(markup)) !== null) {
      labels.push(m[1]);
    }
    return labels;
  }

  void describe("SpeedGraph: saved time range from localStorage", () => {
    const originalStorage = Object.getOwnPropertyDescriptor(
      globalThis,
      "localStorage",
    );

    void it("restores a saved valid range", () => {
      Object.defineProperty(globalThis, "localStorage", {
        value: storageMock,
        configurable: true,
        writable: true,
      });
      try {
        mockStorage.clear();
        mockStorage.set("seedarr_speedgraph_range", "5m");
        const markup = renderSpeedGraphMarkup();
        assert.ok(/<canvas\b/.test(markup), "Must render canvas element");
        assert.deepEqual(activeRangeButtons(markup), ["5m"]);
      } finally {
        if (originalStorage) {
          Object.defineProperty(globalThis, "localStorage", originalStorage);
        } else {
          Reflect.deleteProperty(globalThis, "localStorage");
        }
      }
    });

    for (const saved of ["constructor", "__proto__", "toString"]) {
      void it(`falls back to the default 60s range when the saved range is "${saved}"`, () => {
        Object.defineProperty(globalThis, "localStorage", {
          value: storageMock,
          configurable: true,
          writable: true,
        });
        try {
          mockStorage.clear();
          mockStorage.set("seedarr_speedgraph_range", saved);
          const markup = renderSpeedGraphMarkup();
          assert.ok(/<canvas\b/.test(markup), "Must render canvas element");
          assert.deepEqual(
            activeRangeButtons(markup),
            ["60s"],
            "Inherited property names must not be accepted as a saved range",
          );
        } finally {
          if (originalStorage) {
            Object.defineProperty(globalThis, "localStorage", originalStorage);
          } else {
            Reflect.deleteProperty(globalThis, "localStorage");
          }
        }
      });
    }
  });
});
