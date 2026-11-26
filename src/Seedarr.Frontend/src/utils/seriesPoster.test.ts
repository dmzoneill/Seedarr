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
