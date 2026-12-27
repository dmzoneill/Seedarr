import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  buildSeriesPosterIndex,
  resolveTorrentPoster,
  seriesKeyFromRelease,
} from "./seriesPoster";
import type { DownloadHistoryEntry } from "../api/types";

void describe("series posters", () => {
  void it("uses the series poster for later episodes that have no artwork of their own", () => {
    const history = [
      {
        id: 1,
        title: "The Great Indian Kapil Show",
        metadata: {
          mediaType: "series",
          title: "The Great Indian Kapil Show",
          posterUrl: "https://artworks.thetvdb.com/kapil.jpg",
        },
      },
      {
        id: 2,
        title: "The Great Indian Kapil Show S05E08 1080p WEB h264-EDITH",
        metadata: { title: "The Great Indian Kapil Show S05E08 1080p WEB h264-EDITH" },
      },
    ] as DownloadHistoryEntry[];

    const index = buildSeriesPosterIndex(history);
    assert.equal(
      seriesKeyFromRelease(history[1].title),
      "the great indian kapil show",
    );
    assert.equal(
      resolveTorrentPoster(
        { name: history[1].title, posterUrl: null },
        history[1].metadata?.posterUrl,
        index,
      ),
      "https://artworks.thetvdb.com/kapil.jpg",
    );
  });

  void it("matches siblings when the series title has punctuation or a year", () => {
    const cases = [
      ["Grey's Anatomy", "Greys.Anatomy.S21E05.1080p.WEB.h264-GROUP"],
      ["Tracker (2024)", "Tracker.2024.S01E03.1080p.WEB.h264-GROUP"],
      [
        "Star Trek: Starfleet Academy",
        "Star.Trek.Starfleet.Academy.S01E02.1080p.WEB.h264-GROUP",
      ],
    ] as const;

    for (const [seriesTitle, releaseTitle] of cases) {
      const index = buildSeriesPosterIndex([
        {
          id: 1,
          title: seriesTitle,
          metadata: {
            mediaType: "series",
            title: seriesTitle,
            posterUrl: "https://artworks.thetvdb.com/series.jpg",
          },
        },
      ] as DownloadHistoryEntry[]);

      assert.equal(
        resolveTorrentPoster({ name: releaseTitle, posterUrl: null }, null, index),
        "https://artworks.thetvdb.com/series.jpg",
        seriesTitle,
      );
    }
  });

  void it("does not borrow a series poster for a movie release", () => {
    const index = buildSeriesPosterIndex([
      {
        id: 1,
        title: "Dune",
        metadata: {
          mediaType: "series",
          title: "Dune",
          posterUrl: "https://example.com/dune-series.jpg",
        },
      },
    ] as DownloadHistoryEntry[]);

    assert.equal(
      resolveTorrentPoster(
        { name: "Dune Part Two 2024 2160p UHD Remux", posterUrl: null },
        null,
        index,
      ),
      undefined,
    );
  });
});

void describe("seriesKeyFromRelease edge cases", () => {
  void it("reads episode and season markers with common separators", () => {
    assert.equal(seriesKeyFromRelease("Show.Name.S01E02.1080p"), "show name");
    assert.equal(seriesKeyFromRelease("Show Name S05E08 1080p"), "show name");
    assert.equal(seriesKeyFromRelease("Show_Name_S1E2"), "show name");
    assert.equal(seriesKeyFromRelease("Show-Name-S01"), "show name");
    assert.equal(seriesKeyFromRelease("Show.Name.Season.01.1080p"), "show name");
    assert.equal(seriesKeyFromRelease("Show Name Season 2"), "show name");
    assert.equal(seriesKeyFromRelease("show.name.s01e02"), "show name");
  });

  void it("returns null when there is no episode or season marker", () => {
    assert.equal(seriesKeyFromRelease("Dune Part Two 2024 2160p"), null);
    assert.equal(seriesKeyFromRelease("Show.S01E"), null);
    assert.equal(seriesKeyFromRelease(".S01"), null);
    assert.equal(seriesKeyFromRelease(null), null);
    assert.equal(seriesKeyFromRelease(undefined), null);
    assert.equal(seriesKeyFromRelease("   "), null);
  });

  void it("keeps the text before a repeated separator run", () => {
    assert.equal(seriesKeyFromRelease("Show.Name..S01E02"), "show name");
    assert.equal(seriesKeyFromRelease("Show.Name.S01E1234"), "show name");
  });
});

