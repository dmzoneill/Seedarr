import { useMemo, useState } from "react";
import { useNavigate } from "react-router";
import { useQueryClient } from "@tanstack/react-query";
import { useConfirm } from "../../context/ConfirmContext";
import {
  useHnrActiveQueue,
  useHnrPlugins,
  useRemoveCompletedHnrItems,
  type HnrActiveQueueItem,
} from "../../api/hnr";
import MediaArtwork from "../../components/MediaArtwork";
import { TableIcon, GridIcon } from "../../components/icons/UIIcons";
import { formatBytes } from "../../utils/formatters";
import { HnrFavicon } from "./HnrFavicon";
import {
  formatAgo,
  formatRatioTarget,
  readHnrView,
  stateBadgeClass,
  writeHnrView,
  type HnrViewMode,
} from "./hnrViewUtils";
import {
  cleanupSelectionState,
  freshnessMessage,
  isCompletedSelectable,
  latestTimestamp,
  snapshotAudit,
} from "./hnrQueueUtils";

const VIEW_KEY = "seedarr.hnr.queueView";

type HnrSortKey =
  | "title"
  | "tracker"
  | "requirement"
  | "localStatus"
  | "ratio"
  | "lastAction"
  | "status";

type HnrSortDirection = "asc" | "desc";

type HnrRequirementFilter = "all" | "met" | "remaining";
type HnrLocalFilter = "all" | "cleanup" | "review" | "missing" | "locked" | "unmatched";

interface HnrSortState {
  key: HnrSortKey;
  direction: HnrSortDirection;
}

function stateLabel(state: string): string {
  switch (state) {
    case "Obligated":
      return "Seeding lock";
    case "Missing":
      return "Missing";
    case "FilesMissing":
      return "Files missing";
    case "NeedsReview":
      return "Needs review";
    case "CleanupPending":
      return "Ready to remove";
    case "ready to remove":
      return "Ready to remove";
    case "needs review":
      return "Needs review";
    case "missing":
      return "Missing local torrent";
    case "Unmatched":
      return "Not matched";
    default:
      return state;
  }
}

function displayTitle(item: HnrActiveQueueItem): string {
  const title = item.mediaTitle || item.name;
  return item.year ? `${title} (${item.year})` : title;
}

function formatDuration(seconds: number | null | undefined): string {
  if (!seconds || seconds <= 0) return "0m";
  const days = Math.floor(seconds / 86400);
  const hours = Math.floor((seconds % 86400) / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);
  if (days > 0) return `${days}d ${hours}h`;
  if (hours > 0) return `${hours}h ${minutes}m`;
  return `${Math.max(1, minutes)}m`;
}

function matchEvidence(item: HnrActiveQueueItem): { method: string; confidence: string } {
  const reason = item.matchReason?.trim();
  const normalized = reason?.toLowerCase() || "";
  if (item.localState?.toLowerCase() === "unmatched" || !item.torrentId) {
    return { method: reason || "No local torrent match", confidence: "Not matched" };
  }
  if (normalized.includes("hash") || normalized.includes("infohash")) {
    return { method: reason || "Info hash", confidence: "High confidence" };
  }
  if (normalized.includes("external") || normalized.includes("tracker id") || normalized.includes("guid")) {
    return { method: reason || "Tracker ID", confidence: "High confidence" };
  }
  if (normalized.includes("name") || normalized.includes("title")) {
    return { method: reason || "Title/name", confidence: "Review suggested" };
  }
  return { method: reason || "Matched local torrent", confidence: "Matched" };
}

function QueueMeta({
  item,
  compact = false,
}: {
  item: HnrActiveQueueItem;
  compact?: boolean;
}) {
  const title = displayTitle(item);
  const showRelease = Boolean(item.mediaTitle && item.mediaTitle !== item.name);
  return (
    <div
      className={compact ? undefined : "hnr-title-text"}
      style={compact ? { minWidth: 0, overflow: "hidden" } : undefined}
    >
      <div className="hnr-title-primary" title={title}>
        {title}
      </div>
      {showRelease ? (
        <div className="hnr-title-secondary" title={item.name}>
          {item.name}
        </div>
      ) : null}
      {compact ? (
        <div className="hnr-title-meta">
          {item.category ? <span>{item.category}</span> : null}
          {item.source ? <span>{item.source}</span> : null}
          {item.rating ? <span>{item.rating.toFixed(1)}</span> : null}
          {item.sizeBytes ? <span>{formatBytes(item.sizeBytes)}</span> : null}
          {(item.genres || []).slice(0, 3).map((genre) => (
            <span key={genre}>{genre}</span>
          ))}
        </div>
      ) : null}
    </div>
  );
}

function RequirementStatus({ item }: { item: HnrActiveQueueItem }) {
  const required = item.requiredSeedSeconds || 0;
  const remaining = item.remainingSeedSeconds || 0;
  const pct = item.requirementMet
    ? 100
    : required > 0
      ? Math.max(0, Math.min(100, ((required - remaining) / required) * 100))
      : 0;
  const ratioTarget = item.ratioTarget;
  const ratioCurrent = item.ratioCurrent ?? item.ratio ?? item.torrentRatio;
  return (
    <div className="hnr-remaining">
      <div
        className="hnr-remaining-bar"
        title={item.requirementLabel || "Requirement status unknown"}
      >
        <div
          className={`hnr-remaining-fill${pct >= 100 ? " complete" : ""}`}
          style={{ width: `${pct}%` }}
        />
      </div>
      <span className="hnr-remaining-label">
        {item.requirementLabel || "Unknown"}
      </span>
      {!item.requirementMet && remaining > 0 ? (
        <small>{formatDuration(remaining)} remaining</small>
      ) : null}
      {ratioTarget != null ? (
        <small>Ratio {ratioCurrent?.toFixed(2) ?? "-"} / {ratioTarget.toFixed(2)}</small>
      ) : null}
    </div>
  );
}

function SortHeader({
  label,
  sortKey,
  sort,
  onSort,
}: {
  label: string;
  sortKey: HnrSortKey;
  sort: HnrSortState | null;
  onSort: (key: HnrSortKey) => void;
}) {
  const active = sort?.key === sortKey;
  return (
    <th aria-sort={active ? (sort.direction === "asc" ? "ascending" : "descending") : "none"}>
      <button
        type="button"
        className="hnr-sort-button"
        onClick={() => {
          onSort(sortKey);
        }}
        aria-label={`Sort by ${label}`}
        title={`Sort by ${label}`}
      >
        <span>{label}</span>
        <span aria-hidden="true">{active ? (sort.direction === "asc" ? "▲" : "▼") : "↕"}</span>
      </button>
    </th>
  );
}

function compareNullable(
  left: string | number | null,
  right: string | number | null,
): number {
  if (left == null && right == null) return 0;
  if (left == null) return 1;
  if (right == null) return -1;
  if (typeof left === "number" && typeof right === "number") {
    return left - right;
  }
  return String(left).localeCompare(String(right), undefined, {
    numeric: true,
    sensitivity: "base",
  });
}

function sortHnrItems(
  items: HnrActiveQueueItem[],
  sort: HnrSortState | null,
): HnrActiveQueueItem[] {
  if (!sort) return items;
  const direction = sort.direction === "asc" ? 1 : -1;
  return [...items].sort((left, right) => {
    const leftValue = hnrSortValue(left, sort.key);
    const rightValue = hnrSortValue(right, sort.key);
    const result = compareNullable(leftValue, rightValue);
    if (result !== 0) return result * direction;
    return displayTitle(left).localeCompare(displayTitle(right), undefined, {
      numeric: true,
      sensitivity: "base",
    });
  });
}

function hnrSortValue(
  item: HnrActiveQueueItem,
  key: HnrSortKey,
): string | number | null {
  switch (key) {
    case "title":
      return displayTitle(item);
    case "tracker":
      return item.pluginDisplayName || item.pluginId;
    case "requirement":
      return item.requirementLabel || (item.requirementMet ? "Requirement met" : "Remaining");
    case "localStatus":
      return stateLabel(item.localState || "Unmatched");
    case "ratio":
      return item.ratio ?? item.torrentRatio ?? null;
    case "lastAction":
      return item.lastActionAt ? Date.parse(item.lastActionAt) : null;
    case "status":
      return item.trackerStatus || "Unknown";
  }
}

function matchesLocalFilter(item: HnrActiveQueueItem, filter: HnrLocalFilter): boolean {
  if (filter === "all") return true;
  const state = (item.localState || "Unmatched").toLowerCase();
  switch (filter) {
    case "cleanup":
      return item.cleanupEligible;
    case "review":
      return state.includes("review");
    case "missing":
      return state.includes("missing");
    case "locked":
      return state === "obligated" || state.includes("lock");
    case "unmatched":
      return state === "unmatched";
  }
}

export function HnrQueuePanel() {
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const confirm = useConfirm();
  const removeCompleted = useRemoveCompletedHnrItems();
  const { data: plugins } = useHnrPlugins();
  const { data: queue, isLoading } = useHnrActiveQueue();
  const [view, setView] = useState<HnrViewMode>(() =>
    readHnrView(VIEW_KEY, "list"),
  );
  const [sort, setSort] = useState<HnrSortState | null>(null);
  const [search, setSearch] = useState("");
  const [requirementFilter, setRequirementFilter] =
    useState<HnrRequirementFilter>("all");
  const [localFilter, setLocalFilter] = useState<HnrLocalFilter>("all");
  const [trackerFilter, setTrackerFilter] = useState("all");
  const [actionMessage, setActionMessage] = useState<string | null>(null);
  const [selectedKeys, setSelectedKeys] = useState<Set<string>>(new Set());
  const pluginList = Array.isArray(plugins) ? plugins : [];
  const items = useMemo(
    () => (Array.isArray(queue) ? queue : []),
    [queue],
  );
  const trackerOptions = useMemo(
    () =>
      Array.from(
        new Map(
          items.map((item) => [
            item.pluginId,
            item.pluginDisplayName || item.pluginId,
          ]),
        ),
      ).sort((left, right) => left[1].localeCompare(right[1])),
    [items],
  );
  const filteredItems = useMemo(() => {
    const query = search.trim().toLowerCase();
    return items.filter((item) => {
      const trackerName = item.pluginDisplayName || item.pluginId;
      const searchable = [
        displayTitle(item),
        item.name,
        trackerName,
        item.externalId,
        item.infoHash,
      ]
        .filter(Boolean)
        .join(" ")
        .toLowerCase();
      if (query && !searchable.includes(query)) return false;
      if (trackerFilter !== "all" && item.pluginId !== trackerFilter) {
        return false;
      }
      if (requirementFilter === "met" && !item.requirementMet) return false;
      if (requirementFilter === "remaining" && item.requirementMet) return false;
      return matchesLocalFilter(item, localFilter);
    });
  }, [items, localFilter, requirementFilter, search, trackerFilter]);
  const visibleItems = useMemo(
    () => sortHnrItems(filteredItems, sort),
    [filteredItems, sort],
  );
  const selectableItems = useMemo(
    () => visibleItems.filter(isCompletedSelectable),
    [visibleItems],
  );
  const selectedItems = useMemo(
    () =>
      items.filter(
        (item) => selectedKeys.has(item.queueKey) && isCompletedSelectable(item),
      ),
    [items, selectedKeys],
  );
  const selectionState = useMemo(
    () => cleanupSelectionState(visibleItems, selectedKeys, isCompletedSelectable),
    [visibleItems, selectedKeys],
  );

  const setMode = (mode: HnrViewMode) => {
    setView(mode);
    writeHnrView(VIEW_KEY, mode);
  };

  const setSortKey = (key: HnrSortKey) => {
    setSort((current) =>
      current?.key === key
        ? {
            key,
            direction: current.direction === "asc" ? "desc" : "asc",
          }
        : { key, direction: "asc" },
    );
  };

  const toggleSelected = (queueKey: string) => {
    setSelectedKeys((current) => {
      const next = new Set(current);
      if (next.has(queueKey)) next.delete(queueKey);
      else next.add(queueKey);
      return next;
    });
  };

  const selectVisibleCompleted = () => {
    setSelectedKeys((current) => {
      const next = new Set(current);
      selectableItems.forEach((item) => next.add(item.queueKey));
      return next;
    });
  };

  const clearSelection = () => {
    setSelectedKeys(new Set());
  };
  const showListView = () => {
    setMode("list");
  };
  const showCardView = () => {
    setMode("card");
  };

  const hasFilters =
    search.trim().length > 0 ||
    requirementFilter !== "all" ||
    localFilter !== "all" ||
    trackerFilter !== "all";

  const clearFilters = () => {
    setSearch("");
    setRequirementFilter("all");
    setLocalFilter("all");
    setTrackerFilter("all");
  };

  const removeSelectedCompleted = async () => {
    const itemsByPlugin = new Map<string, string[]>();
    selectedItems.forEach((item) => {
      if (!item.externalId) return;
      const ids = itemsByPlugin.get(item.pluginId) || [];
      ids.push(item.externalId);
      itemsByPlugin.set(item.pluginId, ids);
    });
    if (selectedItems.length === 0 || removeCompleted.isPending) return;
    const confirmed = await confirm({
      title: "Remove completed HnR rows",
      message: `Manually remove ${selectedItems.length} completed HnR row${selectedItems.length === 1 ? "" : "s"}? Existing local torrents will be deleted without files, and missing torrents will be dismissed.`,
      confirmText: "Remove",
      cancelText: "Cancel",
      danger: true,
    });
    if (!confirmed) return;

    setActionMessage(null);
    try {
      const results = await Promise.all(
        Array.from(itemsByPlugin, ([pluginId, externalIds]) =>
          removeCompleted.mutateAsync({ pluginId, externalIds })),
      );
      clearSelection();
      await queryClient.invalidateQueries({ queryKey: ["hnr"] });
      const successCount = results.reduce((sum, result) => sum + result.successCount, 0);
      const failedCount = results.reduce((sum, result) => sum + result.failedCount, 0);
      setActionMessage(failedCount > 0
        ? `Removed ${successCount}; ${failedCount} could not be removed.`
        : `Removed ${successCount} selected completed HnR row${successCount === 1 ? "" : "s"}.`);
    } catch (error) {
      setActionMessage(
        error instanceof Error ? error.message : "Failed to remove completed HnR rows.",
      );
    }
  };

  const totals = useMemo(() => {
    return {
      active: items.length,
      met: items.filter((item) => item.requirementMet).length,
      remaining: items.filter((item) => !item.requirementMet).length,
      cleanup: items.filter((item) => item.cleanupEligible).length,
      matched: items.filter((item) => item.torrentId && (item.localState || "Unmatched").toLowerCase() !== "unmatched").length,
    };
  }, [items]);

  const requiredRatioFor = (pluginId: string): number | null => {
    return (
      pluginList.find((plugin) => plugin.id === pluginId)?.stats
        ?.requiredRatio ?? null
    );
  };

  const snapshotSummary = useMemo(() => {
    const warningCount = items.filter(
      (item) => item.snapshotComplete === false || (item.parserWarnings?.length ?? 0) > 0,
    ).length;
    return {
      latest: latestTimestamp(items.map((item) => item.snapshotAt)),
      warningCount,
    };
  }, [items]);

  const freshness = freshnessMessage(plugins);
  const snapshotWarning = useMemo(() => {
    const warningItem = items.find(
      (item) =>
        (item.parserWarnings && item.parserWarnings.length > 0) ||
        (item.cleanupEligible && item.snapshotComplete === false),
    );
    if (!warningItem) return null;
    return warningItem.parserWarnings?.length
      ? `Cleanup actions are blocked because the latest tracker snapshot reported parser warnings: ${warningItem.parserWarnings[0]}`
      : "Cleanup actions are blocked because the latest tracker snapshot was incomplete.";
  }, [items]);

  return (
    <div className="content-area hnr-queue-page">
      <section className="hnr-queue-section">
      <div
        style={{
          display: "flex",
          justifyContent: "space-between",
          gap: "1rem",
          alignItems: "center",
          flexWrap: "wrap",
          marginBottom: "1rem",
        }}
      >
        <div>
          <h2 style={{ margin: 0 }}>HnR queue</h2>
          <p
            style={{ margin: "0.35rem 0 0", color: "var(--text-muted, #888)" }}
          >
            {totals.active} active · {totals.met} requirement met · {totals.remaining} still require seeding · {totals.cleanup} cleanup eligible. This mirrors the tracker active torrents snapshot. Completed rows can be manually removed, including rows whose local torrent is already missing.
          </p>
        </div>
        <div className="view-toggle">
          <button
            type="button"
            className="btn btn-small"
            onClick={() => void queryClient.invalidateQueries({ queryKey: ["hnr"] })}
            title="Refresh the HnR queue"
          >
            Refresh
          </button>
          <button
            type="button"
            className="btn btn-small"
            onClick={selectVisibleCompleted}
            disabled={selectableItems.length === 0}
            title="Select completed rows in the current filtered view"
          >
            Select completed ({selectableItems.length})
          </button>
          <button
            type="button"
            className="btn btn-small btn-danger"
            onClick={() => void removeSelectedCompleted()}
            disabled={removeCompleted.isPending || selectedItems.length === 0}
            title="Manually remove selected completed rows, including missing local torrents"
          >
            Remove selected ({selectedItems.length})
          </button>
          {selectedItems.length > 0 ? (
            <button type="button" className="btn btn-small" onClick={clearSelection}>
              Clear selection
            </button>
          ) : null}
          <button
            type="button"
            className={`view-toggle-btn${view === "list" ? " active" : ""}`}
            onClick={showListView}
            title="List view"
            aria-pressed={view === "list"}
          >
            <TableIcon size={14} />
          </button>
          <button
            type="button"
            className={`view-toggle-btn${view === "card" ? " active" : ""}`}
            onClick={showCardView}
            title="Card view"
            aria-pressed={view === "card"}
          >
            <GridIcon size={14} />
          </button>
        </div>
      </div>
      <div className="hnr-summary-grid" aria-label="HnR queue summary">
        <div className="hnr-summary-card"><span>Total active</span><strong>{totals.active}</strong><small>Tracker rows in this snapshot</small></div>
        <div className="hnr-summary-card"><span>Requirement met</span><strong>{totals.met}</strong><small>{totals.active ? `${Math.round((totals.met / totals.active) * 100)}% of active rows` : "No active rows"}</small></div>
        <div className="hnr-summary-card"><span>Still requiring seeding</span><strong>{totals.remaining}</strong><small>Tracker requirement remains</small></div>
        <div className="hnr-summary-card"><span>Cleanup eligible</span><strong>{totals.cleanup}</strong><small>Safe automatic cleanup</small></div>
        <div className="hnr-summary-card"><span>Matched locally</span><strong>{totals.matched}</strong><small>{totals.active - totals.matched} need match review</small></div>
        <div className="hnr-summary-card"><span>Audit snapshot</span><strong>{snapshotSummary.latest ? formatAgo(snapshotSummary.latest) : "Unknown"}</strong><small>{snapshotSummary.warningCount ? `${snapshotSummary.warningCount} row${snapshotSummary.warningCount === 1 ? "" : "s"} need review` : "Latest returned tracker snapshot"}</small></div>
      </div>
      {freshness ? <div className={`hnr-freshness-message ${freshness.tone}`} role="status">{freshness.text}</div> : null}
      {snapshotWarning ? <div className="hnr-freshness-message warn" role="alert">{snapshotWarning}</div> : null}
      {actionMessage ? (
        <p className="hnr-action-message" role="status">
          {actionMessage}
        </p>
      ) : null}

      <div className="hnr-filter-bar" role="search" aria-label="Filter HnR queue">
        <label className="hnr-filter-label">
          <span>Search</span>
          <input
            className="input hnr-filter-control"
            type="search"
            value={search}
            onChange={(event) => {
              setSearch(event.target.value);
            }}
            placeholder="Title, filename, tracker, or ID"
          />
        </label>
        <label className="hnr-filter-label">
          <span>Requirement</span>
          <select
            className="select hnr-filter-control"
            value={requirementFilter}
            onChange={(event) => {
              setRequirementFilter(event.target.value as HnrRequirementFilter);
            }}
          >
            <option value="all">All requirements</option>
            <option value="met">Requirement met</option>
            <option value="remaining">Days remaining</option>
          </select>
        </label>
        <label className="hnr-filter-label">
          <span>Local status</span>
          <select
            className="select hnr-filter-control"
            value={localFilter}
            onChange={(event) => {
              setLocalFilter(event.target.value as HnrLocalFilter);
            }}
          >
            <option value="all">All local states</option>
            <option value="cleanup">Ready to remove</option>
            <option value="review">Needs review</option>
            <option value="missing">Missing</option>
            <option value="locked">Seeding lock</option>
            <option value="unmatched">Not matched</option>
          </select>
        </label>
        <label className="hnr-filter-label">
          <span>Tracker</span>
          <select
            className="select hnr-filter-control"
            value={trackerFilter}
            onChange={(event) => {
              setTrackerFilter(event.target.value);
            }}
          >
            <option value="all">All trackers</option>
            {trackerOptions.map(([id, name]) => (
              <option key={id} value={id}>
                {name}
              </option>
            ))}
          </select>
        </label>
        {hasFilters ? (
          <button type="button" className="btn btn-small" onClick={clearFilters}>
            Clear filters
          </button>
        ) : null}
        {hasFilters ? (
          <span className="hnr-filter-count">
            Showing {filteredItems.length} of {items.length}
          </span>
        ) : null}
        {selectedItems.length > 0 ? (
          <span className="hnr-filter-count" role="status">
            {selectedItems.length} selected
          </span>
        ) : null}
      </div>

      {isLoading ? (
        <p>Loading HnR queue...</p>
      ) : items.length === 0 ? (
        <div className="card">
          <p>
            No active tracker rows are available. Enable a plugin, paste a site
            cookie, then Refresh.
          </p>
        </div>
      ) : view === "list" ? (
        <div className="card hnr-table-wrap">
          <table className="hnr-table">
            <thead>
              <tr>
                <th className="hnr-table-select">
                  <input
                    ref={(element) => {
                      if (element) element.indeterminate = selectionState.indeterminate;
                    }}
                    type="checkbox"
                    checked={selectionState.checked}
                    disabled={selectionState.selectableCount === 0}
                    onChange={() => {
                      if (selectionState.checked) {
                        setSelectedKeys((current) => {
                          const next = new Set(current);
                          selectableItems.forEach((item) => next.delete(item.queueKey));
                          return next;
                        });
                      } else {
                        selectVisibleCompleted();
                      }
                    }}
                    aria-label="Select completed rows in the current view"
                  />
                </th>
                <th className="hnr-table-poster"></th>
                <SortHeader label="Title" sortKey="title" sort={sort} onSort={setSortKey} />
                <SortHeader label="Tracker" sortKey="tracker" sort={sort} onSort={setSortKey} />
                <SortHeader label="Requirement" sortKey="requirement" sort={sort} onSort={setSortKey} />
                <SortHeader label="Local status" sortKey="localStatus" sort={sort} onSort={setSortKey} />
                <SortHeader label="Ratio" sortKey="ratio" sort={sort} onSort={setSortKey} />
                <SortHeader label="Last action" sortKey="lastAction" sort={sort} onSort={setSortKey} />
                <SortHeader label="Status" sortKey="status" sort={sort} onSort={setSortKey} />
              </tr>
            </thead>
            <tbody>
              {visibleItems.map((item) => (
                <tr
                  key={item.queueKey}
                  onClick={() => {
                    if (item.torrentId) {
                      navigate(`/torrents?select=${item.torrentId}`);
                    }
                  }}
                  style={{ cursor: item.torrentId ? "pointer" : "default" }}
                >
                  <td className="hnr-table-select">
                    <input
                      type="checkbox"
                      checked={selectedKeys.has(item.queueKey)}
                      disabled={!isCompletedSelectable(item)}
                      onClick={(event) => {
                        event.stopPropagation();
                      }}
                      onChange={() => {
                        toggleSelected(item.queueKey);
                      }}
                      aria-label={`Select ${displayTitle(item)}`}
                    />
                  </td>
                  <td className="hnr-table-poster">
                    <MediaArtwork
                      src={item.posterUrl}
                      title={item.mediaTitle || item.name}
                      category={item.category || item.source || undefined}
                      width={40}
                      height={60}
                      borderRadius="4px"
                    />
                  </td>
                  <td className="hnr-table-title">
                    <div className="hnr-title">
                      <QueueMeta item={item} />
                    </div>
                  </td>
                  <td>
                    <div className="hnr-plugin-cell">
                      <HnrFavicon
                        pluginId={item.pluginId}
                        displayName={item.pluginDisplayName || item.pluginId}
                        faviconUrl={item.pluginFaviconUrl}
                        size={16}
                      />
                      {item.pluginDisplayName || item.pluginId}
                    </div>
                  </td>
                  <td>
                    <RequirementStatus item={item} />
                  </td>
                  <td>
                    <div className="hnr-match-evidence">
                      <span className={stateBadgeClass(item.localState || "Unmatched")}>{stateLabel(item.localState || "Unmatched")}</span>
                      <small title={matchEvidence(item).method}>{matchEvidence(item).method} · {matchEvidence(item).confidence}</small>
                      <small title={snapshotAudit(item).detail} className={`hnr-snapshot-audit ${snapshotAudit(item).tone}`}>{snapshotAudit(item).label}{item.snapshotAt ? ` · ${formatAgo(item.snapshotAt)}` : ""}</small>
                    </div>
                  </td>
                  <td>
                    {formatRatioTarget(
                      item.ratioCurrent ?? item.ratio ?? item.torrentRatio,
                      item.ratioTarget ?? requiredRatioFor(item.pluginId),
                    )}
                  </td>
                  <td>
                    {item.lastActionAt ? formatAgo(item.lastActionAt) : "-"}
                  </td>
                  <td>
                    <span className={stateBadgeClass(item.state)}>
                      {item.trackerStatus || "Unknown"}
                    </span>
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <div className="hnr-card-grid">
          {visibleItems.map((item) => (
            <button
              key={item.queueKey}
              type="button"
              className="card hnr-card"
              onClick={() => {
                if (item.torrentId) {
                  navigate(`/torrents?select=${item.torrentId}`);
                }
              }}
              style={{ cursor: item.torrentId ? "pointer" : "default" }}
            >
              <MediaArtwork
                src={item.posterUrl}
                title={item.mediaTitle || item.name}
                category={item.category || item.source || undefined}
                aspectRatio="2 / 3"
              />
              <div className="hnr-card-body">
                <div className="hnr-card-title">
                  <QueueMeta item={item} compact />
                  <HnrFavicon
                    pluginId={item.pluginId}
                    displayName={item.pluginDisplayName || item.pluginId}
                    faviconUrl={item.pluginFaviconUrl}
                    size={20}
                  />
                </div>
                {item.overview ? (
                  <p className="hnr-card-overview">{item.overview}</p>
                ) : null}
                <RequirementStatus item={item} />
                <div className="hnr-card-meta">
                  <span className={stateBadgeClass(item.state)}>
                    {stateLabel(item.localState || "Unmatched")}
                  </span>
                  {" · "}
                  {item.trackerStatus || "Unknown"}
                  {" · "}
                  {formatRatioTarget(
                      item.ratioCurrent ?? item.ratio ?? item.torrentRatio,
                      item.ratioTarget ?? requiredRatioFor(item.pluginId),
                  )}
                  {" · last action "}
                  {item.lastActionAt ? formatAgo(item.lastActionAt) : "unknown"}
                </div>
                <div className="hnr-match-evidence hnr-card-evidence">
                  <span>{matchEvidence(item).method}</span>
                  <strong>{matchEvidence(item).confidence}</strong>
                </div>
                <div className={`hnr-snapshot-audit ${snapshotAudit(item).tone}`} title={snapshotAudit(item).detail}>
                  {snapshotAudit(item).label}{item.snapshotAt ? ` · ${formatAgo(item.snapshotAt)}` : ""}
                </div>
              </div>
            </button>
          ))}
        </div>
      )}
      </section>
    </div>
  );
}
