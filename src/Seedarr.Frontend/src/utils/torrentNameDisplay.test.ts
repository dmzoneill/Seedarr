import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  formatMediaDisplayTitle,
  getTorrentNameDisplay,
} from "./torrentNameDisplay";

void describe("formatMediaDisplayTitle", () => {
  void it("appends the year in parentheses", () => {
    assert.equal(formatMediaDisplayTitle("Shogun", 2024), "Shogun (2024)");
  });

  void it("does not duplicate a year already in parentheses", () => {
    assert.equal(
      formatMediaDisplayTitle("Paradise (2025)", 2025),
      "Paradise (2025)",
    );
  });

  void it("converts a trailing bare year into parentheses", () => {
    assert.equal(
      formatMediaDisplayTitle("Fullmetal Alchemist 2003", 2003),
      "Fullmetal Alchemist (2003)",
    );
  });
});

void describe("getTorrentNameDisplay", () => {
  void it("puts the cleaned title above the raw torrent name", () => {
    const result = getTorrentNameDisplay(
      {
        name: "Shogun.S01.COMPLETE.1080p.AMZN.WEB-DL.DDP5.1.H.264-NTb[TGx]",
        mediaTitle: "Shogun.S01.COMPLETE.1080p.AMZN.WEB-DL.DDP5.1.H.264-NTb[TGx]",
        year: 2024,
      },
      {
        title: "Shogun.S01.COMPLETE.1080p.AMZN.WEB-DL.DDP5.1.H.264-NTb[TGx]",
        metadata: { title: "Shogun", year: 2024 },
      },
    );

    assert.equal(result.cleanedName, "Shogun (2024)");
    assert.equal(
      result.rawName,
      "Shogun.S01.COMPLETE.1080p.AMZN.WEB-DL.DDP5.1.H.264-NTb[TGx]",
    );
  });

  void it("uses torrent.name as the raw line even if history title differs", () => {
    const result = getTorrentNameDisplay(
      {
        name: "The.Matrix.1999.1080p.BluRay.x264-GROUP",
        mediaTitle: "The Matrix",
        year: 1999,
      },
      {
        title: "The Matrix",
        metadata: { title: "The Matrix", year: 1999 },
      },
    );

    assert.equal(result.cleanedName, "The Matrix (1999)");
    assert.equal(result.rawName, "The.Matrix.1999.1080p.BluRay.x264-GROUP");
  });

  void it("keeps the torrent name when no media title is matched", () => {
    const result = getTorrentNameDisplay({
      name: "Ubuntu.24.04.Desktop.iso",
      mediaTitle: "Ubuntu.24.04.Desktop.iso",
      year: null,
    });

    assert.equal(result.cleanedName, "Ubuntu.24.04.Desktop.iso");
    assert.equal(result.rawName, undefined);
  });

  void it("does not replace Clayface with a near-miss media title", () => {
    const result = getTorrentNameDisplay({
      name: "Clayface 2026 1080p REPACK WEB-DL AAC5 1 H 264-DUDU",
      mediaTitle: "Copyface",
      year: 2025,
    });

    assert.equal(
      result.cleanedName,
      "Clayface 2026 1080p REPACK WEB-DL AAC5 1 H 264-DUDU",
    );
    assert.equal(result.rawName, undefined);
  });

  void it("does not treat a copied mediaTitle as a sanitized film name", () => {
    const result = getTorrentNameDisplay({
      name: "House of Guinness S01E02 REPACK 1080p WEB h264-ETHEL",
      mediaTitle: "House of Guinness S01E02 REPACK 1080p WEB h264-ETHEL",
      year: 2025,
    });

    assert.equal(
      result.cleanedName,
      "House of Guinness S01E02 REPACK 1080p WEB h264-ETHEL",
    );
    assert.equal(result.rawName, undefined);
  });
});
