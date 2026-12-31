import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { MemoryRouter } from "react-router";
import type { SeedingConfig } from "../../api/types";
import { selectionAfterSelectAll, useTorrentIndexState } from "./useTorrentIndexState";

void describe("selectionAfterSelectAll", () => {
  void it("selects the requested ids when the current selection merely has the same size", () => {
    const next = selectionAfterSelectAll(new Set([4, 5, 6]), [1, 2, 3]);
    assert.deepEqual([...next].sort((a, b) => a - b), [1, 2, 3]);
  });

  void it("selects the full visible set when only some members are selected", () => {
    const next = selectionAfterSelectAll(new Set([1, 2]), [1, 2, 3]);
    assert.deepEqual([...next].sort((a, b) => a - b), [1, 2, 3]);
  });

  void it("clears a selection that is exactly the requested membership", () => {
    const next = selectionAfterSelectAll(new Set([1, 2, 3]), [1, 2, 3]);
    assert.equal(next.size, 0);
  });

  void it("removes only the requested members and keeps ids outside the list", () => {
    const next = selectionAfterSelectAll(new Set([1, 2, 3, 9]), [1, 2, 3]);
    assert.deepEqual([...next], [9]);
  });

  void it("clears when the requested list is empty", () => {
    const next = selectionAfterSelectAll(new Set([1, 2]), []);
    assert.equal(next.size, 0);
  });
});

const baseConfig: SeedingConfig = {
  id: 1,
  maxUploadSpeedKbps: 100,
  maxDownloadSpeedKbps: 300,
  alternativeSpeedEnabled: false,
  altUploadSpeedKbps: 0,
  altDownloadSpeedKbps: 0,
  globalSeedRatioLimit: 1,
  uploadDistributionAlgorithm: "default",
  uploadDistributionSpreadPercentage: 0,
  uploadRedistributionMode: "default",
  uploadCustomIntervalMinutes: 0,
  uploadStoppedMinPercentage: 0,
  uploadStoppedMaxPercentage: 0,
  downloadDistributionAlgorithm: "default",
  downloadDistributionSpreadPercentage: 0,
  downloadRedistributionMode: "default",
  downloadCustomIntervalMinutes: 0,
  downloadStoppedMinPercentage: 0,
  downloadStoppedMaxPercentage: 0,
  speedVariationMin: 0,
  speedVariationMax: 0,
};

async function runSpeedAdjustment(
  config: SeedingConfig | undefined,
  field: "maxUploadSpeedKbps" | "maxDownloadSpeedKbps",
  factor: number,
): Promise<unknown[]> {
  const storageDescriptor = Object.getOwnPropertyDescriptor(globalThis, "localStorage");
  const fetchDescriptor = Object.getOwnPropertyDescriptor(globalThis, "fetch");
  const saved: unknown[] = [];
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  Object.defineProperty(globalThis, "localStorage", {
    configurable: true,
    value: { getItem: () => null, setItem: () => {}, removeItem: () => {} },
  });
  Object.defineProperty(globalThis, "fetch", {
    configurable: true,
    writable: true,
    value: async (_input: RequestInfo | URL, init?: RequestInit) => {
      if (init?.method === "PUT" && typeof init.body === "string") {
        saved.push(JSON.parse(init.body));
        return new Response(init.body, { status: 200, headers: { "content-type": "application/json" } });
      }
      return new Response(JSON.stringify(config ?? null), {
        status: 200,
        headers: { "content-type": "application/json" },
      });
    },
  });
  try {
    if (config) qc.setQueryData(["config", "seeding"], config);
    let adjust: ReturnType<typeof useTorrentIndexState>["adjustSpeed"] | undefined;
    const Probe = () => {
      adjust = useTorrentIndexState().adjustSpeed;
      return null;
    };
    renderToStaticMarkup(
      React.createElement(
        MemoryRouter,
        null,
        React.createElement(QueryClientProvider, { client: qc }, React.createElement(Probe)),
      ),
    );
    assert.ok(adjust);
    adjust(field, factor);
    await new Promise((resolve) => setTimeout(resolve, 20));
    return saved;
  } finally {
    qc.clear();
    if (storageDescriptor) Object.defineProperty(globalThis, "localStorage", storageDescriptor);
    else Reflect.deleteProperty(globalThis, "localStorage");
    if (fetchDescriptor) Object.defineProperty(globalThis, "fetch", fetchDescriptor);
    else Reflect.deleteProperty(globalThis, "fetch");
  }
}

void describe("useTorrentIndexState speed adjustment", () => {
  const cases: {
    name: string;
    upload: number;
    download: number;
    field: "maxUploadSpeedKbps" | "maxDownloadSpeedKbps";
    factor: number;
    expected: number;
  }[] = [
    {
      name: "doubles a positive upload limit",
      upload: 100,
      download: 300,
      field: "maxUploadSpeedKbps",
      factor: 2,
      expected: 200,
    },
    {
      name: "halves a positive download limit",
      upload: 100,
      download: 300,
      field: "maxDownloadSpeedKbps",
      factor: 0.5,
      expected: 150,
    },
    {
      name: "uses the upload fallback for zero",
      upload: 0,
      download: 300,
      field: "maxUploadSpeedKbps",
      factor: 2,
      expected: 1250,
    },
    {
      name: "uses the download fallback for zero",
      upload: 100,
      download: 0,
      field: "maxDownloadSpeedKbps",
      factor: 2,
      expected: 2500,
    },
    {
      name: "uses the upload fallback for a negative limit",
      upload: -1,
      download: 300,
      field: "maxUploadSpeedKbps",
      factor: 0.5,
      expected: 313,
    },
    {
      name: "uses the download fallback for a negative limit",
      upload: 100,
      download: -1,
      field: "maxDownloadSpeedKbps",
      factor: 0.5,
      expected: 625,
    },
    {
      name: "keeps the adjusted limit at least one",
      upload: 1,
      download: 300,
      field: "maxUploadSpeedKbps",
      factor: 0.1,
      expected: 1,
    },
  ];

  for (const c of cases) {
    void it(c.name, async () => {
      const result = await runSpeedAdjustment(
        { ...baseConfig, maxUploadSpeedKbps: c.upload, maxDownloadSpeedKbps: c.download },
        c.field,
        c.factor,
      );
      const expected: SeedingConfig = {
        ...baseConfig,
        maxUploadSpeedKbps: c.field === "maxUploadSpeedKbps" ? c.expected : c.upload,
        maxDownloadSpeedKbps: c.field === "maxDownloadSpeedKbps" ? c.expected : c.download,
      };
      assert.deepEqual(result, [expected]);
    });
  }

  void it("does not save anything when the seeding configuration is missing", async () => {
    assert.deepEqual(await runSpeedAdjustment(undefined, "maxUploadSpeedKbps", 2), []);
  });
});
