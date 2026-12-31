import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
(globalThis as unknown as { React: typeof React }).React = React;
import { renderToStaticMarkup } from "react-dom/server";
import {
  HubConnectionBuilder,
  HubConnectionState,
  type HubConnection,
} from "@microsoft/signalr";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { apiClient } from "../api/client";
import {
  getSignalRConnection,
  useSignalR,
  type StateSnapshot,
} from "../api/signalr";
import type { Torrent } from "../api/types";
import TorrentTable, { TorrentNameCell } from "./TorrentTable";
import {
  isHandledByNamedEvent,
  EVENT_INVALIDATION_MAP,
  RECONNECT_QUERY_KEYS,
} from "./SignalRProvider";

void describe("SignalRProvider: isHandledByNamedEvent", () => {
  void it("returns true for messages with dedicated named event handlers to prevent duplicate invalidation", () => {
    // Torrent events
    assert.equal(isHandledByNamedEvent("Torrent"), true);
    assert.equal(isHandledByNamedEvent("Torrents"), true);
    assert.equal(isHandledByNamedEvent("TorrentAdded"), true);
    assert.equal(isHandledByNamedEvent("TorrentUpdated"), true);
    assert.equal(isHandledByNamedEvent("TorrentDeleted"), true);

    // Seeding events
    assert.equal(isHandledByNamedEvent("Seeding"), true);
    assert.equal(isHandledByNamedEvent("SeedingStatsUpdated"), true);

    // Health events
    assert.equal(isHandledByNamedEvent("Health"), true);
    assert.equal(isHandledByNamedEvent("HealthCheckCompleted"), true);

    // Command and System events
    assert.equal(isHandledByNamedEvent("Command"), true);
    assert.equal(isHandledByNamedEvent("CommandStarted"), true);
    assert.equal(isHandledByNamedEvent("CommandCompleted"), true);
    assert.equal(isHandledByNamedEvent("CommandFailed"), true);
    assert.equal(isHandledByNamedEvent("System"), true);

    // Task events
    assert.equal(isHandledByNamedEvent("Task"), true);
    assert.equal(isHandledByNamedEvent("TaskStarted"), true);
    assert.equal(isHandledByNamedEvent("TaskCompleted"), true);
    assert.equal(isHandledByNamedEvent("TaskFailed"), true);

    // Automation events
    assert.equal(isHandledByNamedEvent("Automation"), true);
    assert.equal(isHandledByNamedEvent("AutomationExecuted"), true);
    assert.equal(isHandledByNamedEvent("AutomationTriggerEvaluated"), true);

    // Tracker events
    assert.equal(isHandledByNamedEvent("TrackerUpdated"), true);
    assert.equal(isHandledByNamedEvent("TrackerAnnounced"), true);
  });

  void it("returns false for generic messages that are NOT dispatched via named events", () => {
    assert.equal(isHandledByNamedEvent("Tracker"), false);
    assert.equal(isHandledByNamedEvent("Category"), false);
    assert.equal(isHandledByNamedEvent("Tag"), false);
    assert.equal(isHandledByNamedEvent(undefined), false);
    assert.equal(isHandledByNamedEvent(""), false);
  });
});

void describe("SignalRProvider: configuration maps", () => {
  void it("EVENT_INVALIDATION_MAP includes invalidations for all primary domain events", () => {
    assert.ok(EVENT_INVALIDATION_MAP.TorrentAdded);
    assert.ok(EVENT_INVALIDATION_MAP.TorrentUpdated);
    assert.ok(EVENT_INVALIDATION_MAP.TorrentDeleted);
    assert.ok(EVENT_INVALIDATION_MAP.SeedingStatsUpdated);
    assert.ok(EVENT_INVALIDATION_MAP.HealthCheckCompleted);
    assert.ok(EVENT_INVALIDATION_MAP.TrackerUpdated);
    assert.ok(EVENT_INVALIDATION_MAP.TrackerAnnounced);
    assert.ok(EVENT_INVALIDATION_MAP.TaskFailed);
    assert.ok(EVENT_INVALIDATION_MAP.CommandFailed);

    const commandFailedKeys = EVENT_INVALIDATION_MAP.CommandFailed.map((k) =>
      k.join("/"),
    );
    assert.ok(commandFailedKeys.includes("system/commands"));
    assert.ok(commandFailedKeys.includes("system/status"));

    const taskFailedKeys = EVENT_INVALIDATION_MAP.TaskFailed.map((k) =>
      k.join("/"),
    );
    assert.ok(taskFailedKeys.includes("system/tasks"));
    assert.ok(taskFailedKeys.includes("system/status"));

    // Membership changes still refresh the list and tracker matrix.
    const torrentAddedKeys = EVENT_INVALIDATION_MAP.TorrentAdded.map((k) =>
      k.join("/"),
    );
    assert.ok(torrentAddedKeys.includes("torrents"));
    assert.ok(torrentAddedKeys.includes("trackerboost"));

    // Progress ticks must not refetch the full list or the tracker matrix.
    assert.deepEqual(EVENT_INVALIDATION_MAP.TorrentUpdated, []);
    assert.deepEqual(EVENT_INVALIDATION_MAP.torrent_updated, []);
    assert.deepEqual(EVENT_INVALIDATION_MAP.torrentUpdated, []);

    // Deletes patch the list in place. Do not refetch GET /torrent per row.
    assert.deepEqual(EVENT_INVALIDATION_MAP.TorrentDeleted, [["trackerboost"]]);
    assert.deepEqual(EVENT_INVALIDATION_MAP.torrent_deleted, [["trackerboost"]]);
    assert.deepEqual(EVENT_INVALIDATION_MAP.torrentDeleted, [["trackerboost"]]);

    // Ensure 1Hz seeding tick events ONLY invalidate seeding stats and NOT torrents
    const seedingKeys = EVENT_INVALIDATION_MAP.SeedingStatsUpdated.map((k) =>
      k.join("/"),
    );
    assert.ok(seedingKeys.includes("seeding/stats"));
    assert.equal(seedingKeys.includes("torrents"), false);
  });

  void it("RECONNECT_QUERY_KEYS includes essential caches for reconnect resynchronization", () => {
    const keyStrings = RECONNECT_QUERY_KEYS.map((k) => k.join("/"));
    assert.ok(keyStrings.includes("torrents"));
    assert.ok(keyStrings.includes("seeding/stats"));
    assert.ok(keyStrings.includes("health"));
    assert.ok(keyStrings.includes("trackerboost"));
    assert.ok(keyStrings.includes("categories"));
    assert.ok(keyStrings.includes("tags"));
  });
});

void describe("SignalR reconnect without a cached torrent list", () => {
  void it("loads full torrents so the table sorts correctly by Queue #", async () => {
    const qc = new QueryClient({
      defaultOptions: { queries: { retry: false, gcTime: Infinity } },
    });
    const full = [
      { id: 9, name: "ReconnectAlpha", sortOrder: 1 },
      { id: 3, name: "ReconnectBravo", sortOrder: 2 },
      { id: 5, name: "ReconnectGamma", sortOrder: 0 },
    ].map(
      (t) =>
        ({
          ...t,
          infoHash: String(t.id).repeat(40),
          status: "Downloading",
          progress: 0.5,
          totalSize: 1000,
          downloadSpeed: 100,
          uploadSpeed: 50,
          uploaded: 100,
          downloaded: 500,
          ratio: 0.2,
          seeders: 1,
          leechers: 1,
          eta: 30,
          active: true,
          dateAdded: "2026-09-18T10:00:00Z",
        }) as unknown as Torrent,
    );
    const snapshot: StateSnapshot = {
      torrents: full.map((t) => ({
        id: t.id,
        name: t.name,
        status: t.status,
        progress: t.progress,
        downloadSpeed: t.downloadSpeed,
        uploadSpeed: t.uploadSpeed,
        eta: t.eta,
        size: t.totalSize,
        totalSize: t.totalSize,
        active: t.active,
      })),
      downloadSpeed: 300,
      uploadSpeed: 150,
      timestampUtc: "2026-09-18T10:00:00Z",
    };

    let reconnect: (() => Promise<void>) | undefined;
    let cleanup: (() => void) | undefined;
    const connection = {
      state: HubConnectionState.Connected,
      on: () => undefined,
      onreconnecting: () => undefined,
      onreconnected: (callback: () => void) => {
        reconnect = () => {
          callback();
          return Promise.resolve();
        };
      },
      onclose: () => undefined,
      invoke: () => Promise.resolve(snapshot),
    } as unknown as HubConnection;
    const originalBuild = Object.getOwnPropertyDescriptor(
      HubConnectionBuilder.prototype,
      "build",
    );
    assert.ok(originalBuild);
    Object.defineProperty(HubConnectionBuilder.prototype, "build", {
      ...originalBuild,
      value: () => connection,
    });
    try {
      getSignalRConnection();
    } finally {
      Object.defineProperty(HubConnectionBuilder.prototype, "build", originalBuild);
    }
    const originalGet = Object.getOwnPropertyDescriptor(apiClient, "get");
    const internals = (
      React as unknown as {
        __CLIENT_INTERNALS_DO_NOT_USE_OR_WARN_USERS_THEY_CANNOT_UPGRADE: {
          H: unknown;
        };
      }
    ).__CLIENT_INTERNALS_DO_NOT_USE_OR_WARN_USERS_THEY_CANNOT_UPGRADE;
    const originalDispatcher = internals.H;
    try {
      apiClient.get = (<T>(endpoint: string): Promise<T> => {
        if (endpoint === "/torrent") {
          return Promise.resolve(full as T);
        }
        return Promise.reject(new Error("Unexpected request: " + endpoint));
      }) as typeof apiClient.get;

      internals.H = {
        useState: (initial: unknown) => [initial, () => undefined],
        useRef: (current: unknown) => ({ current }),
        useEffect: (effect: () => () => void) => {
          cleanup = effect();
        },
      };
      const ReconnectHarness = () => {
        useSignalR(qc);
        return null;
      };
      ReconnectHarness();
      internals.H = originalDispatcher;

      assert.equal(qc.getQueryData(["torrents"]), undefined);
      assert.ok(reconnect);
      await reconnect();
      // The reconnect callback starts reconciliation without returning its promise.
      for (
        let attempt = 0;
        attempt < 100 &&
        (qc.getQueryData(["torrents"]) === undefined ||
          qc.isFetching({ queryKey: ["torrents"] }) > 0);
        attempt++
      ) {
        await new Promise((resolve) => setTimeout(resolve, 5));
      }

      const order: string[] = [];
      const nameCell = TorrentNameCell as unknown as {
        type: (props: { torrent: Torrent }) => React.ReactNode;
      };
      const originalNameCell = nameCell.type;
      try {
        nameCell.type = (props) => {
          order.push(props.torrent.name);
          return originalNameCell(props);
        };
        renderToStaticMarkup(
          React.createElement(
            QueryClientProvider,
            { client: qc },
            React.createElement(TorrentTable, {
              torrents: qc.getQueryData<Torrent[]>(["torrents"]),
              sortKey: "queuePosition",
              sortAsc: true,
              visibleColumns: new Set(["name"]),
            }),
          ),
        );
      } finally {
        nameCell.type = originalNameCell;
      }
      assert.deepEqual(order, [
        "ReconnectGamma",
        "ReconnectAlpha",
        "ReconnectBravo",
      ]);
      assert.deepEqual(qc.getQueryData(["torrents"]), full);
    } finally {
      internals.H = originalDispatcher;
      cleanup?.();
      if (originalGet) {
        Object.defineProperty(apiClient, "get", originalGet);
      } else {
        Reflect.deleteProperty(apiClient, "get");
      }
      qc.clear();
    }
  });
});
