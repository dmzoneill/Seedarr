import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import ToastContainer from "./Toast";
import ToastContext, { type ToastType } from "../context/ToastContext";

(globalThis as unknown as { React: typeof React }).React = React;

void describe("ToastContainer accessibility and rendering", () => {
  void it("renders nothing when context is null or toasts array is empty", () => {
    const markupEmpty = renderToStaticMarkup(
      React.createElement(
        ToastContext.Provider,
        {
          value: {
            toasts: [],
            showToast: () => {},
            removeToast: () => {},
          },
        },
        React.createElement(ToastContainer),
      ),
    );
    assert.equal(markupEmpty, "");

    const markupNull = renderToStaticMarkup(
      React.createElement(
        ToastContext.Provider,
        {
          value: null as unknown as React.ComponentProps<typeof ToastContext.Provider>["value"],
        },
        React.createElement(ToastContainer),
      ),
    );
    assert.equal(markupNull, "");
  });

  void it("renders container with role region and aria-label Notifications", () => {
    const markup = renderToStaticMarkup(
      React.createElement(
        ToastContext.Provider,
        {
          value: {
            toasts: [
              {
                id: 1,
                message: "Torrent added successfully",
                type: "success" as ToastType,
              },
            ],
            showToast: () => {},
            removeToast: () => {},
          },
        },
        React.createElement(ToastContainer),
      ),
    );

    assert.ok(
      markup.includes("toast-container"),
      "Should have toast-container class",
    );
    assert.ok(
      markup.includes('role="region"'),
      "Container should have role region",
    );
    assert.ok(
      markup.includes('aria-label="Notifications"'),
      "Container should have aria-label Notifications",
    );
  });

  void it("renders polite status role for non-error toasts (success, info, warning)", () => {
    const toasts = [
      { id: 1, message: "Torrent resumed", type: "success" as ToastType },
      { id: 2, message: "Connecting to peers", type: "info" as ToastType },
      { id: 3, message: "Disk space low", type: "warning" as ToastType },
    ];

    const markup = renderToStaticMarkup(
      React.createElement(
        ToastContext.Provider,
        {
          value: {
            toasts,
            showToast: () => {},
            removeToast: () => {},
          },
        },
        React.createElement(ToastContainer),
      ),
    );

    const statusMatches = markup.match(/role="status"/g);
    assert.equal(
      statusMatches?.length,
      3,
      "All 3 non-error toasts should have role status",
    );

    const liveMatches = markup.match(/aria-live="polite"/g);
    assert.equal(
      liveMatches?.length,
      3,
      "All 3 non-error toasts should have aria-live polite",
    );

    const atomicMatches = markup.match(/aria-atomic="true"/g);
    assert.equal(
      atomicMatches?.length,
      3,
      "All 3 non-error toasts should have aria-atomic true",
    );

    assert.ok(markup.includes("Torrent resumed"));
    assert.ok(markup.includes("Connecting to peers"));
    assert.ok(markup.includes("Disk space low"));
  });

  void it("renders assertive alert role for error toasts", () => {
    const toasts = [
      {
        id: 1,
        message: "Failed to connect to tracker",
        type: "error" as ToastType,
      },
    ];

    const markup = renderToStaticMarkup(
      React.createElement(
        ToastContext.Provider,
        {
          value: {
            toasts,
            showToast: () => {},
            removeToast: () => {},
          },
        },
        React.createElement(ToastContainer),
      ),
    );

    assert.ok(
      markup.includes('role="alert"'),
      "Error toast should have role alert",
    );
    assert.ok(
      markup.includes('aria-live="assertive"'),
      "Error toast should have aria-live assertive",
    );
    assert.ok(
      markup.includes('aria-atomic="true"'),
      "Error toast should have aria-atomic true",
    );
    assert.ok(markup.includes("Failed to connect to tracker"));
    assert.ok(markup.includes('aria-label="Dismiss"'));
  });
});
