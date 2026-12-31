import { describe, it } from "node:test";
import assert from "node:assert/strict";
import type { Torrent } from "../api/types";
import {
  resetDownloadSimulation,
  setPerpetualDownload,
  setSimulatedDownloadSpeed,
} from "./downloadSimulation";

const torrent = { id: 7, name: "test", perpetualDownload: true, simulatedDownloadSpeed: 2048 } as Torrent;

void describe("download simulation updates", () => {
  void it("sets a positive override without mutating the torrent", () => {
    const result = setSimulatedDownloadSpeed(torrent, 4096);
    assert.equal(result.simulatedDownloadSpeed, 4096);
    assert.equal(torrent.simulatedDownloadSpeed, 2048);
  });

  void it("clears an override when configured at zero", () => {
    assert.equal(setSimulatedDownloadSpeed(torrent, 0).simulatedDownloadSpeed, null);
  });

  void it("toggles perpetual mode", () => {
    assert.equal(setPerpetualDownload(torrent, false).perpetualDownload, false);
  });

  void it("resets both simulation settings", () => {
    const result = resetDownloadSimulation(torrent);
    assert.equal(result.perpetualDownload, false);
    assert.equal(result.simulatedDownloadSpeed, null);
  });
});
