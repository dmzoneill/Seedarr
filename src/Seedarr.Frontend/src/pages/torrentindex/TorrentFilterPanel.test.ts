import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { TorrentFilterPanel } from "./TorrentFilterPanel";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { ToastProvider } from "../../context/ToastContext";
import { ModalProvider } from "../../components/ModalProvider";
import { FolderBrowserModal } from "../../components/FolderBrowserModal";

(globalThis as unknown as { React: typeof React }).React = React;

function renderPanel(
  props: Partial<React.ComponentProps<typeof TorrentFilterPanel>> = {},
) {
  return renderToStaticMarkup(
    React.createElement(TorrentFilterPanel, {
      selectedState: "All",
      onSelectState: () => {},
      selectedTracker: "All",
      onSelectTracker: () => {},
      stateCounts: { All: 3, Seeding: 2, Stopped: 1, Queued: 0, Error: 0 },
      trackerGroups: [],
      count: 3,
      ...props,
    }),
  );
}

void describe("TorrentFilterPanel swarm type", () => {
  void it("hides swarm type until privacy handlers are provided", () => {
    const markup = renderPanel();
    assert.equal(markup.includes("Swarm Type"), false);
    assert.equal(markup.includes("Private Swarm"), false);
    assert.equal(markup.includes("Public Swarm"), false);
  });

  void it("shows public and private swarm filters with counts", () => {
    const markup = renderPanel({
      selectedPrivacy: "All",
      onSelectPrivacy: () => {},
      privacyCounts: { All: 3, Private: 1, Public: 2 },
    });
    assert.ok(markup.includes("Swarm Type"), "swarm type section header");
    assert.ok(markup.includes("All Swarms"), "all swarms option");
    assert.ok(markup.includes("Private Swarm"), "private swarm option");
    assert.ok(markup.includes("Public Swarm"), "public swarm option");
    assert.ok(
      /filter-panel-count">1<\/span>/.test(markup),
      "private count",
    );
    assert.ok(
      /filter-panel-count">2<\/span>/.test(markup),
      "public count",
    );
  });

  void it("marks the selected swarm type as active", () => {
    const markup = renderPanel({
      selectedPrivacy: "Private",
      onSelectPrivacy: () => {},
      privacyCounts: { All: 3, Private: 1, Public: 2 },
    });
    assert.ok(
      markup.includes('filter-panel-item active') && markup.includes("Private Swarm"),
      "private option is active",
    );
  });
});

void describe("TorrentFilterPanel state counts and icons", () => {
  function stateCountsIn(markup: string) {
    return [...markup.matchAll(/filter-panel-count">([^<]*)<\/span>/g)].map(
      (m) => m[1],
    );
  }

  void it("shows each state count and falls back to 0 when a count is missing", () => {
    const markup = renderPanel({
      stateCounts: { All: 3, Seeding: 2, Stopped: 1, Queued: 0 },
    });
    // All, Downloading, Seeding, Stopped, Queued, Error
    assert.deepEqual(stateCountsIn(markup).slice(0, 6), [
      "3",
      "0",
      "2",
      "1",
      "0",
      "0",
    ]);
  });

  void it("renders an icon for every state filter", () => {
    const markup = renderPanel();
    const labels = [
      ...markup.matchAll(/filter-panel-label">([\s\S]*?)<\/span>/g),
    ];
    assert.equal(labels.length >= 6, true);
    const withSvg = labels.filter((m) => m[1].includes("viewBox")).length;
    assert.equal(withSvg >= 6, true);
  });

  void it("shows 0 for every state when the counts object is empty", () => {
    const markup = renderPanel({ stateCounts: {} });
    assert.deepEqual(stateCountsIn(markup).slice(0, 6), [
      "0",
      "0",
      "0",
      "0",
      "0",
      "0",
    ]);
  });
});

void describe("FolderBrowserModal breadcrumbs", () => {
  function crumbsFor(initialPath: string) {
    const qc = new QueryClient({
      defaultOptions: { queries: { retry: false } },
    });
    const html = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: qc },
        React.createElement(
          ToastProvider,
          null,
          React.createElement(
            ModalProvider,
            null,
            React.createElement(FolderBrowserModal, {
              isOpen: true,
              initialPath,
              onSelect: () => {},
              onClose: () => {},
            }),
          ),
        ),
      ),
    );
    const crumbs: string[][] = [];
    let cursor = 0;
    while (cursor < html.length) {
      const titleAt = html.indexOf('title="', cursor);
      if (titleAt < 0) break;
      const titleStart = titleAt + 'title="'.length;
      const titleEnd = html.indexOf('"', titleStart);
      const textStart = html.indexOf(">", titleEnd) + 1;
      const textEnd = html.indexOf("<", textStart);
      const name = html.slice(textStart, textEnd);
      const path = html.slice(titleStart, titleEnd);
      if (name !== "⬆ Up" && name !== "+ New Folder") {
        crumbs.push([name, path]);
      }
      cursor = textEnd;
    }
    return crumbs;
  }

  void it("splits a Windows path into breadcrumb names and paths", async () => {
    assert.deepEqual(crumbsFor("C:\\Users\\David\\Downloads"), [
      ["C:", "C:\\"],
      ["Users", "C:\\Users"],
      ["David", "C:\\Users\\David"],
      ["Downloads", "C:\\Users\\David\\Downloads"],
    ]);
  });

  void it("treats forward slashes in a drive path as separators", async () => {
    assert.deepEqual(crumbsFor("D:/Media/Films"), [
      ["D:", "D:\\"],
      ["Media", "D:\\Media"],
      ["Films", "D:\\Media\\Films"],
    ]);
  });

  void it("splits a Unix path and keeps the root crumb", async () => {
    assert.deepEqual(crumbsFor("/downloads/tv/Show"), [
      ["/", "/"],
      ["downloads", "/downloads"],
      ["tv", "/downloads/tv"],
      ["Show", "/downloads/tv/Show"],
    ]);
  });

  void it("shows only the root crumb for /", async () => {
    assert.deepEqual(crumbsFor("/"), [["/", "/"]]);
  });
});
