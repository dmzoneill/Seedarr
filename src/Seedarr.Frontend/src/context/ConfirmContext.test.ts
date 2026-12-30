import { describe, it } from "node:test";
import assert from "node:assert/strict";
import React from "react";
import { renderToStaticMarkup } from "react-dom/server";
import {
  parseConfirmOptions,
  createConfirmQueue,
  ConfirmProvider,
  useConfirm,
  type ConfirmDialogFn,
} from "./ConfirmContext";
import type { ConfirmModalProps } from "../components/ConfirmModal";

void describe("ConfirmContext: parseConfirmOptions", () => {
  void it("wraps string into ConfirmOptions object", () => {
    const res = parseConfirmOptions("Are you sure?");
    assert.deepEqual(res, { message: "Are you sure?" });
  });

  void it("passes ConfirmOptions object through untouched", () => {
    const opts = {
      title: "Delete Torrent",
      message: "Are you sure you want to delete this torrent?",
      danger: true,
      confirmText: "Delete",
      cancelText: "Keep",
    };
    const res = parseConfirmOptions(opts);
    assert.deepEqual(res, opts);
  });
});

void describe("ConfirmContext: sequential queue handling", () => {
  void it("handles sequential queue execution when multiple confirms are triggered", async () => {
    const queue = createConfirmQueue();

    let p1Resolved: boolean | undefined = undefined;
    let p2Resolved: boolean | undefined = undefined;
    let p3Resolved: boolean | undefined = undefined;

    const p1 = queue.confirm("First action").then((v) => {
      p1Resolved = v;
      return v;
    });

    assert.equal(queue.getState().isOpen, true);
    assert.deepEqual(queue.getState().options, { message: "First action" });
    assert.equal(queue.getQueueLength(), 0);

    const p2 = queue.confirm({ title: "Second", message: "Second action", danger: true }).then((v) => {
      p2Resolved = v;
      return v;
    });
    const p3 = queue.confirm("Third action").then((v) => {
      p3Resolved = v;
      return v;
    });

    // Still showing first confirm, subsequent items are queued
    assert.equal(queue.getState().isOpen, true);
    assert.deepEqual(queue.getState().options, { message: "First action" });
    assert.equal(queue.getQueueLength(), 2);
    assert.equal(p1Resolved, undefined);
    assert.equal(p2Resolved, undefined);
    assert.equal(p3Resolved, undefined);

    // Confirm first dialog
    queue.handleConfirm();
    const r1 = await p1;
    assert.equal(r1, true);
    assert.equal(p1Resolved, true);

    // Queue shifts: Second action becomes active
    assert.equal(queue.getState().isOpen, true);
    assert.equal(queue.getState().options.title, "Second");
    assert.equal(queue.getState().options.message, "Second action");
    assert.equal(queue.getState().options.danger, true);
    assert.equal(queue.getQueueLength(), 1);
    assert.equal(p2Resolved, undefined);

    // Cancel second dialog
    queue.handleCancel();
    const r2 = await p2;
    assert.equal(r2, false);
    assert.equal(p2Resolved, false);

    // Queue shifts: Third action becomes active
    assert.equal(queue.getState().isOpen, true);
    assert.deepEqual(queue.getState().options, { message: "Third action" });
    assert.equal(queue.getQueueLength(), 0);
    assert.equal(p3Resolved, undefined);

    // Confirm third dialog
    queue.handleConfirm();
    const r3 = await p3;
    assert.equal(r3, true);
    assert.equal(p3Resolved, true);

    // Queue is empty: modal closes
    assert.equal(queue.getState().isOpen, false);
    assert.equal(queue.getQueueLength(), 0);
  });

  void it("notifies state change listener on each step of sequential processing", async () => {
    const states: { isOpen: boolean; message: unknown }[] = [];
    const queue = createConfirmQueue((s) => {
      states.push({ isOpen: s.isOpen, message: s.options.message });
    });

    const p1 = queue.confirm("A");
    const p2 = queue.confirm("B");

    assert.equal(states.length, 1);
    assert.deepEqual(states[0], { isOpen: true, message: "A" });

    queue.handleConfirm();
    await p1;

    assert.equal(states.length, 2);
    assert.deepEqual(states[1], { isOpen: true, message: "B" });

    queue.handleCancel();
    await p2;

    assert.equal(states.length, 3);
    assert.deepEqual(states[2], { isOpen: false, message: "" });
  });
});

void describe("ConfirmContext: ConfirmProvider", () => {
  void it("forwards requests from useConfirm and resolves them in queue order", async () => {
    let confirm: ConfirmDialogFn | undefined;
    let modal: React.ReactElement<ConfirmModalProps> | undefined;

    function Child() {
      confirm = useConfirm();
      return null;
    }

    function Capture() {
      const tree = ConfirmProvider({
        children: React.createElement(Child),
      }) as React.ReactElement<{
        children: [React.ReactNode, React.ReactElement<{ children: React.ReactElement<ConfirmModalProps> }>];
      }>;
      modal = tree.props.children[1].props.children;
      return tree;
    }

    renderToStaticMarkup(React.createElement(Capture));
    assert.ok(confirm);
    assert.ok(modal);

    let settled = false;
    const first = confirm("Delete first torrent?").then((value) => {
      settled = true;
      return value;
    });
    const second = confirm({ title: "Second", message: "Delete second torrent?" });
    await Promise.resolve();
    assert.equal(settled, false);

    modal.props.onConfirm();
    assert.equal(await first, true);
    modal.props.onCancel();
    assert.equal(await second, false);

    const third = confirm("Delete third torrent?");
    modal.props.onConfirm();
    assert.equal(await third, true);
  });
});
