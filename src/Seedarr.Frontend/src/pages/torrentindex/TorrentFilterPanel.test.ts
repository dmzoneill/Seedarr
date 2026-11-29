import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { TorrentFilterPanel } from "./TorrentFilterPanel";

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
    const html = renderPanel();
    assert.equal(html.includes("Swarm Type"), false);
    assert.equal(html.includes("Private (BEP 27)"), false);
    assert.equal(html.includes("Public Swarm"), false);
  });

  void it("shows public and private swarm filters with counts", () => {
    const html = renderPanel({
      selectedPrivacy: "All",
      onSelectPrivacy: () => {},
      privacyCounts: { All: 3, Private: 1, Public: 2 },
    });
    assert.ok(html.includes("Swarm Type"), "swarm type section header");
    assert.ok(html.includes("All Swarms"), "all swarms option");
    assert.ok(html.includes("Private (BEP 27)"), "private swarm option");
    assert.ok(html.includes("Public Swarm"), "public swarm option");
    assert.ok(
      html.includes('filter-panel-count">1</span>'),
      "private count",
    );
    assert.ok(
      html.includes('filter-panel-count">2</span>'),
      "public count",
    );
  });

  void it("marks the selected swarm type as active", () => {
    const html = renderPanel({
      selectedPrivacy: "Private",
      onSelectPrivacy: () => {},
      privacyCounts: { All: 3, Private: 1, Public: 2 },
    });
    assert.ok(
      html.includes('filter-panel-item active') && html.includes("Private (BEP 27)"),
      "private option is active",
    );
  });
});
