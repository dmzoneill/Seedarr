import { useState, useEffect, useCallback } from "react";
import { useNavigate } from "react-router";
import TorrentTable from "../components/TorrentTable";
import TorrentGrid from "../components/TorrentGrid";
import TorrentDetailPanel from "../components/TorrentDetailPanel";
import AddTorrentModal from "../components/AddTorrentModal";
import ImportPackageModal from "../components/ImportPackageModal";
import DeleteTorrentModal from "../components/DeleteTorrentModal";
import BulkTagModal from "../components/BulkTagModal";
import { QuickSettingsDrawer } from "../components/quicksettings";
import { TorrentToolbar } from "./torrentindex/TorrentToolbar";
import { TorrentFilterPanel } from "./torrentindex/TorrentFilterPanel";
import { useTorrentIndexState } from "./torrentindex/useTorrentIndexState";
import { useColumnPreferences } from "./torrentindex/columnPreferences";
import {
  useAnnounceTorrent,
  useBulkTorrentAction,
  useMoveTorrentQueue,
  useRecheckTorrent,
} from "../api/hooks";
import { useToast } from "../context/ToastContext";
import { useModalStack } from "../components/ModalProvider";
import { trackBulkAction, trackQueueMove } from "../utils/analytics";

function formatBulkFailureDetails(errors?: string[]): string {
  const details = (errors ?? []).filter((error) => error.trim().length > 0);
  if (details.length === 0) return "";

  const visible = details.slice(0, 3).join(" | ");
  const remaining = details.length - 3;
  return `: ${visible}${remaining > 0 ? ` (+${remaining} more)` : ""}`;
}

function TorrentIndex() {
  const navigate = useNavigate();
  const { showToast } = useToast();
  const announceTorrent = useAnnounceTorrent();
  const recheckTorrent = useRecheckTorrent();
  const bulkAction = useBulkTorrentAction();
  const { modalCount } = useModalStack();
  const {
    visibleColumns,
    toggleColumn,
    resetToDefaults: resetColumns,
    resetSort,
    selectAll: selectAllColumns,
    deselectAll: deselectAllColumns,
    applyPreset: applyColumnPreset,
    toggleCategory: toggleCategoryColumns,
    columnOrder,
    setColumnOrder,
    columnWidths,
    setColumnWidths,
  } = useColumnPreferences();
  const {
    torrents,
    filteredTorrents,
    startSeeding,
    stopSeeding,
    startAll,
    stopAll,
    seedingConfig,
    filter,
    setFilter,
    showAddModal,
    setShowAddModal,
    selectedIds,
    setSelectedIds,
    viewMode,
    selectedState,
    setSelectedState,
    selectedTracker,
    setSelectedTracker,
    selectedCategory,
    setSelectedCategory,
    selectedPrivacy,
    setSelectedPrivacy,
    privacyCounts,
    selectedTag,
    setSelectedTag,
    tags,
    selectedTagIds,
    toggleTag,
    clearTags,
    tagMatchMode,
    setTagMatchMode,
    untaggedCount,
    selectedTorrentId,
    setSelectedTorrentId,
    adjustSpeed,
    stateCounts,
    trackerGroups,
    categoryGroups,
    tagGroups,
    totalUploadSpeed,
    totalDownloadSpeed,
    handleViewMode,
    handleToggleSelect,
    handleSelectAll,
    handleSelectRange,
    setAnchorIndex,
    isFilterCollapsed,
    toggleFilterCollapse,
    isQuickControlsOpen,
    toggleQuickControls,
    closeQuickControls,
  } = useTorrentIndexState();

  const [bulkPending, setBulkPending] = useState(false);
  const [showImportPackageModal, setShowImportPackageModal] = useState(false);
  const [bulkTagModalState, setBulkTagModalState] = useState<{
    isOpen: boolean;
    mode: "add" | "remove";
  } | null>(null);
  const [deleteModalState, setDeleteModalState] = useState<{
    isOpen: boolean;
    targetIds: number[];
    torrentName?: string;
  } | null>(null);

  const handleBulkAddTags = useCallback(() => {
    if (selectedIds.size === 0) return;
    setBulkTagModalState({ isOpen: true, mode: "add" });
  }, [selectedIds]);

  const handleBulkRemoveTags = useCallback(() => {
    if (selectedIds.size === 0) return;
    setBulkTagModalState({ isOpen: true, mode: "remove" });
  }, [selectedIds]);

  const handleConfirmBulkTag = useCallback(
    async (tagIds: number[]) => {
      if (!bulkTagModalState || selectedIds.size === 0 || tagIds.length === 0)
        return;
      const mode = bulkTagModalState.mode;
      const ids = Array.from(selectedIds);
      setBulkPending(true);
      try {
        const res = await bulkAction.mutateAsync({
          torrentIds: ids,
          action: mode === "add" ? "addtags" : "removetags",
          tagIds,
        });

        if (res.failedCount === 0) {
          showToast(
            mode === "add"
              ? `Successfully assigned tags to ${res.successCount} torrent(s).`
              : `Successfully removed tags from ${res.successCount} torrent(s).`,
            "success",
          );
        } else {
          showToast(
            `${res.successCount} succeeded, ${res.failedCount} failed${formatBulkFailureDetails(res.errors)}`,
            "warning",
          );
        }
        setBulkTagModalState(null);
      } catch (err: unknown) {
        const msg =
          err instanceof Error
            ? err.message
            : `Failed to ${mode === "add" ? "assign" : "remove"} tags`;
        showToast(msg, "error");
      } finally {
        setBulkPending(false);
      }
    },
    [bulkTagModalState, selectedIds, bulkAction, showToast],
  );

  const handleBulkStart = useCallback(async () => {
    if (selectedIds.size === 0) return;
    setBulkPending(true);
    const ids = [...selectedIds];
    try {
      const res = await bulkAction.mutateAsync({
        torrentIds: ids,
        action: "start",
      });
      trackBulkAction("start", ids.length);
      const succeeded = res.succeededIds;

      setSelectedIds((prev) => {
        const next = new Set(prev);
        succeeded.forEach((id) => next.delete(id));
        return next;
      });

      if (res.failedCount === 0) {
        showToast(
          `Successfully started ${res.successCount} torrent(s).`,
          "success",
        );
      } else {
        showToast(
          `${res.successCount} started, ${res.failedCount} failed${formatBulkFailureDetails(res.errors)}`,
          "warning",
        );
      }
    } catch (err: unknown) {
      const msg =
        err instanceof Error ? err.message : "Failed to start torrents";
      showToast(msg, "error");
    } finally {
      setBulkPending(false);
    }
  }, [selectedIds, bulkAction, setSelectedIds, showToast]);

  const handleBulkStop = useCallback(async () => {
    if (selectedIds.size === 0) return;
    setBulkPending(true);
    const ids = [...selectedIds];
    try {
      const res = await bulkAction.mutateAsync({
        torrentIds: ids,
        action: "stop",
      });
      trackBulkAction("stop", ids.length);
      const succeeded = res.succeededIds ?? [];

      setSelectedIds((prev) => {
        const next = new Set(prev);
        succeeded.forEach((id) => next.delete(id));
        return next;
      });

      if (res.failedCount === 0) {
        showToast(
          `Successfully stopped ${res.successCount} torrent(s).`,
          "success",
        );
      } else {
        showToast(
          `${res.successCount} stopped, ${res.failedCount} failed${formatBulkFailureDetails(res.errors)}`,
          "warning",
        );
      }
    } catch (err: unknown) {
      const msg =
        err instanceof Error ? err.message : "Failed to stop torrents";
      showToast(msg, "error");
    } finally {
      setBulkPending(false);
    }
  }, [selectedIds, bulkAction, setSelectedIds, showToast]);

  const handleBulkDelete = useCallback(() => {
    const targetIds =
      selectedIds.size > 0
        ? Array.from(selectedIds)
        : selectedTorrentId != null
          ? [selectedTorrentId]
          : [];
    if (targetIds.length === 0) return;
    const torrentName =
      targetIds.length === 1
        ? (torrents ?? []).find((t) => t.id === targetIds[0])?.name
        : undefined;
    setDeleteModalState({
      isOpen: true,
      targetIds,
      torrentName,
    });
  }, [selectedIds, selectedTorrentId, torrents]);

  const handleConfirmBulkDelete = useCallback(
    async () => {
      if (!deleteModalState || deleteModalState.targetIds.length === 0) return;
      const targetIds = deleteModalState.targetIds;
      setDeleteModalState(null);
      setSelectedIds((prev) => {
        const next = new Set(prev);
        targetIds.forEach((id) => next.delete(id));
        return next;
      });
      if (
        selectedTorrentId != null &&
        targetIds.includes(selectedTorrentId)
      ) {
        setSelectedTorrentId(null);
      }
      try {
        const res = await bulkAction.mutateAsync({
          torrentIds: targetIds,
          action: "delete",
        });
        trackBulkAction("delete", targetIds.length);
        if (res.failedCount > 0) {
          setSelectedIds((prev) => {
            const next = new Set(prev);
            Object.keys(res.failedIds ?? {}).forEach((id) =>
              next.add(Number(id)),
            );
            return next;
          });
          showToast(
            `${res.successCount} deleted, ${res.failedCount} failed${formatBulkFailureDetails(res.errors)}`,
            "warning",
          );
        } else {
          showToast(
            `Successfully deleted ${res.successCount} torrent(s).`,
            "success",
          );
        }
      } catch (err: unknown) {
        const msg =
          err instanceof Error ? err.message : "Failed to delete torrents";
        showToast(msg, "error");
      }
    },
    [
      deleteModalState,
      bulkAction,
      selectedTorrentId,
      setSelectedIds,
      setSelectedTorrentId,
      showToast,
    ],
  );

  const handleToggleActiveSelected = useCallback(() => {
    if (selectedIds.size > 0) {
      const selectedTorrents = (torrents ?? []).filter((t) =>
        selectedIds.has(t.id),
      );
      const anyActive = selectedTorrents.some(
        (t) => t.status === "Seeding" || t.active,
      );
      if (anyActive) {
        void handleBulkStop();
      } else {
        void handleBulkStart();
      }
      return;
    }

    if (selectedTorrentId != null) {
      const targetTorrent = torrents?.find((t) => t.id === selectedTorrentId);
      if (targetTorrent?.status === "Seeding" || targetTorrent?.active) {
        stopSeeding.mutate(selectedTorrentId);
      } else {
        startSeeding.mutate(selectedTorrentId);
      }
      return;
    }
  }, [
    selectedIds,
    torrents,
    handleBulkStop,
    handleBulkStart,
    selectedTorrentId,
    stopSeeding,
    startSeeding,
  ]);

  const moveTorrentQueue = useMoveTorrentQueue();

  const handleBulkMoveQueue = useCallback(
    async (position: "top" | "up" | "down" | "bottom") => {
      const activeIds = new Set((torrents ?? []).map((t) => t.id));
      let validSelectedIds = Array.from(selectedIds).filter((id) =>
        activeIds.has(id),
      );
      if (
        validSelectedIds.length === 0 &&
        selectedTorrentId != null &&
        activeIds.has(selectedTorrentId)
      ) {
        validSelectedIds = [selectedTorrentId];
      }
      if (validSelectedIds.length === 0) return;

      const orderedIds = (torrents ?? [])
        .filter((t) => validSelectedIds.includes(t.id))
        .map((t) => t.id);

      if (position === "down" || position === "bottom") {
        orderedIds.reverse();
      }

      trackQueueMove(position, validSelectedIds.length);
      setBulkPending(true);
      try {
        for (const id of orderedIds) {
          await moveTorrentQueue.mutateAsync({ id, position });
        }
      } catch (err) {
        const msg =
          err instanceof Error ? err.message : "Failed to move torrents";
        showToast(msg, "error");
      } finally {
        setBulkPending(false);
      }
    },
    [selectedIds, selectedTorrentId, torrents, moveTorrentQueue, showToast],
  );

  // Keyboard Shortcuts Listener for Torrent Operations, Navigation & Modals
  useEffect(() => {
    function handleKeyDown(e: KeyboardEvent) {
      if (e.defaultPrevented) return;

      if (
        e.target instanceof HTMLInputElement ||
        e.target instanceof HTMLTextAreaElement ||
        e.target instanceof HTMLSelectElement ||
        (e.target as HTMLElement).isContentEditable
      ) {
        return;
      }

      // Suppress all page-level shortcuts and Escape processing when any modal is open
      if (
        deleteModalState?.isOpen ||
        showAddModal ||
        bulkTagModalState?.isOpen ||
        showImportPackageModal ||
        modalCount > 0 ||
        (typeof document !== "undefined" &&
          Boolean(
            document.querySelector(
              'dialog[open], [role="dialog"], [aria-modal="true"], .modal-overlay, .modal-backdrop',
            ),
          ))
      ) {
        return;
      }

      // 'q' / 'Q' toggles quick controls drawer
      if (e.key === "q" || e.key === "Q") {
        e.preventDefault();
        toggleQuickControls();
        return;
      }

      // 'Escape' closes detail panel or quick controls drawer
      if (e.key === "Escape") {
        if (isQuickControlsOpen) {
          e.preventDefault();
          closeQuickControls();
          return;
        }
        if (selectedTorrentId != null) {
          e.preventDefault();
          setSelectedTorrentId(null);
          return;
        }
      }

      // Ctrl+Shift+I / Cmd+Shift+I to invert selection
      if (
        (e.ctrlKey || e.metaKey) &&
        e.shiftKey &&
        (e.key === "i" || e.key === "I")
      ) {
        e.preventDefault();
        setSelectedIds((prev) => {
          const next = new Set<number>();
          filteredTorrents.forEach((t) => {
            if (!prev.has(t.id)) {
              next.add(t.id);
            }
          });
          return next;
        });
        return;
      }

      // Ctrl+A / Cmd+A to select all filtered torrents
      if ((e.ctrlKey || e.metaKey) && (e.key === "a" || e.key === "A")) {
        e.preventDefault();
        handleSelectAll(filteredTorrents.map((t) => t.id));
        return;
      }

      // Ctrl + Up/Down, Ctrl + Shift + Up/Down for queue priority
      if (
        (e.ctrlKey || e.metaKey) &&
        (e.key === "ArrowUp" || e.key === "ArrowDown")
      ) {
        e.preventDefault();
        const pos: "top" | "up" | "down" | "bottom" = e.shiftKey
          ? e.key === "ArrowUp"
            ? "top"
            : "bottom"
          : e.key === "ArrowUp"
            ? "up"
            : "down";
        void handleBulkMoveQueue(pos);
        return;
      }

      // ArrowUp / ArrowDown navigation across filtered torrents
      if (e.key === "ArrowUp" || e.key === "ArrowDown") {
        if (filteredTorrents.length === 0) return;
        e.preventDefault();
        const currentIndex = filteredTorrents.findIndex(
          (t) => t.id === selectedTorrentId,
        );
        let nextIndex = 0;
        if (e.key === "ArrowUp") {
          nextIndex =
            currentIndex > 0 ? currentIndex - 1 : filteredTorrents.length - 1;
        } else {
          nextIndex =
            currentIndex >= 0 && currentIndex < filteredTorrents.length - 1
              ? currentIndex + 1
              : 0;
        }
        const nextTorrent = filteredTorrents.find(
          (_, index) => index === nextIndex,
        );
        if (nextTorrent) {
          setSelectedTorrentId(nextTorrent.id);
          if (e.shiftKey) {
            handleSelectRange([nextTorrent.id]);
          } else {
            setAnchorIndex(nextIndex);
          }
        }
        return;
      }

      // Home / End to jump to first / last torrent
      if (e.key === "Home") {
        if (filteredTorrents.length > 0) {
          e.preventDefault();
          const target = filteredTorrents[0];
          setSelectedTorrentId(target.id);
          if (e.shiftKey) {
            handleSelectRange([target.id]);
          } else {
            setAnchorIndex(0);
          }
        }
        return;
      }

      if (e.key === "End") {
        if (filteredTorrents.length > 0) {
          e.preventDefault();
          const target = filteredTorrents[filteredTorrents.length - 1];
          setSelectedTorrentId(target.id);
          if (e.shiftKey) {
            handleSelectRange([target.id]);
          } else {
            setAnchorIndex(filteredTorrents.length - 1);
          }
        }
        return;
      }

      // Space: toggle pause/resume or Shift/Ctrl+Space to toggle checkbox selection
      if (e.key === " ") {
        e.preventDefault();
        if (e.shiftKey || e.ctrlKey || e.metaKey) {
          if (selectedTorrentId != null) {
            handleToggleSelect(selectedTorrentId);
          }
        } else {
          handleToggleActiveSelected();
        }
        return;
      }

      // p / P: pause / resume (supporting single & multi-selection)
      if (e.key === "p" || e.key === "P") {
        e.preventDefault();
        handleToggleActiveSelected();
        return;
      }

      // Ctrl + R / F5: force recheck selected torrent(s)
      if (
        ((e.ctrlKey || e.metaKey) && (e.key === "r" || e.key === "R")) ||
        e.key === "F5"
      ) {
        e.preventDefault();
        const ids =
          selectedIds.size > 0
            ? Array.from(selectedIds)
            : selectedTorrentId != null
              ? [selectedTorrentId]
              : [];
        ids.forEach((id) => { recheckTorrent.mutate(id); });
        return;
      }

      // F6 or a / A: force announce to all trackers
      if (
        e.key === "F6" ||
        (!e.ctrlKey && !e.metaKey && (e.key === "a" || e.key === "A"))
      ) {
        if (selectedTorrentId != null) {
          e.preventDefault();
          announceTorrent.mutate(selectedTorrentId);
          return;
        }
      }

      // Ctrl + T: open Bulk Tag modal
      if ((e.ctrlKey || e.metaKey) && (e.key === "t" || e.key === "T")) {
        e.preventDefault();
        setBulkTagModalState({ isOpen: true, mode: "add" });
        return;
      }

      // Delete / Backspace: delete torrent (supporting single & multi-selection)
      if (e.key === "Delete" || e.key === "Backspace") {
        e.preventDefault();
        handleBulkDelete();
        return;
      }
    }

    window.addEventListener("keydown", handleKeyDown);
    return () => { window.removeEventListener("keydown", handleKeyDown); };
  }, [
    toggleQuickControls,
    closeQuickControls,
    isQuickControlsOpen,
    selectedTorrentId,
    setSelectedTorrentId,
    selectedIds,
    setSelectedIds,
    filteredTorrents,
    announceTorrent,
    recheckTorrent,
    handleToggleActiveSelected,
    handleBulkDelete,
    handleSelectAll,
    handleSelectRange,
    setAnchorIndex,
    handleToggleSelect,
    handleBulkMoveQueue,
    modalCount,
    deleteModalState?.isOpen,
    showAddModal,
    bulkTagModalState?.isOpen,
    showImportPackageModal,
  ]);

  const count = torrents?.length ?? 0;

  return (
    <div className="torrent-index-page">
      <TorrentToolbar
        count={count}
        totalUploadSpeed={totalUploadSpeed}
        totalDownloadSpeed={totalDownloadSpeed}
        seedingConfig={seedingConfig}
        adjustSpeed={adjustSpeed}
        filter={filter}
        onFilterChange={setFilter}
        viewMode={viewMode}
        onViewModeChange={handleViewMode}
        onAddTorrent={() => { setShowAddModal(true); }}
        onImportPackage={() => { setShowImportPackageModal(true); }}
        onSearchIndexers={() => { void navigate("/settings/indexers"); }}
        onStartAll={() => { startAll.mutate(); }}
        onStopAll={() => { stopAll.mutate(); }}
        selectedCount={selectedIds.size}
        bulkPending={bulkPending}
        onBulkStart={(...args: Parameters<typeof handleBulkStart>) => { void handleBulkStart(...args); }}
        onBulkStop={(...args: Parameters<typeof handleBulkStop>) => { void handleBulkStop(...args); }}
        onBulkDelete={handleBulkDelete}
        onBulkClear={() => { setSelectedIds(new Set()); }}
        onBulkAddTags={handleBulkAddTags}
        onBulkRemoveTags={handleBulkRemoveTags}
        onBulkMoveQueue={(...args: Parameters<typeof handleBulkMoveQueue>) => { void handleBulkMoveQueue(...args); }}
        isFilterCollapsed={isFilterCollapsed}
        onToggleFilter={toggleFilterCollapse}
        isQuickControlsOpen={isQuickControlsOpen}
        onToggleQuickControls={toggleQuickControls}
        visibleColumns={visibleColumns}
        onToggleColumn={toggleColumn}
        onResetColumns={resetColumns}
        onResetSort={resetSort}
        onSelectAllColumns={selectAllColumns}
        onDeselectAllColumns={deselectAllColumns}
        onApplyColumnPreset={applyColumnPreset}
        onToggleCategoryColumns={toggleCategoryColumns}
      />
      <QuickSettingsDrawer
        isOpen={isQuickControlsOpen}
        onClose={closeQuickControls}
      />
      <div className="torrent-content-layout">
        <TorrentFilterPanel
          selectedState={selectedState}
          onSelectState={setSelectedState}
          selectedTracker={selectedTracker}
          onSelectTracker={setSelectedTracker}
          selectedCategory={selectedCategory}
          onSelectCategory={setSelectedCategory}
          selectedPrivacy={selectedPrivacy}
          onSelectPrivacy={setSelectedPrivacy}
          privacyCounts={privacyCounts}
          selectedTag={selectedTag}
          onSelectTag={setSelectedTag}
          selectedTagIds={selectedTagIds}
          onToggleTag={toggleTag}
          tagMatchMode={tagMatchMode}
          onTagMatchModeChange={setTagMatchMode}
          onClearTags={clearTags}
          untaggedCount={untaggedCount}
          stateCounts={stateCounts}
          trackerGroups={trackerGroups}
          categoryGroups={categoryGroups}
          tagGroups={tagGroups}
          count={count}
          isCollapsed={isFilterCollapsed}
          onToggleCollapse={toggleFilterCollapse}
        />
        <div className="filter-content">
          <div className="torrent-split-pane">
            <div className="torrent-split-top">
              {viewMode === "table" ? (
                <TorrentTable
                  torrents={filteredTorrents}
                  filter={filter}
                  stateFilter={selectedState}
                  trackerFilter={selectedTracker}
                  categoryFilter={selectedCategory}
                  privacyFilter={selectedPrivacy}
                  tagFilter={selectedTag}
                  selectedTagIds={selectedTagIds}
                  tagMatchMode={tagMatchMode}
                  selectedTorrentId={selectedTorrentId}
                  onSelectTorrent={setSelectedTorrentId}
                  onOpenDetails={setSelectedTorrentId}
                  selectedIds={selectedIds}
                  onToggleSelect={handleToggleSelect}
                  onSelectAll={handleSelectAll}
                  onSelectRange={handleSelectRange}
                  onSelectMultiple={setSelectedIds}
                  onDeleteSelected={handleBulkDelete}
                  onToggleActive={handleToggleActiveSelected}
                  onOpenBulkTag={() => { setBulkTagModalState({ isOpen: true, mode: "add" }); }
                  }
                  visibleColumns={visibleColumns}
                  onToggleColumn={toggleColumn}
                  columnOrder={columnOrder}
                  onColumnOrderChange={setColumnOrder}
                  columnWidths={columnWidths}
                  onColumnWidthsChange={setColumnWidths}
                />
              ) : (
                <TorrentGrid
                  torrents={filteredTorrents}
                  filter={filter}
                  stateFilter={selectedState}
                  trackerFilter={selectedTracker}
                  categoryFilter={selectedCategory}
                  privacyFilter={selectedPrivacy}
                  tagFilter={selectedTag}
                  selectedTagIds={selectedTagIds}
                  tagMatchMode={tagMatchMode}
                  selectedTorrentId={selectedTorrentId}
                  onSelectTorrent={setSelectedTorrentId}
                  onOpenDetails={setSelectedTorrentId}
                  selectedIds={selectedIds}
                  onToggleSelect={handleToggleSelect}
                  onSelectAll={() => { handleSelectAll(filteredTorrents.map((t) => t.id)); }
                  }
                />
              )}
            </div>
            {selectedTorrentId != null && (
              <TorrentDetailPanel
                torrentId={selectedTorrentId}
                onClose={() => { setSelectedTorrentId(null); }}
              />
            )}
          </div>
        </div>
      </div>
      {showAddModal && (
        <AddTorrentModal onClose={() => { setShowAddModal(false); }} />
      )}
      {showImportPackageModal && (
        <ImportPackageModal
          isOpen={showImportPackageModal}
          onClose={() => { setShowImportPackageModal(false); }}
        />
      )}
      {deleteModalState?.isOpen && (
        <DeleteTorrentModal
          isOpen={deleteModalState.isOpen}
          count={deleteModalState.targetIds.length}
          torrentName={deleteModalState.torrentName}
          isPending={bulkPending}
          onClose={() => {
            if (!bulkPending) setDeleteModalState(null);
          }}
          onConfirm={handleConfirmBulkDelete}
        />
      )}
      {bulkTagModalState?.isOpen && (
        <BulkTagModal
          isOpen={bulkTagModalState.isOpen}
          mode={bulkTagModalState.mode}
          selectedCount={selectedIds.size}
          tags={tags ?? []}
          isPending={bulkPending}
          onClose={() => {
            if (!bulkPending) setBulkTagModalState(null);
          }}
          onConfirm={handleConfirmBulkTag}
        />
      )}
    </div>
  );
}

export default TorrentIndex;
