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
