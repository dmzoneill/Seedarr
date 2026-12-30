import type { TorrentFileInfo } from "../api/types";

export type FilePriority =
  | "skip"
  | "normal"
  | "high"
  | "Do Not Download"
  | "Normal"
  | "High"
  | "Skip All"
  | number;

export interface FileTreeNode {
  name: string;
  path: string;
  size: number;
  isDir: boolean;
  children: FileTreeNode[];
  fileId?: number;
  fileIndex?: number;
  priority?: FilePriority;
  progress?: number;
  wanted?: boolean;
  bytesCompleted?: number;
  cascadePriority?: (priority: FilePriority) => void;
}

export interface BuildFileTreeOptions {
  priorities?: Record<number, FilePriority>;
  wanted?: Record<number, boolean>;
  progress?: Record<number, number> | number;
  defaultPriority?: FilePriority;
}

/**
 * Builds a hierarchical tree from a flat list of torrent files.
 * Normalizes Windows backslashes, mixed slashes, leading/trailing slashes,
 * and consecutive duplicate slashes to prevent ghost directory nodes.
 */
function toNumberMap<T>(record?: Record<number, T>): Map<number, T> {
  const map = new Map<number, T>();
  if (!record) return map;
  for (const [key, value] of Object.entries(record)) {
    map.set(Number(key), value);
  }
  return map;
}

export function buildFileTree(
  files: Array<Partial<TorrentFileInfo> & { path: string; size?: number }>,
  options?: BuildFileTreeOptions,
): FileTreeNode[] {
  const root: FileTreeNode[] = [];
  const defaultPriority: FilePriority = options?.defaultPriority ?? "Normal";
  const priorityMap = toNumberMap(options?.priorities);
  const wantedMap = toNumberMap(options?.wanted);
  const progressMap =
    options?.progress && typeof options.progress !== "number"
      ? toNumberMap(options.progress)
      : undefined;

  for (const [fileIndex, file] of files.entries()) {
    if (!file || typeof file.path !== "string") continue;

    let normalizedPath = file.path.replace(/\\/g, "/");
    while (normalizedPath.startsWith("/")) {
      normalizedPath = normalizedPath.slice(1);
    }
    while (normalizedPath.endsWith("/")) {
      normalizedPath = normalizedPath.slice(0, -1);
    }
    const parts = normalizedPath.split("/").filter(Boolean);

    if (parts.length === 0) {
      parts.push("unnamed");
    }

    let current = root;

    for (const [i, part] of parts.entries()) {
      const isLast = i === parts.length - 1;
      let existing = current.find(
        (n) => n.name === part && n.isDir === !isLast,
      );

      if (!existing) {
        const nodePath = parts.slice(0, i + 1).join("/");
        const fileId = isLast ? file.id : undefined;
        const mappedPriority =
          fileId !== undefined ? priorityMap.get(fileId) : undefined;
        const priority = isLast
          ? mappedPriority !== undefined
            ? mappedPriority
            : file.wanted === false || file.priority === 0
              ? "Do Not Download"
              : file.priority === 6 ||
                  file.priority === 7 ||
                  file.priority === 2
                ? "High"
                : defaultPriority
          : defaultPriority;

        const mappedWanted =
          fileId !== undefined ? wantedMap.get(fileId) : undefined;
        const wanted = isLast
          ? mappedWanted !== undefined
            ? mappedWanted
            : file.wanted !== undefined
              ? file.wanted
              : formatPriority(priority) !== "Do Not Download"
          : true;

        let nodeProgress: number | undefined = undefined;
        if (isLast) {
          const mappedProgress =
            fileId !== undefined ? progressMap?.get(fileId) : undefined;
          if (
            file.bytesCompleted !== undefined &&
            file.size !== undefined &&
            file.size > 0
          ) {
            nodeProgress = Math.min(
              100,
              Math.max(0, (file.bytesCompleted / file.size) * 100),
            );
          } else if (mappedProgress !== undefined) {
            nodeProgress = mappedProgress;
          } else if (typeof options?.progress === "number") {
            nodeProgress = options.progress;
          } else {
            nodeProgress = 100;
          }
        }

        existing = {
          name: part,
          path: nodePath,
          size: isLast ? (file.size ?? 0) : 0,
          isDir: !isLast,
          children: [],
          fileId,
          fileIndex: isLast ? fileIndex : undefined,
          priority,
          progress: nodeProgress,
          wanted,
          bytesCompleted: isLast ? file.bytesCompleted : undefined,
        };

        existing.cascadePriority = function (p: FilePriority) {
          cascadePriority(this, p);
        };

        current.push(existing);
      }

      if (!isLast) {
        existing.size += file.size ?? 0;
        current = existing.children;
      }
    }
  }

  return root;
}

/**
 * Recursively applies priority to a node and all of its descendants.
 */
function applyPriorityRecursive(
  node: FileTreeNode,
  priority: FilePriority,
): void {
  node.priority = priority;
  for (const child of node.children) {
    applyPriorityRecursive(child, priority);
  }
}

/**
 * Cascades priority to a node or directory path and all descendant nodes.
 */
export function cascadePriority(
  node: FileTreeNode,
  priority: FilePriority,
): void;
export function cascadePriority(
  tree: FileTreeNode[],
  dirPath: string,
  priority: FilePriority,
): void;
export function cascadePriority(
  target: FileTreeNode | FileTreeNode[],
  priorityOrPath: FilePriority | string,
  maybePriority?: FilePriority,
): void {
  if (Array.isArray(target)) {
    const dirPath = priorityOrPath as string;
    const prio = maybePriority ?? 0;
    const node = findNodeByPath(target, dirPath);
    if (node) {
      applyPriorityRecursive(node, prio);
    }
    return;
  }

  applyPriorityRecursive(target, priorityOrPath as FilePriority);
}

/**
 * Finds a node in the tree by its normalized path.
 */
export function findNodeByPath(
  nodes: FileTreeNode[],
  path: string,
): FileTreeNode | undefined {
  let normalized = path.replace(/\\/g, "/");
  while (normalized.startsWith("/")) {
    normalized = normalized.slice(1);
  }
  while (normalized.endsWith("/")) {
    normalized = normalized.slice(0, -1);
  }
  for (const node of nodes) {
    if (node.path === normalized) {
      return node;
    }
    if (node.children.length > 0) {
      const found = findNodeByPath(node.children, normalized);
      if (found) return found;
    }
  }
  return undefined;
}

/**
 * Collects all descendant file IDs under a node recursively.
 */
export function getDescendantFileIds(node: FileTreeNode): number[] {
  const ids: number[] = [];
  function traverse(n: FileTreeNode) {
    if (!n.isDir && n.fileId !== undefined) {
      ids.push(n.fileId);
    }
    for (const child of n.children) {
      traverse(child);
    }
  }
  traverse(node);
  return ids;
}

/**
 * Collects all descendant file indices under a node recursively.
 */
export function getDescendantFileIndices(node: FileTreeNode): number[] {
  const indices: number[] = [];
  function traverse(n: FileTreeNode) {
    if (!n.isDir && n.fileIndex !== undefined) {
      indices.push(n.fileIndex);
    }
    for (const child of n.children) {
      traverse(child);
    }
  }
  traverse(node);
  return indices;
}

/**
 * Collects all descendant file nodes under a node recursively.
 */
export function getDescendantFiles(node: FileTreeNode): FileTreeNode[] {
  const files: FileTreeNode[] = [];
  function traverse(n: FileTreeNode) {
    if (!n.isDir) {
      files.push(n);
    }
    for (const child of n.children) {
      traverse(child);
    }
  }
  traverse(node);
  return files;
}

/**
 * Calculates overall directory priority based on descendant files.
 */
export function getDirectoryPriority(
  node: FileTreeNode,
  priorities?: Partial<Record<number, FilePriority>>,
): string {
  const files = getDescendantFiles(node);
  if (files.length === 0) return "Normal";
  const first = formatPriority(
    files[0].fileId !== undefined && priorities?.[files[0].fileId] !== undefined
      ? priorities[files[0].fileId]
      : files[0].priority,
  );
  const allSame = files.every((f) => {
    const p = formatPriority(
      f.fileId !== undefined && priorities?.[f.fileId] !== undefined
        ? priorities[f.fileId]
        : f.priority,
    );
    return p === first;
  });
  return allSame ? first : "Mixed";
}

/**
 * Normalizes priority value to human-readable format.
 */
export function formatPriority(
  prio: FilePriority | string | undefined,
): string {
  if (prio === undefined || prio === null) return "Normal";
  const str = String(prio).toLowerCase();
  if (
    str === "0" ||
    str === "skip" ||
    str === "do not download" ||
    str === "skip all"
  ) {
    return "Do Not Download";
  }
  if (
    str === "2" ||
    str === "6" ||
    str === "7" ||
    str === "high" ||
    str === "max" ||
    str === "maximal"
  ) {
    return "High";
  }
  return "Normal";
}

/**
 * Calculates overall directory wanted status based on descendant files.
 */
export function getDirectoryWanted(
  node: FileTreeNode,
  wanted?: Partial<Record<number, boolean>>,
  priorities?: Partial<Record<number, FilePriority>>,
): { isWanted: boolean; isIndeterminate: boolean } {
  const files = getDescendantFiles(node);
  if (files.length === 0) return { isWanted: true, isIndeterminate: false };

  let wantedCount = 0;
  for (const f of files) {
    let w: boolean | undefined;
    if (f.fileId !== undefined && wanted?.[f.fileId] !== undefined) {
      w = wanted[f.fileId];
    } else if (f.fileId !== undefined && priorities?.[f.fileId] !== undefined) {
      w = formatPriority(priorities[f.fileId]) !== "Do Not Download";
    } else {
      w = f.wanted ?? formatPriority(f.priority) !== "Do Not Download";
    }
    if (w) wantedCount++;
  }

  return {
    isWanted: wantedCount === files.length,
    isIndeterminate: wantedCount > 0 && wantedCount < files.length,
  };
}
