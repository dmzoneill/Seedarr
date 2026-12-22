import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import {
  effectiveTelemetry,
  TorrentBandwidthSparkline,
} from "./TorrentBandwidthSparkline";
import { useTorrentStore } from "../stores/useTorrentStore";

void describe("TorrentBandwidthSparkline", () => {
  void it("uses fallback speeds when telemetry is stale", () => {
    const result = effectiveTelemetry(
      { uploadSpeed: 900, downloadSpeed: 1800, lastUpdated: Date.now() - 60_000 },
      125,
      250,
    );

    assert.deepEqual(result, { upload: 125, download: 250, animate: false });
  });

  void it("uses active telemetry and enables animation for non-zero speeds", () => {
    const result = effectiveTelemetry(
      { uploadSpeed: 900, downloadSpeed: 1800, status: "Downloading", lastUpdated: Date.now() },
      125,
      250,
    );

    assert.deepEqual(result, {
      upload: 900,
      download: 1800,
      status: "Downloading",
      animate: true,
    });
  });

  void it("suppresses speeds and animation for paused telemetry", () => {
    const result = effectiveTelemetry(
      { uploadSpeed: 900, downloadSpeed: 1800, status: "Paused", lastUpdated: Date.now() },
      125,
      250,
    );

    assert.deepEqual(result, {
      upload: 0,
      download: 0,
      status: "Paused",
      animate: false,
    });
  });

  void it("renders an accessible SSR label and optional visible values without DOM APIs", () => {
    const previousTelemetry = useTorrentStore.getState().telemetry;
    useTorrentStore.setState({
      telemetry: {
        42: { uploadSpeed: 1024, downloadSpeed: 2048, status: "Downloading", lastUpdated: Date.now() },
      },
    });

    try {
      const html = renderToStaticMarkup(
        React.createElement(TorrentBandwidthSparkline, {
          torrentId: 42,
          fallbackUploadSpeed: 1024,
          fallbackDownloadSpeed: 2048,
          showValues: true,
          ariaLabel: "Torrent bandwidth: upload 1 KiB/s, download 2 KiB/s",
        }),
      );

      assert.match(html, /role="img"/);
      assert.match(html, /aria-label="Torrent bandwidth: upload 1 KiB\/s, download 2 KiB\/s"/);
      assert.match(html, /aria-hidden="true"/);
      assert.match(html, /<canvas/);
      assert.match(html, /↓ 2\.0 KB\/s/);
      assert.match(html, /↑ 1\.0 KB\/s/);
    } finally {
      useTorrentStore.setState({ telemetry: previousTelemetry });
    }
  });
});
