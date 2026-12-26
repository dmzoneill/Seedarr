import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { TorrentToolbar } from "./TorrentToolbar";
import type { SeedingConfig } from "../../api/types";

(globalThis as unknown as { React: typeof React }).React = React;

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      retry: false,
    },
  },
});

function renderToolbar(props: React.ComponentProps<typeof TorrentToolbar>) {
  return renderToStaticMarkup(
    React.createElement(
      QueryClientProvider,
      { client: queryClient },
      React.createElement(TorrentToolbar, props),
    ),
  );
}

void describe("TorrentToolbar accessibility attributes", () => {
  const mockSeedingConfig: Partial<SeedingConfig> = {
    maxUploadSpeedKbps: 1024,
    maxDownloadSpeedKbps: 2048,
  };

  const defaultProps = {
    count: 10,
    totalUploadSpeed: 512,
    totalDownloadSpeed: 1024,
    seedingConfig: mockSeedingConfig as SeedingConfig,
    adjustSpeed: () => {},
    filter: "",
    onFilterChange: () => {},
    viewMode: "table" as const,
    onViewModeChange: () => {},
    onAddTorrent: () => {},
    onStartAll: () => {},
    onStopAll: () => {},
    selectedCount: 0,
    bulkPending: false,
    onBulkStart: () => {},
    onBulkStop: () => {},
    onBulkDelete: () => {},
    onBulkClear: () => {},
  };

  void it("renders speed adjustment buttons with descriptive aria-label attributes and limit labels", () => {
    const markup = renderToolbar(defaultProps);

    assert.ok(
      markup.includes("UL Limit:"),
      "Upload limit label must be rendered",
    );
    assert.ok(
      markup.includes("DL Limit:"),
      "Download limit label must be rendered",
    );
    assert.ok(
      !markup.includes("UL: 512") && !markup.includes("UL: 512 B/s"),
      "Live upload speed must not be rendered in toolbar",
    );
    assert.ok(
      markup.includes('aria-label="Double upload speed limit"'),
      "Double upload speed button must have descriptive aria-label",
    );
    assert.ok(
      markup.includes('aria-label="Halve upload speed limit"'),
      "Halve upload speed button must have descriptive aria-label",
    );
    assert.ok(
      markup.includes('aria-label="Double download speed limit"'),
      "Double download speed button must have descriptive aria-label",
    );
    assert.ok(
      markup.includes('aria-label="Halve download speed limit"'),
      "Halve download speed button must have descriptive aria-label",
    );
  });

  void it("renders filter search input with accessible aria-label", () => {
    const markup = renderToolbar(defaultProps);

    assert.ok(
      markup.includes('aria-label="Filter torrents"') ||
        markup.includes('aria-label="Filter torrents..."'),
      "Filter input must have accessible aria-label",
    );
    assert.ok(
      markup.includes('class="search-input"'),
      "Search input element must be rendered",
    );
  });

  void it("reflects correct aria-pressed state on view mode toggle buttons for table mode", () => {
    const markup = renderToolbar({
      ...defaultProps,
      viewMode: "table",
    });

    // Table view button should be aria-pressed=true, Grid view button aria-pressed=false
    assert.ok(
      markup.includes('title="Table view" aria-pressed="true"') ||
        markup.includes('aria-pressed="true" title="Table view"') ||
        (markup.includes('title="Table view"') &&
          markup.includes('aria-pressed="true"')),
      "Table view button should have aria-pressed=true",
    );
    assert.ok(
      markup.includes('title="Grid view" aria-pressed="false"') ||
        markup.includes('aria-pressed="false" title="Grid view"') ||
        (markup.includes('title="Grid view"') &&
          markup.includes('aria-pressed="false"')),
      "Grid view button should have aria-pressed=false",
    );
  });

  void it("reflects correct aria-pressed state on view mode toggle buttons for grid mode", () => {
    const markup = renderToolbar({
      ...defaultProps,
      viewMode: "grid",
    });

    // In grid mode: Grid view button aria-pressed=true, Table view button aria-pressed=false
    const tableMatch = markup.match(/<button[^>]*title="Table view"[^>]*>/);
    assert.ok(tableMatch, "Table button found");
    assert.ok(
      tableMatch[0].includes('aria-pressed="false"'),
      "Table button should be aria-pressed=false",
    );

    const gridMatch = markup.match(/<button[^>]*title="Grid view"[^>]*>/);
    assert.ok(gridMatch, "Grid button found");
    assert.ok(
      gridMatch[0].includes('aria-pressed="true"'),
      "Grid button should be aria-pressed=true",
    );
  });

  void it("renders bulk tag assignment and removal buttons when selectedCount > 0", () => {
    const markup = renderToolbar({
      ...defaultProps,
      selectedCount: 3,
      onBulkAddTags: () => {},
      onBulkRemoveTags: () => {},
    });

    assert.ok(
      markup.includes("bulk-add-tags-btn"),
      "Assign tags button must be rendered in bulk actions",
    );
    assert.ok(
      markup.includes("bulk-remove-tags-btn"),
      "Remove tags button must be rendered in bulk actions",
    );
    assert.ok(
      markup.includes("Assign Tags"),
      "Assign Tags text should be present",
    );
    assert.ok(
      markup.includes("Remove Tags"),
      "Remove Tags text should be present",
    );
  });

  void it("does not render bulk Force Recheck button", () => {
    const markup = renderToolbar({
      ...defaultProps,
      selectedCount: 2,
    });

    assert.ok(
      !markup.includes("bulk-recheck-btn"),
      "Force Recheck button must not be rendered in bulk actions",
    );
  });
});
