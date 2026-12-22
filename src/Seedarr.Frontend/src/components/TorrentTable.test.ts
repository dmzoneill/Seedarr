import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
(globalThis as unknown as { React: typeof React }).React = React;
import { renderToStaticMarkup } from "react-dom/server";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import TorrentTable, {
  TorrentNameCell,
  TorrentProgressCell,
  TorrentStatusCell,
} from "./TorrentTable";
import TorrentGrid from "./TorrentGrid";
import type { DownloadHistoryEntry, Torrent } from "../api/types";

function createMockTorrent(overrides: Partial<Torrent> = {}): Torrent {
  return {
    id: 1,
    name: "Ubuntu.24.04.Desktop.iso",
    infoHash: "0123456789abcdef0123456789abcdef01234567",
    mediaTitle: "Ubuntu 24.04",
    status: "Downloading",
    progress: 0.65,
    totalSize: 4_500_000_000,
    downloadSpeed: 12_500_000,
    uploadSpeed: 1_200_000,
    uploaded: 500_000_000,
    downloaded: 2_925_000_000,
    sessionUploaded: 500_000_000,
    sessionDownloaded: 2_925_000_000,
    ratio: 0.17,
    seeders: 120,
    leechers: 15,
    trackerUrl: "udp://tracker.opentrackr.org:1337/announce",
    announceInterval: 1800,
    nextUpdate: 900,
    dateAdded: "2026-09-18T10:00:00Z",
    lastActive: "2026-09-20T09:00:00Z",
    creationDate: "2026-04-20T00:00:00Z",
    pieceCount: 1000,
    pieceLength: 4_500_000,
    priority: 1,
    uploadLimit: 0,
    downloadLimit: 0,
    isPrivate: false,
    superSeeding: false,
    sequentialDownload: false,
    forceStart: false,
    active: true,
    availability: 1.0,
    eta: 126,
    threshold: 0,
    smallTorrentLimit: 0,
    ...overrides,
  } as unknown as Torrent;
}

function createQueryClient(torrents: Torrent[] = []) {
  const qc = new QueryClient({
    defaultOptions: {
      queries: {
        retry: false,
      },
    },
  });
  qc.setQueryData(["torrents"], torrents);
  qc.setQueryData(["download-history"], []);
  qc.setQueryData(["arr-connections"], []);
  return qc;
}

void describe("TorrentTable Accessibility (Issue #349)", () => {
  void it("renders header select-all checkbox with accessible aria-label", () => {
    const torrent = createMockTorrent();
    const qc = createQueryClient([torrent]);

    const html = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(TorrentTable, {
          torrents: [torrent],
        }),
      ),
    );

    assert.ok(
      html.includes('aria-label="Select all torrents"'),
      'Header select-all checkbox must declare aria-label="Select all torrents"',
    );
  });

  void it('renders table rows with role="row", tabIndex=0, and correct aria-selected state', () => {
    const torrent1 = createMockTorrent({ id: 1, name: "Torrent 1" });
    const torrent2 = createMockTorrent({ id: 2, name: "Torrent 2" });
    const qc = createQueryClient([torrent1, torrent2]);

    // Selected by selectedTorrentId
    const htmlSelected1 = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(TorrentTable, {
          torrents: [torrent1, torrent2],
          selectedTorrentId: 1,
        }),
      ),
    );

    assert.ok(
      htmlSelected1.includes('role="row"'),
      'Table rows must render with role="row"',
    );
    assert.ok(
      htmlSelected1.includes('tabindex="0"'),
      'Table rows must render with tabindex="0"',
    );
    assert.ok(
      htmlSelected1.includes('aria-selected="true"'),
      'Selected row must declare aria-selected="true"',
    );
    assert.ok(
      htmlSelected1.includes('aria-selected="false"'),
      'Unselected row must declare aria-selected="false"',
    );

    // Selected by selectedIds set
    const htmlSelected2 = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(TorrentTable, {
          torrents: [torrent1, torrent2],
          selectedIds: new Set([2]),
        }),
      ),
    );

    assert.ok(
      htmlSelected2.includes('aria-selected="true"'),
      'Row selected via selectedIds must declare aria-selected="true"',
    );
  });

  void it("renders row checkboxes with accessible aria-label containing torrent name", () => {
    const torrent1 = createMockTorrent({
      id: 10,
      name: "ArchLinux-2026.09.iso",
    });
    const torrent2 = createMockTorrent({
      id: 20,
      name: "Fedora-Workstation-42.iso",
    });
    const qc = createQueryClient([torrent1, torrent2]);

    const html = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(TorrentTable, {
          torrents: [torrent1, torrent2],
        }),
      ),
    );

    assert.ok(
      html.includes('aria-label="Select ArchLinux-2026.09.iso"'),
      'Row checkbox must declare aria-label="Select ArchLinux-2026.09.iso"',
    );
    assert.ok(
      html.includes('aria-label="Select Fedora-Workstation-42.iso"'),
      'Row checkbox must declare aria-label="Select Fedora-Workstation-42.iso"',
    );
  });

  void it("handles keyboard events on table row: Space toggles selection, Enter activates torrent", () => {
    const torrent = createMockTorrent({
      id: 42,
      name: "Debian-13-netinst.iso",
    });
    const qc = createQueryClient([torrent]);

    interface CapturedProps {
      role?: unknown;
      tabIndex?: unknown;
      onKeyDown?: (e: { key: string; preventDefault: () => void; stopPropagation: () => void }) => void;
    }
    let capturedTrProps: CapturedProps | null = null;
    const origCreateElement = React.createElement;

    let toggledId: number | null = null;
    let selectedId: number | null | undefined = undefined;

    try {
      (React as unknown as Record<string, unknown>).createElement = function (
        type: unknown,
        props: CapturedProps | null | undefined,
        ...children: unknown[]
      ) {
        if (type === "tr" && props?.role === "row") {
          capturedTrProps = props;
        }
        return (origCreateElement as (...args: unknown[]) => React.ReactElement).apply(this, [type, props, ...children]);
      };

      renderToStaticMarkup(
        React.createElement(
          QueryClientProvider,
          { client: qc },
          React.createElement(TorrentTable, {
            torrents: [torrent],
            selectedTorrentId: null,
            onToggleSelect: (id: number) => {
              toggledId = id;
            },
            onSelectTorrent: (id: number | null) => {
              selectedId = id;
            },
          }),
        ),
      );
    } finally {
      (React as unknown as Record<string, unknown>).createElement = origCreateElement;
    }

    const rowProps = capturedTrProps as unknown as CapturedProps;
    assert.ok(rowProps, "Must capture row props");
    assert.strictEqual(rowProps.role, "row");
    assert.strictEqual(rowProps.tabIndex, 0);
    assert.strictEqual(typeof rowProps.onKeyDown, "function");

    // Space key: toggles selection
    let spacePrevented = false;
    let spaceStopped = false;
    rowProps.onKeyDown?.({
      key: " ",
      preventDefault: () => {
        spacePrevented = true;
      },
      stopPropagation: () => {
        spaceStopped = true;
      },
    });

    assert.strictEqual(
      toggledId,
      42,
      "Space key must toggle selection for torrent 42",
    );
    assert.ok(spacePrevented, "Space key must call preventDefault");
    assert.ok(spaceStopped, "Space key must call stopPropagation");

    // Enter key: activates torrent
    let enterPrevented = false;
    let enterStopped = false;
    rowProps.onKeyDown?.({
      key: "Enter",
      preventDefault: () => {
        enterPrevented = true;
      },
      stopPropagation: () => {
        enterStopped = true;
      },
    });

    assert.strictEqual(selectedId, 42, "Enter key must select torrent 42");
    assert.ok(enterPrevented, "Enter key must call preventDefault");
    assert.ok(enterStopped, "Enter key must call stopPropagation");

    // Other keys (e.g. Tab) should not trigger selection or activation
    toggledId = null;
    selectedId = undefined;
    rowProps.onKeyDown?.({
      key: "Tab",
      preventDefault: () => {},
      stopPropagation: () => {},
    });
    assert.strictEqual(
      toggledId,
      null,
      "Tab key must not trigger toggle select",
    );
    assert.strictEqual(
      selectedId,
      undefined,
      "Tab key must not trigger select",
    );
  });
});

void describe("TorrentGrid Accessibility (Issue #349)", () => {
  void it("shows an infinity symbol for perpetual download progress", () => {
    const torrent = createMockTorrent({
      perpetualDownload: true,
      progress: 1,
      status: "Seeding",
      downloadSpeed: 0,
    });
    const qc = createQueryClient([torrent]);

    const tableHtml = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(TorrentProgressCell, {
          torrentId: torrent.id,
          fallbackProgress: torrent.progress,
          fallbackStatus: torrent.status,
          fallbackRatio: torrent.ratio,
          perpetualDownload: torrent.perpetualDownload,
        }),
      ),
    );
    assert.ok(tableHtml.includes(">∞</span>"));
    assert.ok(tableHtml.includes("perpetual download"));
    assert.ok(!tableHtml.includes("100.0% downloaded"));

    const gridHtml = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(TorrentGrid, { torrents: [torrent] }),
      ),
    );
    assert.ok(gridHtml.includes("∞ (0.17)"));
    assert.ok(gridHtml.includes("perpetual download"));
    assert.ok(gridHtml.includes("Seeding ♾️"));

    const statusHtml = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(TorrentStatusCell, {
          torrentId: torrent.id,
          fallbackStatus: torrent.status,
          fallbackProgress: torrent.progress,
          perpetualDownload: torrent.perpetualDownload,
        }),
      ),
    );
    assert.ok(statusHtml.includes("Seeding ♾️"));

    const downloadingTorrent = createMockTorrent({
      status: "Seeding",
      perpetualDownload: true,
      progress: 0.4,
      downloadSpeed: 1_000_000,
      id: 2,
    });
    const downloadingQc = createQueryClient([downloadingTorrent]);
    const downloadingHtml = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: downloadingQc },
        React.createElement(TorrentStatusCell, {
          torrentId: downloadingTorrent.id,
          fallbackStatus: downloadingTorrent.status,
          fallbackProgress: downloadingTorrent.progress,
          fallbackDownloadSpeed: downloadingTorrent.downloadSpeed,
          perpetualDownload: downloadingTorrent.perpetualDownload,
        }),
      ),
    );
    assert.ok(downloadingHtml.includes("Downloading ♾️"));
  });

  void it('renders grid cards with role="button", tabIndex=0, and aria-selected', () => {
    const torrent1 = createMockTorrent({
      id: 1,
      name: "Ubuntu",
      mediaTitle: "Ubuntu Linux",
    });
    const torrent2 = createMockTorrent({
      id: 2,
      name: "Debian",
      mediaTitle: "Debian GNU/Linux",
    });
    const qc = createQueryClient([torrent1, torrent2]);

    const html = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(TorrentGrid, {
          torrents: [torrent1, torrent2],
          selectedTorrentId: 1,
        }),
      ),
    );

    assert.ok(
      html.includes('role="button"'),
      'Grid card must render with role="button"',
    );
    assert.ok(
      html.includes('tabindex="0"'),
      'Grid card must render with tabindex="0"',
    );
    assert.ok(
      html.includes('aria-selected="true"'),
      'Selected grid card must declare aria-selected="true"',
    );
    assert.ok(
      html.includes('aria-selected="false"'),
      'Unselected grid card must declare aria-selected="false"',
    );
  });

  void it("renders grid card checkbox with accessible aria-label using displayTitle", () => {
    const torrentWithMediaTitle = createMockTorrent({
      id: 10,
      name: "Big.Buck.Bunny.1080p.mkv",
      mediaTitle: "Big Buck Bunny",
    });
    const torrentWithoutMediaTitle = createMockTorrent({
      id: 20,
      name: "Free.Software.Manual.pdf",
      mediaTitle: undefined,
    });
    const qc = createQueryClient([
      torrentWithMediaTitle,
      torrentWithoutMediaTitle,
    ]);

    const html = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(TorrentGrid, {
          torrents: [torrentWithMediaTitle, torrentWithoutMediaTitle],
        }),
      ),
    );

    assert.ok(
      html.includes('aria-label="Select Big Buck Bunny"'),
      "Checkbox must use mediaTitle when available: Select Big Buck Bunny",
    );
    assert.ok(
      html.includes('aria-label="Select Free.Software.Manual.pdf"'),
      "Checkbox must fallback to name when mediaTitle is absent",
    );
  });

  void it("handles keyboard events on grid card: Space toggles selection, Enter selects torrent", () => {
    const torrent = createMockTorrent({
      id: 99,
      name: "OpenSUSE.iso",
      mediaTitle: "openSUSE Leap",
    });
    const qc = createQueryClient([torrent]);

    interface CapturedGridProps {
      role?: unknown;
      tabIndex?: unknown;
      onKeyDown?: (e: { key: string; preventDefault: () => void; stopPropagation: () => void }) => void;
    }
    let capturedCardProps: CapturedGridProps | null = null;
    const origCreateElement = React.createElement;

    let toggledId: number | null = null;
    let selectedId: number | null | undefined = undefined;

    try {
      (React as unknown as Record<string, unknown>).createElement = function (
        type: unknown,
        props: CapturedGridProps | null | undefined,
        ...children: unknown[]
      ) {
        if (type === "div" && props?.role === "button") {
          capturedCardProps = props;
        }
        return (origCreateElement as (...args: unknown[]) => React.ReactElement).apply(this, [type, props, ...children]);
      };

      renderToStaticMarkup(
        React.createElement(
          QueryClientProvider,
          { client: qc },
          React.createElement(TorrentGrid, {
            torrents: [torrent],
            selectedTorrentId: null,
            onToggleSelect: (id: number) => {
              toggledId = id;
            },
            onSelectTorrent: (id: number | null) => {
              selectedId = id;
            },
          }),
        ),
      );
    } finally {
      (React as unknown as Record<string, unknown>).createElement = origCreateElement;
    }

    const cardProps = capturedCardProps as unknown as CapturedGridProps;
    assert.ok(cardProps, "Must capture card props");
    assert.strictEqual(cardProps.role, "button");
    assert.strictEqual(cardProps.tabIndex, 0);
    assert.strictEqual(typeof cardProps.onKeyDown, "function");

    // Space key: toggles selection
    let spacePrevented = false;
    let spaceStopped = false;
    cardProps.onKeyDown?.({
      key: " ",
      preventDefault: () => {
        spacePrevented = true;
      },
      stopPropagation: () => {
        spaceStopped = true;
      },
    });

    assert.strictEqual(
      toggledId,
      99,
      "Space key must toggle selection for torrent 99",
    );
    assert.ok(spacePrevented, "Space key must call preventDefault");
    assert.ok(spaceStopped, "Space key must call stopPropagation");

    // Enter key: selects torrent
    let enterPrevented = false;
    let enterStopped = false;
    cardProps.onKeyDown?.({
      key: "Enter",
      preventDefault: () => {
        enterPrevented = true;
      },
      stopPropagation: () => {
        enterStopped = true;
      },
    });

    assert.strictEqual(selectedId, 99, "Enter key must select torrent 99");
    assert.ok(enterPrevented, "Enter key must call preventDefault");
    assert.ok(enterStopped, "Enter key must call stopPropagation");
  });
});

void describe("TorrentNameCell", () => {
  void it("renders the cleaned name above the raw torrent name", () => {
    const torrent = createMockTorrent({
      id: 7,
      name: "The.Matrix.1999.1080p.BluRay.x264-GROUP",
      mediaTitle: "The.Matrix.1999.1080p.BluRay.x264-GROUP",
      isPrivate: true,
    });
    const historyMatch = {
      id: 1,
      torrentId: 7,
      title: "The Matrix",
      infoHash: torrent.infoHash,
      metadata: { title: "The Matrix", year: 1999, mediaType: "movie" },
    } as DownloadHistoryEntry;

    const html = renderToStaticMarkup(
      React.createElement(TorrentNameCell, {
        torrent,
        historyMatch,
      }),
    );

    const cleanedMarker = html.indexOf('data-torrent-name-line="cleaned"');
    const rawMarker = html.indexOf('data-torrent-name-line="raw"');
    assert.ok(cleanedMarker >= 0, "Name column must mark the cleaned title as the first line");
    assert.ok(rawMarker >= 0, "Name column must mark the raw torrent name as the second line");
    assert.ok(
      cleanedMarker < rawMarker,
      "Cleaned title must appear above the raw torrent name",
    );
    const cleanedTextAt = html.indexOf(">The Matrix (1999)<");
    const rawTextAt = html.indexOf(">The.Matrix.1999.1080p.BluRay.x264-GROUP<");
    assert.ok(cleanedTextAt >= 0, "Name column must show the cleaned title");
    assert.ok(rawTextAt >= 0, "Name column must show the raw torrent name");
    assert.ok(
      cleanedTextAt < rawTextAt,
      "Visible cleaned title must come before the visible raw torrent name",
    );
    assert.ok(
      html.includes("Private (BEP 27)"),
      "Name column must show the private swarm badge",
    );
  });
});
