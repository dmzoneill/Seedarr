import { describe, it, before, after } from "node:test";
import assert from "node:assert/strict";

// Minimal DOM so the real CommandPalette can be mounted with react-dom/client
// and driven through its own keyboard and input handlers, without adding a
// DOM dependency to the project.
interface FakeEvent {
  type: string;
  target?: FakeNode;
  defaultPrevented: boolean;
  nativeEvent?: FakeEvent;
  preventDefault: () => void;
  stopPropagation: () => void;
  stopImmediatePropagation: () => void;
}

type FakeListener = (e: FakeEvent) => void;

class FakeEventImpl implements FakeEvent {
  type: string;
  target?: FakeNode;
  defaultPrevented = false;
  nativeEvent: FakeEvent;
  bubbles?: boolean;
  key?: string;
  constructor(type: string, init: Record<string, unknown> = {}) {
    this.type = type;
    Object.assign(this, init);
    this.nativeEvent = this;
  }
  preventDefault(): void {
    this.defaultPrevented = true;
  }
  stopPropagation(): void {}
  stopImmediatePropagation(): void {}
}

class FakeNode {
  nodeType = 0;
  nodeValue = "";
  childNodes: FakeNode[] = [];
  parentNode: FakeNode | null = null;
  ownerDocument: FakeDocument | null = null;
  listeners = new Map<string, Set<FakeListener>>();

  get firstChild(): FakeNode | null {
    return this.childNodes[0] ?? null;
  }
  get lastChild(): FakeNode | null {
    return this.childNodes[this.childNodes.length - 1] ?? null;
  }
  get nextSibling(): FakeNode | null {
    if (!this.parentNode) return null;
    const i = this.parentNode.childNodes.indexOf(this);
    return this.parentNode.childNodes[i + 1] ?? null;
  }
  get previousSibling(): FakeNode | null {
    if (!this.parentNode) return null;
    const i = this.parentNode.childNodes.indexOf(this);
    return i > 0 ? this.parentNode.childNodes[i - 1] : null;
  }
  appendChild(child: FakeNode): FakeNode {
    return this.insertBefore(child, null);
  }
  insertBefore(child: FakeNode, ref: FakeNode | null): FakeNode {
    if (child.nodeType === 11) {
      for (const k of [...child.childNodes]) this.insertBefore(k, ref);
      return child;
    }
    if (child.parentNode) child.parentNode.removeChild(child);
    const i = ref ? this.childNodes.indexOf(ref) : -1;
    if (i < 0) this.childNodes.push(child);
    else this.childNodes.splice(i, 0, child);
    child.parentNode = this;
    return child;
  }
  removeChild(child: FakeNode): FakeNode {
    const i = this.childNodes.indexOf(child);
    if (i >= 0) this.childNodes.splice(i, 1);
    child.parentNode = null;
    return child;
  }
  addEventListener(type: string, fn: FakeListener): void {
    let set = this.listeners.get(type);
    if (!set) {
      set = new Set();
      this.listeners.set(type, set);
    }
    set.add(fn);
  }
  removeEventListener(type: string, fn: FakeListener): void {
    this.listeners.get(type)?.delete(fn);
  }
  dispatchEvent(event: FakeEvent): boolean {
    event.target ||= this;
    for (const fn of [...(this.listeners.get(event.type) ?? [])]) fn.call(this, event);
    let node: FakeNode | null = this.parentNode;
    while (node) {
      for (const fn of [...(node.listeners.get(event.type) ?? [])]) fn.call(node, event);
      node = node.parentNode;
    }
    return true;
  }
  contains(other: FakeNode | null): boolean {
    let node = other;
    while (node) {
      if (node === this) return true;
      node = node.parentNode;
    }
    return false;
  }
  get textContent(): string {
    if (this.nodeType === 3) return this.nodeValue;
    return this.childNodes.map((c) => c.textContent).join("");
  }
  set textContent(value: string) {
    for (const c of this.childNodes) c.parentNode = null;
    this.childNodes = [];
    if (value !== "" && this.ownerDocument) {
      const t = this.ownerDocument.createTextNode(String(value));
      t.parentNode = this;
      this.childNodes.push(t);
    }
  }
}

class FakeStyle {
  private readonly props = new Map<string, string>();
  setProperty(k: string, v: string): void {
    this.props.set(k, v);
  }
  removeProperty(k: string): void {
    this.props.delete(k);
  }
}

class FakeElement extends FakeNode {
  tagName: string;
  nodeName: string;
  localName: string;
  namespaceURI: string;
  attributes = new Map<string, string>();
  value = "";
  style: FakeStyle;
  constructor(tag: string, ns?: string) {
    super();
    this.nodeType = 1;
    this.tagName = tag.toUpperCase();
    this.nodeName = this.tagName;
    this.localName = tag;
    this.namespaceURI = ns ?? "http://www.w3.org/1999/xhtml";
    this.style = new FakeStyle();
  }
  setAttribute(k: string, v: string): void {
    this.attributes.set(k, String(v));
  }
  setAttributeNS(_ns: string, k: string, v: string): void {
    this.attributes.set(k, String(v));
  }
  removeAttribute(k: string): void {
    this.attributes.delete(k);
  }
  getAttribute(k: string): string | null {
    return this.attributes.get(k) ?? null;
  }
  hasAttribute(k: string): boolean {
    return this.attributes.has(k);
  }
  get children(): FakeElement[] & { item: (i: number) => FakeElement | null } {
    const arr = this.childNodes.filter((c): c is FakeElement => c.nodeType === 1);
    return Object.assign(arr, { item: (i: number) => arr.slice(i, i + 1)[0] ?? null });
  }
  get parentElement(): FakeElement | null {
    return this.parentNode instanceof FakeElement ? this.parentNode : null;
  }
  attachEvent(): void {}
  detachEvent(): void {}
  focus(): void {
    if (this.ownerDocument) this.ownerDocument.activeElement = this;
    this.dispatchEvent(new FakeEventImpl("focusin", { bubbles: true }));
  }
  blur(): void {
    if (this.ownerDocument) this.ownerDocument.activeElement = this.ownerDocument.body;
  }
  scrollIntoView(): void {}
  closest(): null {
    return null;
  }
  matches(): boolean {
    return false;
  }
  getClientRects(): unknown[] {
    return [];
  }
  *walk(): Generator<FakeElement> {
    for (const c of this.childNodes) {
      if (c instanceof FakeElement) {
        yield c;
        yield* c.walk();
      }
    }
  }
  querySelectorAll(selector: string): FakeElement[] {
    const m = parseAttributeSelector(selector);
    const out: FakeElement[] = [];
    for (const el of this.walk()) {
      if (m) {
        const actual = el.getAttribute(m.name);
        if (m.value === null ? actual !== null : actual === m.value) out.push(el);
      } else if (el.localName === selector) {
        out.push(el);
      }
    }
    return out;
  }
  querySelector(selector: string): FakeElement | null {
    return this.querySelectorAll(selector)[0] ?? null;
  }
}

interface AttributeSelector {
  name: string;
  value: string | null;
}

// Parses [name] and [name="value"] selectors without a regular expression.
function parseAttributeSelector(selector: string): AttributeSelector | null {
  if (!selector.startsWith("[") || !selector.endsWith("]")) return null;
  const inner = selector.slice(1, -1);
  const eq = inner.indexOf("=");
  if (eq < 0) {
    return inner.length > 0 ? { name: inner, value: null } : null;
  }
  const name = inner.slice(0, eq);
  let value = inner.slice(eq + 1);
  if (value.length >= 2 && value.startsWith('"') && value.endsWith('"')) {
    value = value.slice(1, -1);
  }
  return name.length > 0 ? { name, value } : null;
}

class FakeText extends FakeNode {
  constructor(value: string) {
    super();
    this.nodeType = 3;
    this.nodeValue = value;
  }
}

class FakeDocument extends FakeNode {
  documentElement!: FakeElement;
  body!: FakeElement;
  head!: FakeElement;
  activeElement: FakeNode | null = null;
  defaultView: unknown = globalThis;

  createElement(tag: string): FakeElement {
    const e = new FakeElement(tag);
    e.ownerDocument = this;
    return e;
  }
  createElementNS(ns: string, tag: string): FakeElement {
    const e = new FakeElement(tag, ns);
    e.ownerDocument = this;
    return e;
  }
  createTextNode(value: string): FakeText {
    const t = new FakeText(value);
    t.ownerDocument = this;
    return t;
  }
  createComment(value: string): FakeText {
    const t = new FakeText(value);
    t.nodeType = 8;
    t.ownerDocument = this;
    return t;
  }
  createDocumentFragment(): FakeNode {
    const f = new FakeNode();
    f.nodeType = 11;
    f.ownerDocument = this;
    return f;
  }
  querySelectorAll(selector: string): FakeElement[] {
    return this.documentElement.querySelectorAll(selector);
  }
  querySelector(selector: string): FakeElement | null {
    return this.documentElement.querySelector(selector);
  }
}

interface TestDom {
  doc: FakeDocument;
  createEvent: (type: string, init?: Record<string, unknown>) => FakeEvent;
}

function installTestDom(): TestDom {
  const doc = new FakeDocument();
  doc.nodeType = 9;
  doc.ownerDocument = doc;
  doc.documentElement = doc.createElement("html");
  doc.body = doc.createElement("body");
  doc.head = doc.createElement("head");
  doc.documentElement.appendChild(doc.head);
  doc.documentElement.appendChild(doc.body);
  doc.activeElement = doc.body;

  const g = globalThis as unknown as Record<string, unknown>;
  const store = new Map<string, string>();
  g.document = doc;
  g.window = globalThis;
  g.Node = FakeElement;
  g.Element = FakeElement;
  Object.defineProperty(g, "HTMLElement", { value: FakeElement, configurable: true, writable: true });
  g.HTMLIFrameElement = class {};
  g.Event = FakeEventImpl;
  g.KeyboardEvent = FakeEventImpl;
  g.MouseEvent = FakeEventImpl;
  g.SVGElement = class {};
  g.DocumentFragment = class {};
  g.Text = FakeText;
  Object.defineProperty(g, "HTMLInputElement", { value: FakeElement, configurable: true, writable: true });
  Object.assign(g, {
    localStorage: {
      getItem: (k: string) => store.get(k) ?? null,
      setItem: (k: string, v: string) => {
        store.set(k, String(v));
      },
      removeItem: (k: string) => {
        store.delete(k);
      },
      clear: () => {
        store.clear();
      },
    },
    getSelection: () => ({
      anchorNode: null,
      anchorOffset: 0,
      focusNode: null,
      focusOffset: 0,
    }),
    matchMedia: () => ({
      matches: false,
      media: "",
      onchange: null,
      addEventListener() {},
      removeEventListener() {},
      addListener() {},
      removeListener() {},
      dispatchEvent: () => true,
    }),
    requestAnimationFrame: (f: () => void) => setTimeout(f, 0),
    cancelAnimationFrame: (id: ReturnType<typeof setTimeout>) => {
      clearTimeout(id);
    },
    addEventListener: (t: string, f: FakeListener) => {
      doc.addEventListener(t, f);
    },
    removeEventListener: (t: string, f: FakeListener) => {
      doc.removeEventListener(t, f);
    },
    IS_REACT_ACT_ENVIRONMENT: true,
  });
  return {
    doc,
    createEvent: (type, init) => new FakeEventImpl(type, init),
  };
}

const { doc, createEvent } = installTestDom();


import React, { act, useState } from "react";
(globalThis as unknown as { React: typeof React }).React = React;
import { createRoot } from "react-dom/client";
import type { Root } from "react-dom/client";
import { MemoryRouter, useLocation } from "react-router";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { ThemeProvider } from "../context/ThemeContext";
import { ModalProvider } from "./ModalProvider";
import { CommandPalette } from "./CommandPalette";

const fakeDoc = doc;

function makeTorrents(count: number): Record<string, unknown>[] {
  return Array.from({ length: count }, (_, i) => ({
    id: i + 1,
    name: `Torrent ${i + 1}`,
    infoHash: "a".repeat(40),
    totalSize: 1024,
    ratio: 1,
    status: "Seeding",
  }));
}

let serverTorrents = makeTorrents(3);
const originalFetch = globalThis.fetch;

let setOpenExternal: (open: boolean) => void = () => {};
let rerenderParent: () => void = () => {};
let currentLocation = "";

function LocationProbe() {
  const location = useLocation();
  currentLocation = location.pathname + location.search;
  return null;
}

// Mirrors App.tsx: inline callbacks that are new on every App render.
function Host() {
  const [open, setOpen] = useState(true);
  const [, setTick] = useState(0);
  setOpenExternal = setOpen;
  rerenderParent = () => { setTick((t) => t + 1); };
  return (
    <>
      <LocationProbe />
      <CommandPalette
        isOpen={open}
        onClose={() => { setOpen(false); }}
        onOpenShortcuts={() => { setOpen(false); }}
        onOpenAddTorrent={() => { setOpen(false); }}
        onOpenGettingStarted={() => { setOpen(false); }}
      />
    </>
  );
}

async function settle(ms = 60): Promise<void> {
  await act(async () => {
    await new Promise((resolve) => setTimeout(resolve, ms));
  });
}

interface Harness {
  container: FakeElement;
  queryClient: QueryClient;
  root: Root;
}

async function mount(): Promise<Harness> {
  serverTorrents = makeTorrents(3);
  currentLocation = "";
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });
  const container = fakeDoc.createElement("div");
  fakeDoc.body.appendChild(container);
  const root = createRoot(container as unknown as Element);
  await act(async () => {
    root.render(
      <QueryClientProvider client={queryClient}>
        <ThemeProvider>
          <ModalProvider>
            <MemoryRouter>
              <Host />
            </MemoryRouter>
          </ModalProvider>
        </ThemeProvider>
      </QueryClientProvider>,
    );
  });
  await settle(100);
  return { container, queryClient, root };
}

async function unmount(h: Harness): Promise<void> {
  await act(async () => {
    h.root.unmount();
  });
  h.queryClient.clear();
}

function options(h: Harness): string[] {
  return h.container
    .querySelectorAll('[role="option"]')
    .map((o) => o.textContent);
}

function selected(h: Harness): string[] {
  return h.container
    .querySelectorAll('[aria-selected="true"]')
    .map((o) => o.textContent.slice(0, 24));
}

function selectedIs(h: Harness, prefix: string): boolean {
  const sel = selected(h);
  return sel.length === 1 && sel[0].includes(prefix);
}

async function press(h: Harness, key: string): Promise<void> {
  const input = h.container.querySelector("input");
  assert.ok(input, "palette input is rendered");
  await act(async () => {
    input.dispatchEvent(createEvent("keydown", { key, bubbles: true }));
  });
  await settle();
}

async function type(h: Harness, value: string): Promise<void> {
  const input = h.container.querySelector("input");
  assert.ok(input, "palette input is rendered");
  await act(async () => {
    input.value = value;
    input.dispatchEvent(createEvent("input", { bubbles: true }));
  });
  // React picks up the changed input value from its keydown value-change
  // check; Shift is ignored by the palette's own key handling.
  await press(h, "Shift");
  await settle();
}

async function setTorrents(h: Harness, count: number): Promise<void> {
  serverTorrents = makeTorrents(count);
  await act(async () => {
    h.queryClient.setQueryData(["torrents"], serverTorrents);
  });
  await settle();
}

void describe("CommandPalette keyboard selection", () => {
  before(() => {
    globalThis.fetch = (async (input: unknown) => {
      const url = String(input);
      let body: unknown = [];
      if (url.endsWith("/torrent")) {
        body = serverTorrents;
      } else if (url.includes("/config/")) {
        body = {};
      }
      return new Response(JSON.stringify(body), {
        status: 200,
        headers: { "content-type": "application/json" },
      });
    }) as typeof fetch;
  });

  after(() => {
    globalThis.fetch = originalFetch;
  });

  void it("runs the second item when ArrowDown is pressed once and then Enter", async () => {
    const h = await mount();
    try {
      assert.ok(selectedIs(h, "Dashboard"), `initial selection: ${selected(h).join()}`);
      await press(h, "ArrowDown");
      assert.ok(selectedIs(h, "Torrents Index"), `after ArrowDown: ${selected(h).join()}`);
      await press(h, "Enter");
      assert.equal(currentLocation, "/torrents");
    } finally {
      await unmount(h);
    }
  });

  void it("keeps the selection when the list is rebuilt with the same results", async () => {
    const h = await mount();
    try {
      await press(h, "ArrowDown");
      await press(h, "ArrowDown");
      const before = selected(h);
      assert.ok(selectedIs(h, "Download History"), `after two ArrowDowns: ${before.join()}`);
      // Parent re-render with new callback props, and a background refresh
      // that returns an equal but new torrents array.
      await act(async () => {
        rerenderParent();
      });
      await settle();
      await setTorrents(h, 3);
      assert.deepEqual(selected(h), before);
      await press(h, "ArrowDown");
      assert.ok(selectedIs(h, "Activity Metrics"), `after another ArrowDown: ${selected(h).join()}`);
    } finally {
      await unmount(h);
    }
  });

  void it("resets to the first row when the search text changes", async () => {
    const h = await mount();
    try {
      await press(h, "ArrowDown");
      await press(h, "ArrowDown");
      assert.ok(selectedIs(h, "Download History"), `before typing: ${selected(h).join()}`);
      await type(h, "tor: t");
      const list = options(h);
      assert.equal(list.length, 3, `torrent results: ${list.join(" | ")}`);
      assert.ok(selectedIs(h, "Torrent 1"), `after search change: ${selected(h).join()}`);
      await press(h, "ArrowDown");
      assert.ok(selectedIs(h, "Torrent 2"), `after ArrowDown: ${selected(h).join()}`);
      await type(h, "tor: to");
      assert.ok(selectedIs(h, "Torrent 1"), `after second search change: ${selected(h).join()}`);
    } finally {
      await unmount(h);
    }
  });

  void it("resets to the first row when the palette is closed and opened again", async () => {
    const h = await mount();
    try {
      await press(h, "ArrowDown");
      await press(h, "ArrowDown");
      assert.ok(selectedIs(h, "Download History"), `before closing: ${selected(h).join()}`);
      await press(h, "Enter");
      assert.equal(h.container.querySelector("input"), null, "palette closed");
      await act(async () => {
        setOpenExternal(true);
      });
      await settle(100);
      assert.ok(h.container.querySelector("input"), "palette reopened");
      assert.ok(selectedIs(h, "Dashboard"), `after reopening: ${selected(h).join()}`);
    } finally {
      await unmount(h);
    }
  });

  void it("keeps the selection in range when the list gets shorter, including when it becomes empty", async () => {
    const h = await mount();
    try {
      await type(h, "tor: t");
      assert.equal(options(h).length, 3);
      await press(h, "End");
      assert.ok(selectedIs(h, "Torrent 3"), `after End: ${selected(h).join()}`);
      await setTorrents(h, 1);
      assert.equal(options(h).length, 1);
      assert.ok(selectedIs(h, "Torrent 1"), `after shrinking to one: ${selected(h).join()}`);
      await setTorrents(h, 0);
      assert.equal(options(h).length, 0);
      assert.deepEqual(selected(h), []);
      await press(h, "Enter");
      assert.equal(currentLocation, "/", "Enter on an empty list does nothing");
      assert.ok(h.container.querySelector("input"), "palette still open");
      await setTorrents(h, 2);
      assert.equal(options(h).length, 2);
      assert.ok(selectedIs(h, "Torrent 1"), `after growing again: ${selected(h).join()}`);
      await press(h, "ArrowDown");
      assert.ok(selectedIs(h, "Torrent 2"), `after ArrowDown: ${selected(h).join()}`);
    } finally {
      await unmount(h);
    }
  });
});
