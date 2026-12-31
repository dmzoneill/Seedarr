import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import Activity from "./Activity";
import * as SharedSettings from "./settings/shared";
import SystemNetwork from "./SystemNetwork";
import { apiClient } from "../api/client";
import type { NetworkDiagnostics, PortMapping } from "../api/types";

(globalThis as unknown as { React: typeof React }).React = React;

function seedQueryError(
  queryClient: QueryClient,
  queryKey: readonly unknown[],
  message: string,
) {
  const query = queryClient.getQueryCache().build(queryClient, {
    queryKey,
    queryFn: () => Promise.reject(new Error(message)),
  });
  query.setState({
    status: "error",
    fetchStatus: "idle",
    error: new Error(message),
    data: undefined,
  });
}

void describe("Activity torrent load errors", () => {
  void it("shows a torrent failure instead of a live zero peer count", () => {
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: { retry: false, retryOnMount: false },
      },
    });
    seedQueryError(queryClient, ["torrents"], "GET /torrent failed");

    const markup = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: queryClient },
        React.createElement(Activity),
      ),
    );

    assert.ok(
      markup.includes("Failed to load torrents."),
      "Activity must surface useTorrents isError",
    );
    assert.ok(markup.includes('role="alert"'));
    assert.ok(
      markup.includes(">—<"),
      "Peer count must not render as a successful zero when torrents failed to load",
    );
  });

  void it("shows seeding stats and speed history failures instead of zero charts", () => {
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: { retry: false, retryOnMount: false },
      },
    });
    queryClient.setQueryData(["torrents"], []);
    seedQueryError(queryClient, ["seeding", "stats"], "stats failed");
    seedQueryError(queryClient, ["seeding", "history"], "history failed");

    const markup = renderToStaticMarkup(
      React.createElement(
        QueryClientProvider,
        { client: queryClient },
        React.createElement(Activity),
      ),
    );

    assert.ok(markup.includes("Failed to load seeding stats."));
    assert.ok(markup.includes("Failed to load speed history."));
    assert.equal(markup.includes("Failed to load torrents."), false);
    assert.ok(markup.includes(">—<"));
  });
});

void describe("Shared settings inputs with missing values", () => {
  const onChange = () => {};

  void it("renders text values and displays an empty input for undefined text", () => {
    for (const value of [undefined, "", "example"]) {
      const markup = renderToStaticMarkup(
        React.createElement(SharedSettings.TextInput, { label: "Name", value, onChange }),
      );
      const expected = value === undefined ? "" : value;
      assert.equal(markup.includes('value="' + expected + '"'), true);
    }
  });

  void it("renders numeric values, including zero, and displays empty input for missing numbers", () => {
    for (const value of [null, undefined, Number.NaN, 0, 42]) {
      const markup = renderToStaticMarkup(
        React.createElement(SharedSettings.NumberInput, { label: "Count", value, onChange }),
      );
      const expected = value === 0 ? "0" : value === 42 ? "42" : "";
      assert.equal(markup.includes('value="' + expected + '"'), true);
    }
  });
});

void describe("SystemNetwork port mappings", () => {
  const diagnostics: NetworkDiagnostics = {
    localIp: "192.168.1.10",
    externalIp: "203.0.113.10",
    localAddresses: ["192.168.1.10"],
    upnpAvailable: true,
    proxyEnabled: false,
    portMappings: [],
    listeningPort: 6881,
    activeConnections: 0,
    uploadSlots: 4,
    dhtEnabled: false,
    dhtNodeCount: 0,
    encryptionMode: "enabled",
    encryptedConnections: 0,
    plaintextConnections: 0,
    encryptionPercentage: 0,
  };

  const mapping: PortMapping = {
    internalPort: 6881,
    externalPort: 6882,
    protocol: "TCP",
    description: "Mapped torrent port",
    isActive: true,
  };

  function renderNetwork(data: NetworkDiagnostics | undefined, error = false) {
    const queryClient = new QueryClient({
      defaultOptions: { queries: { retry: false, retryOnMount: false } },
    });
    if (error) {
      seedQueryError(queryClient, ["network", "diagnostics"], "diagnostics failed");
    } else if (data !== undefined) {
      queryClient.setQueryData(["network", "diagnostics"], data);
    }
    try {
      return renderToStaticMarkup(
        React.createElement(
          QueryClientProvider,
          { client: queryClient },
          React.createElement(SystemNetwork),
        ),
      );
    } finally {
      queryClient.clear();
    }
  }

  void it("hides the port mapping card when diagnostics contain no mappings", () => {
    const markup = renderNetwork(diagnostics);
    assert.equal(markup.includes("192.168.1.10"), true);
    assert.equal(markup.includes("Active Port Mappings"), false);
  });

  void it("shows port mappings returned by network diagnostics", () => {
    const markup = renderNetwork({ ...diagnostics, portMappings: [mapping] });
    assert.equal(markup.includes("Active Port Mappings"), true);
    assert.equal(markup.includes("Mapped torrent port"), true);
    assert.equal(markup.includes("6882"), true);
  });

  void it("shows a failure when diagnostics return no body", async () => {
    const originalFetch = globalThis.fetch;
    try {
      const responses = [
        () => new Response(null, { status: 204 }),
        () => new Response("", { status: 200, headers: { "content-length": "0" } }),
      ];
      for (const response of responses) {
        globalThis.fetch = () => Promise.resolve(response());
        const data = await apiClient.get<NetworkDiagnostics | null>("/network/diagnostics");
        assert.equal(data, null);
      }

      globalThis.fetch = () => Promise.resolve(new Response("", { status: 500 }));
      await assert.rejects(apiClient.get<NetworkDiagnostics>("/network/diagnostics"));

      const markup = renderNetwork(undefined, true);
      assert.equal(markup.includes("Failed to load network diagnostic data."), true);
      assert.equal(markup.includes("Active Port Mappings"), false);
    } finally {
      globalThis.fetch = originalFetch;
    }
  });
});
