import { useMemo, useState } from "react";
import { apiClient } from "../api/client";
import {
  useDownloadHistory,
  useReAddHistoryTorrent,
  useDeleteHistoryTorrent,
  useClearDownloadHistory,
  useEnrichHistoryTorrent,
  useEnrichAllHistory,
  useReconcileDownloadHistory,
  useArrConnections,
  useIndexers,
} from "../api/hooks";
import { formatBytes, formatRatio, formatDate } from "../utils/formatters";
import {
  getMediaDeepLink,
  getImdbUrl,
  getTmdbUrl,
  getTvdbUrl,
  getMusicBrainzUrl,
  getActorSearchUrl,
  getProwlarrUrl,
} from "../utils/arrLinks";
import { useToast } from "../context/ToastContext";
import AddTorrentModal from "../components/AddTorrentModal";
import type { DownloadHistoryEntry } from "../api/types";
import {
  buildSeriesPosterIndex,
  resolveTorrentPoster,
} from "../utils/seriesPoster";

function sanitizeCsvField(value: string | number | null | undefined): string {
  if (value === null || value === undefined) return '""';
  const str = String(value);
  const formulaChars = ["=", "+", "-", "@", "\t", "\r"];
  let sanitized = str;
  if (formulaChars.some((char) => sanitized.startsWith(char))) {
    sanitized = "'" + sanitized;
  }
  return `"${sanitized.replace(/"/g, '""')}"`;
}

function formatDuration(seconds: number): string {
  if (!seconds || seconds <= 0) return "0s";
  const days = Math.floor(seconds / 86400);
  const hours = Math.floor((seconds % 86400) / 3600);
  const minutes = Math.floor((seconds % 3600) / 60);

  if (days > 0) return `${days}d ${hours}h`;
  if (hours > 0) return `${hours}h ${minutes}m`;
  return `${minutes}m`;
}

export default function DownloadHistory() {
  const [searchTerm, setSearchTerm] = useState("");
  const [statusFilter, setStatusFilter] = useState<string>("all");
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(50);
  const [viewMode, setViewMode] = useState<"grid" | "table">("grid");
  const [searchModalQuery, setSearchModalQuery] = useState<string | null>(null);
  const [selectedDetailItem, setSelectedDetailItem] =
    useState<DownloadHistoryEntry | null>(null);
  const [showExportModal, setShowExportModal] = useState(false);
  const [exportFormat, setExportFormat] = useState<"json" | "csv">("json");
  const [isExporting, setIsExporting] = useState(false);
  const { showToast } = useToast();

  const { data: arrConnections } = useArrConnections();
  const { data: indexers } = useIndexers();

  const {
    data: history,
    isLoading,
    isError,
  } = useDownloadHistory({
    query: searchTerm.trim() || undefined,
    status: statusFilter !== "all" ? statusFilter : undefined,
    page,
    pageSize,
  });

  const seriesPosters = useMemo(
    () => buildSeriesPosterIndex(history),
    [history],
  );

  const posterFor = (item: DownloadHistoryEntry) =>
    resolveTorrentPoster(
      { name: item.title, posterUrl: item.metadata?.posterUrl },
      item.metadata?.posterUrl,
      seriesPosters,
    );

  const reAddMutation = useReAddHistoryTorrent();
  const deleteMutation = useDeleteHistoryTorrent();
  const clearMutation = useClearDownloadHistory();
  const enrichMutation = useEnrichHistoryTorrent();
  const enrichAllMutation = useEnrichAllHistory();
  const reconcileMutation = useReconcileDownloadHistory();

  const handleReAdd = (id: number, title: string) => {
    reAddMutation.mutate(id, {
      onSuccess: () => {
        showToast(`Re-added "${title}" to active seeding library`, "success");
      },
      onError: (err) => {
        showToast(
          `Failed to re-add "${title}": ${err.message || "Unknown error"}`,
          "error",
        );
      },
    });
  };

  const handleDelete = (id: number, title: string) => {
    if (!confirm(`Delete history record for "${title}"?`)) return;
    deleteMutation.mutate(id, {
      onSuccess: () => {
        if (selectedDetailItem?.id === id) {
          setSelectedDetailItem(null);
        }
        showToast("Historical record removed", "info");
      },
      onError: (err) => {
        showToast(`Failed to delete record: ${err.message}`, "error");
      },
    });
  };

  const handleEnrich = (item: DownloadHistoryEntry) => {
    enrichMutation.mutate(item.id, {
      onSuccess: (updated) => {
        showToast(`Enriched metadata for "${item.title}"`, "success");
        if (selectedDetailItem?.id === item.id) {
          setSelectedDetailItem(updated);
        }
      },
      onError: (err) => {
        showToast(`Could not enrich metadata: ${err.message}`, "error");
      },
    });
  };

  const handleEnrichAll = () => {
    enrichAllMutation.mutate(undefined, {
      onSuccess: () => {
        showToast(
          "Started metadata enrichment from connected Arr instances",
          "info",
        );
      },
      onError: (err) => {
        showToast(`Failed to start enrichment: ${err.message}`, "error");
      },
    });
  };

  const handleReconcile = () => {
    reconcileMutation.mutate(undefined, {
      onSuccess: (res) => {
        showToast(
          `Reconciled library and enriched metadata (${res.processedCount} processed)`,
          "success",
        );
      },
      onError: (err) => {
        showToast(`Failed to reconcile library: ${err.message}`, "error");
      },
    });
  };

  const handleClearAll = () => {
    if (
      !confirm(
        "Are you sure you want to clear all download history? This action cannot be undone.",
      )
    ) {
      return;
    }
    clearMutation.mutate(undefined, {
      onSuccess: () => {
        setSelectedDetailItem(null);
        showToast("Download history cleared successfully", "success");
      },
      onError: (err) => {
        showToast(`Failed to clear history: ${err.message}`, "error");
      },
    });
  };

  const totalCount = history?.totalCount ?? history?.length ?? 0;
  const totalPages = Math.max(1, Math.ceil(totalCount / pageSize));
  const currentPage = Math.min(Math.max(1, page), totalPages);
  const startIndex = totalCount === 0 ? 0 : (currentPage - 1) * pageSize;
  const endIndex = Math.min(startIndex + (history?.length ?? 0), totalCount);

  return (
    <div
      className="content-area download-history-page"
      style={{
        display: "flex",
        flexDirection: "column",
        minHeight: 0,
        padding: "1.5rem",
        boxSizing: "border-box",
      }}
    >
      {/* Header Banner */}
      <div
        style={{
          display: "flex",
          justifyContent: "space-between",
          alignItems: "center",
          marginBottom: "1.5rem",
          flexWrap: "wrap",
          gap: "1rem",
          flexShrink: 0,
        }}
      >
        <div>
          <h1
            style={{
              fontSize: "1.75rem",
              fontWeight: 700,
              margin: 0,
              display: "flex",
              alignItems: "center",
              gap: "0.5rem",
            }}
          >
            <span>📥</span> Historical Downloads ({totalCount})
          </h1>
          <p
            style={{
              color: "var(--text-muted, #888)",
              margin: "0.25rem 0 0 0",
              fontSize: "0.9rem",
            }}
          >
            Enriched download logs, cross-seed preservation history, and Arr
            library metadata
          </p>
        </div>

        <div
          style={{
            display: "flex",
            gap: "0.75rem",
            alignItems: "center",
            flexWrap: "wrap",
          }}
        >
          {/* View mode toggle */}
          <div className="view-toggle">
            <button
              className={`view-toggle-btn ${viewMode === "grid" ? "active" : ""}`}
              onClick={() => { setViewMode("grid"); }}
              title="Poster Card Grid View"
            >
              🎬 Posters
            </button>
            <button
              className={`view-toggle-btn ${viewMode === "table" ? "active" : ""}`}
              onClick={() => { setViewMode("table"); }}
              title="Detailed Table View"
            >
              📋 Table
            </button>
          </div>

          <button
            className="btn btn-success"
            onClick={handleReconcile}
            disabled={reconcileMutation.isPending}
            title="Scan all active downloads, ensure all torrents are accounted for in history, and fetch metadata from Sonarr/Radarr/Lidarr"
          >
            {reconcileMutation.isPending
              ? "Reconciling..."
              : "🔄 Reconcile & Sync Arrs"}
          </button>

          <button
            className="btn btn-outline"
            onClick={handleEnrichAll}
            disabled={enrichAllMutation.isPending || totalCount === 0}
            title="Fetch and update rich media metadata and posters from connected Sonarr/Radarr/Lidarr instances"
          >
            ⚡ Sync Arr Metadata
          </button>

          <button
            className="btn btn-outline"
            onClick={() => { setShowExportModal(true); }}
            disabled={totalCount === 0}
            title="Export download history as JSON or CSV"
          >
            📥 Export History
          </button>

          <button
            className="btn btn-outline"
            onClick={handleClearAll}
            disabled={clearMutation.isPending || totalCount === 0}
            title="Clear all history entries"
          >
            Clear History
          </button>
        </div>
      </div>

      {/* Filter and search toolbar */}
      <div
        className="card"
        style={{
          display: "flex",
          justifyContent: "space-between",
          alignItems: "center",
          flexWrap: "wrap",
          gap: "1rem",
          marginBottom: "1.25rem",
          padding: "0.75rem 1rem",
          borderRadius: "8px",
          boxShadow:
            "0 4px 14px rgba(0, 0, 0, 0.32), 0 1px 3px rgba(0, 0, 0, 0.18)",
          flexShrink: 0,
        }}
      >
        <div
          style={{
            display: "flex",
            gap: "0.4rem",
            alignItems: "center",
            flexWrap: "wrap",
          }}
        >
          {(["all", "Active", "Completed", "Removed"] as const).map((st) => (
            <button
              key={st}
              className={`btn ${statusFilter === st ? "btn-primary" : "btn-outline"}`}
              style={{
                fontSize: "0.82rem",
                padding: "0.35rem 0.85rem",
                borderRadius: "6px",
                fontWeight: 500,
              }}
              onClick={() => {
                setStatusFilter(st);
                setPage(1);
              }}
            >
              {st === "all" ? "All" : st}
            </button>
          ))}
        </div>

        <div
          style={{
            display: "flex",
            gap: "0.5rem",
            alignItems: "center",
            minWidth: "260px",
            flex: "1",
            maxWidth: "450px",
          }}
        >
          <input
            type="text"
            className="form-control"
            placeholder="Filter history by title, actor, genre, hash..."
            value={searchTerm}
            onChange={(e) => {
              setSearchTerm(e.target.value);
              setPage(1);
            }}
            style={{
              width: "100%",
              padding: "0.4rem 0.75rem",
              borderRadius: "6px",
              border: "1px solid var(--border-light)",
              backgroundColor: "var(--bg-primary)",
              color: "inherit",
              fontSize: "0.85rem",
            }}
          />
          {searchTerm && (
            <button
              className="btn btn-outline"
              onClick={() => {
                setSearchTerm("");
                setPage(1);
              }}
              style={{
                fontSize: "0.75rem",
                padding: "0.35rem 0.5rem",
                borderRadius: "6px",
              }}
              title="Clear search filter"
            >
              ✕
            </button>
          )}
        </div>
      </div>

      {/* Loading & Error States */}
      {isLoading && (
        <div
          className="card"
          style={{ padding: "3rem", textAlign: "center", borderRadius: "8px" }}
        >
          <div className="loading">
            Loading download history & rich metadata...
          </div>
        </div>
      )}

      {isError && (
        <div
          className="card"
          style={{
            padding: "2rem",
            textAlign: "center",
            color: "var(--danger, #dc3545)",
            borderRadius: "8px",
          }}
        >
          Failed to load download history.
        </div>
      )}

      {!isLoading && !isError && totalCount === 0 && (
        <div
          className="card empty-state"
          style={{
            padding: "3.5rem 1rem",
            textAlign: "center",
            borderRadius: "8px",
          }}
        >
          <div
            className="empty-state-title"
            style={{
              fontSize: "1.25rem",
              fontWeight: 600,
              marginBottom: "0.5rem",
            }}
          >
            No Historical Downloads
          </div>
          <div
            className="empty-state-text"
            style={{
              color: "var(--text-muted, #888)",
              maxWidth: "500px",
              margin: "0 auto",
            }}
          >
            {searchTerm || statusFilter !== "all"
              ? "No history records match the current search or status filter."
              : "Downloads and seeded torrents will be permanently captured and enriched with Arr media posters, actors, and stats here."}
          </div>
        </div>
      )}

      {/* POSTER GRID VIEW (Sonarr / Radarr Style) */}
      {!isLoading && !isError && totalCount > 0 && viewMode === "grid" && (
        <div
          style={{
            flex: "1 1 0%",
            minHeight: 0,
            height: "100%",
            width: "100%",
            overflowY: "auto",
            overflowX: "hidden",
            display: "grid",
            gridTemplateColumns: "repeat(auto-fill, minmax(240px, 1fr))",
            gridAutoRows: "max-content",
            alignContent: "start",
            gap: "1.25rem",
            paddingRight: "0.25rem",
            paddingBottom: "1rem",
          }}
        >
          {history?.map((item) => {
            const meta = item.metadata;
            const displayTitle = meta?.title || item.title;
            const posterUrl = posterFor(item);
            const hasPoster = Boolean(posterUrl);
            const arrLink = getMediaDeepLink(item, arrConnections);

            return (
              <div
                key={item.id}
                role="button"
                tabIndex={0}
                className="card"
                style={{
                  padding: 0,
                  overflow: "hidden",
                  display: "flex",
                  flexDirection: "column",
                  height: "auto",
                  minHeight: "min-content",
                  flexShrink: 0,
                  borderRadius: "8px",
                  border: "1px solid var(--border-light)",
                  backgroundColor: "var(--bg-secondary)",
                  boxShadow:
                    "0 4px 14px rgba(0, 0, 0, 0.35), 0 1px 3px rgba(0, 0, 0, 0.2)",
                  transition:
                    "transform 0.18s ease, box-shadow 0.18s ease, border-color 0.18s ease",
                  cursor: "pointer",
                }}
                onClick={() => { setSelectedDetailItem(item); }}
                onKeyDown={(e) => {
                  if (e.key === "Enter" || e.key === " ") {
                    e.preventDefault();
                    setSelectedDetailItem(item);
                  }
                }}
              >
                {/* Poster Artwork Box */}
                <div
                  style={{
                    position: "relative",
                    width: "100%",
                    aspectRatio: "2 / 3",
                    backgroundColor: "#141414",
                    overflow: "hidden",
                    flexShrink: 0,
                  }}
                >
                  {hasPoster ? (
                    <img
                      src={posterUrl || ""}
                      alt={displayTitle}
                      style={{
                        position: "absolute",
                        top: 0,
                        left: 0,
                        width: "100%",
                        height: "100%",
                        objectFit: "cover",
                      }}
                      loading="lazy"
                    />
                  ) : (
                    <div
                      style={{
                        position: "absolute",
                        top: 0,
                        left: 0,
                        width: "100%",
                        height: "100%",
                        display: "flex",
                        flexDirection: "column",
                        alignItems: "center",
                        justifyContent: "center",
                        padding: "1rem",
                        textAlign: "center",
                        background:
                          "linear-gradient(180deg, #2a2620 0%, #151412 100%)",
                      }}
                    >
                      <span
                        style={{ fontSize: "2.5rem", marginBottom: "0.5rem" }}
                      >
                        {item.source === "Radarr"
                          ? "🎬"
                          : item.source === "Sonarr"
                            ? "📺"
                            : item.source === "Lidarr"
                              ? "🎵"
                              : "📦"}
                      </span>
                      <div
                        style={{
                          fontSize: "0.82rem",
                          fontWeight: 600,
                          wordBreak: "break-word",
                          color: "var(--text-secondary)",
                          lineHeight: "1.25",
                        }}
                      >
                        {displayTitle}
                      </div>
                    </div>
                  )}

                  {/* Top-left Source Badge & Direct Deep Link */}
                  {item.source && (
                    <div
                      role="button"
                      tabIndex={0}
                      style={{
                        position: "absolute",
                        top: "8px",
                        left: "8px",
                        zIndex: 2,
                      }}
                      onClick={(e) => {
                        if (arrLink) {
                          e.stopPropagation();
                          window.open(
                            arrLink.url,
                            "_blank",
                            "noopener,noreferrer",
                          );
                        }
                      }}
                      onKeyDown={(e) => {
                        if (e.key === "Enter" || e.key === " ") {
                          if (arrLink) {
                            e.preventDefault();
                            e.stopPropagation();
                            window.open(
                              arrLink.url,
                              "_blank",
                              "noopener,noreferrer",
                            );
                          }
                        }
                      }}
                    >
                      <span
                        className="badge"
                        style={{
                          backgroundColor: "rgba(0, 0, 0, 0.78)",
                          backdropFilter: "blur(4px)",
                          color: "#fff",
                          fontSize: "0.68rem",
                          padding: "0.2rem 0.5rem",
                          border: "1px solid var(--border)",
                          cursor: arrLink ? "pointer" : "default",
                          display: "inline-flex",
                          alignItems: "center",
                          gap: "0.25rem",
                          borderRadius: "4px",
                        }}
                        title={
                          arrLink
                            ? `${arrLink.label} (${arrLink.url})`
                            : item.source
                        }
                      >
                        {item.source} {arrLink ? "↗" : ""}
                      </span>
                    </div>
                  )}

                  {/* Top-right Ratio Badge */}
                  <div
                    style={{
                      position: "absolute",
                      top: "8px",
                      right: "8px",
                      zIndex: 2,
                    }}
                  >
                    <span
                      className={`badge ${
                        item.ratio >= 2.0
                          ? "badge-success"
                          : item.ratio >= 1.0
                            ? "badge-primary"
                            : "badge-secondary"
                      }`}
                      style={{
                        fontSize: "0.72rem",
                        padding: "0.2rem 0.5rem",
                        boxShadow: "0 2px 6px rgba(0,0,0,0.5)",
                        borderRadius: "4px",
                      }}
                    >
                      ★ {formatRatio(item.ratio)}
                    </span>
                  </div>

                  {/* Bottom Telemetry Overlay Bar */}
                  <div
                    style={{
                      position: "absolute",
                      bottom: 0,
                      left: 0,
                      right: 0,
                      zIndex: 2,
                      backgroundColor: "rgba(0, 0, 0, 0.82)",
                      backdropFilter: "blur(6px)",
                      padding: "0.3rem 0.5rem",
                      display: "flex",
                      justifyContent: "space-between",
                      alignItems: "center",
                      fontSize: "0.7rem",
                      borderTop: "1px solid var(--border-light)",
                    }}
                  >
                    <span style={{ color: "#eee" }}>
                      ↑ {formatBytes(item.uploaded)}
                    </span>
                    <span style={{ color: "var(--text-muted, #aaa)" }}>
                      ⏱ {formatDuration(item.seedingTime)}
                    </span>
                  </div>
                </div>

                {/* Card Info Body */}
                <div
                  style={{
                    padding: "0.75rem",
                    display: "flex",
                    flexDirection: "column",
                    flex: "0 0 auto",
                    gap: "0.4rem",
                    backgroundColor: "var(--bg-secondary)",
                  }}
                >
                  <div
                    style={{
                      fontWeight: 600,
                      fontSize: "0.85rem",
                      color: "var(--text-primary)",
                      overflow: "hidden",
                      textOverflow: "ellipsis",
                      display: "-webkit-box",
                      WebkitLineClamp: 2,
                      WebkitBoxOrient: "vertical",
                      lineHeight: "1.3",
                      minHeight: "2.2em",
                    }}
                    title={displayTitle}
                  >
                    {displayTitle}{" "}
                    {meta?.year ? (
                      <span
                        style={{
                          color: "var(--text-muted, #888)",
                          fontWeight: 400,
                        }}
                      >
                        ({meta.year})
                      </span>
                    ) : null}
                  </div>

                  {/* Genres (Clickable to Filter) */}
                  {meta?.genres && meta.genres.length > 0 && (
                    <div
                      style={{
                        display: "flex",
                        gap: "0.3rem",
                        flexWrap: "wrap",
                      }}
                    >
                      {meta.genres.slice(0, 2).map((g, i) => (
                        <span
                          key={i}
                          role="button"
                          tabIndex={0}
                          className="badge badge-secondary"
                          style={{
                            fontSize: "0.65rem",
                            padding: "0.1rem 0.35rem",
                            backgroundColor: "rgba(255,255,255,0.06)",
                            color: "var(--text-muted)",
                            borderRadius: "3px",
                            cursor: "pointer",
                          }}
                          onClick={(e) => {
                            e.stopPropagation();
                            setSearchTerm(g);
                          }}
                          onKeyDown={(e) => {
                            if (e.key === "Enter" || e.key === " ") {
                              e.preventDefault();
                              e.stopPropagation();
                              setSearchTerm(g);
                            }
                          }}
                          title={`Filter downloads by genre "${g}"`}
                        >
                          {g}
                        </span>
                      ))}
                    </div>
                  )}

                  {/* Stats Bar */}
                  <div
                    style={{
                      display: "grid",
                      gridTemplateColumns: "1fr 1fr",
                      gap: "0.25rem 0.5rem",
                      fontSize: "0.72rem",
                      color: "var(--text-muted)",
                      marginTop: "auto",
                      paddingTop: "0.4rem",
                      borderTop: "1px solid var(--border-light)",
                    }}
                  >
                    <div>
                      <span>Size: </span>
                      <strong style={{ color: "var(--text-primary)" }}>
                        {formatBytes(item.totalSize)}
                      </strong>
                    </div>
                    <div>
                      <span>Uploaded: </span>
                      <strong style={{ color: "var(--text-primary)" }}>
                        {formatBytes(item.uploaded)}
                      </strong>
                    </div>
                    <div>
                      <span>Ratio: </span>
                      <strong
                        style={{
                          color:
                            item.ratio >= 1.0
                              ? "var(--success)"
                              : "var(--text-primary)",
                        }}
                      >
                        {formatRatio(item.ratio)}
                      </strong>
                    </div>
                    <div>
                      <span>Added: </span>
                      <strong style={{ color: "var(--text-primary)" }}>
                        {formatDate(item.dateAdded).split(" ")[0]}
                      </strong>
                    </div>
                  </div>

                  {/* Quick Card Action Buttons */}
                  <div
                    style={{
                      display: "flex",
                      gap: "0.3rem",
                      marginTop: "0.5rem",
                      paddingTop: "0.4rem",
                      borderTop: "1px solid var(--border-light)",
                    }}
                  >
                    <button
                      className="btn btn-outline"
                      style={{
                        flex: 1,
                        fontSize: "0.75rem",
                        padding: "0.25rem 0.4rem",
                        display: "inline-flex",
                        alignItems: "center",
                        justifyContent: "center",
                        gap: "0.35rem",
                      }}
                      onClick={() => { setSearchModalQuery(item.title); }}
                      title="Search again on Indexers"
                    >
                      <span>🔍</span> <span>Search</span>
                    </button>
                    <button
                      className="btn btn-primary"
                      style={{
                        flex: 1,
                        fontSize: "0.75rem",
                        padding: "0.25rem 0.4rem",
                        display: "inline-flex",
                        alignItems: "center",
                        justifyContent: "center",
                        gap: "0.35rem",
                      }}
                      onClick={() => { handleReAdd(item.id, item.title); }}
                      disabled={
                        reAddMutation.isPending || item.status === "Active"
                      }
                      title={
                        item.status === "Active"
                          ? "Already in library"
                          : "Re-add to active queue"
                      }
                    >
                      <span>🔄</span> <span>Re-add</span>
                    </button>
                    <button
                      className="btn btn-outline"
                      style={{
                        fontSize: "0.75rem",
                        padding: "0.25rem 0.45rem",
                        display: "inline-flex",
                        alignItems: "center",
                        justifyContent: "center",
                      }}
                      onClick={() => { setSelectedDetailItem(item); }}
                      title="View full media details, actors, and Arr links"
                    >
                      ℹ️
                    </button>
                  </div>
                </div>
              </div>
            );
          })}
        </div>
      )}

      {/* DETAILED TABLE VIEW */}
      {!isLoading && !isError && totalCount > 0 && viewMode === "table" && (
        <div
          className="card"
          style={{
            padding: 0,
            overflow: "hidden",
            flex: "1 1 auto",
            minHeight: 0,
            display: "flex",
            flexDirection: "column",
            borderRadius: "8px",
            boxShadow:
              "0 4px 14px rgba(0, 0, 0, 0.32), 0 1px 3px rgba(0, 0, 0, 0.18)",
          }}
        >
          <div
            style={{
              flex: "1 1 auto",
              minHeight: 0,
              overflowY: "auto",
              overflowX: "auto",
            }}
          >
            <table
              className="table"
              style={{ width: "100%", borderCollapse: "collapse" }}
            >
              <thead
                style={{
                  position: "sticky",
                  top: 0,
                  zIndex: 2,
                  backgroundColor: "var(--bg-secondary)",
                }}
              >
                <tr
                  style={{
                    borderBottom: "1px solid var(--border-color, #333)",
                    textAlign: "left",
                  }}
                >
                  <th style={{ padding: "0.75rem 1rem" }}>Release & Media</th>
                  <th style={{ padding: "0.75rem 1rem", width: "100px" }}>
                    Size
                  </th>
                  <th style={{ padding: "0.75rem 1rem", width: "120px" }}>
                    Uploaded
                  </th>
                  <th style={{ padding: "0.75rem 1rem", width: "90px" }}>
                    Ratio
                  </th>
                  <th style={{ padding: "0.75rem 1rem", width: "100px" }}>
                    Seed Time
                  </th>
                  <th style={{ padding: "0.75rem 1rem", width: "130px" }}>
                    Date Added
                  </th>
                  <th style={{ padding: "0.75rem 1rem", width: "100px" }}>
                    Status
                  </th>
                  <th
                    style={{
                      padding: "0.75rem 1rem",
                      minWidth: "290px",
                      textAlign: "right",
                      whiteSpace: "nowrap",
                    }}
                  >
                    Actions
                  </th>
                </tr>
              </thead>
              <tbody>
                {history?.map((item) => {
                  const meta = item.metadata;
                  const displayTitle = meta?.title || item.title;
                  const posterUrl = posterFor(item);
                  const arrLink = getMediaDeepLink(item, arrConnections);

                  return (
                    <tr
                      key={item.id}
                      style={{
                        borderBottom: "1px solid var(--border-color, #222)",
                        transition: "background-color 0.15s ease",
                      }}
                    >
                      <td style={{ padding: "0.75rem 1rem" }}>
                        <div
                          style={{
                            display: "flex",
                            gap: "0.75rem",
                            alignItems: "center",
                          }}
                        >
                          {posterUrl ? (
                            <img
                              src={posterUrl}
                              alt=""
                              style={{
                                width: "38px",
                                height: "54px",
                                objectFit: "cover",
                                borderRadius: "4px",
                                flexShrink: 0,
                                cursor: "pointer",
                              }}
                              onClick={() => { setSelectedDetailItem(item); }}
                              loading="lazy"
                            />
                          ) : (
                            <div
                              role="button"
                              tabIndex={0}
                              style={{
                                width: "38px",
                                height: "54px",
                                backgroundColor: "#222",
                                borderRadius: "4px",
                                display: "flex",
                                alignItems: "center",
                                justifyContent: "center",
                                fontSize: "1.2rem",
                                flexShrink: 0,
                                cursor: "pointer",
                              }}
                              onClick={() => { setSelectedDetailItem(item); }}
                              onKeyDown={(e) => {
                                if (e.key === "Enter" || e.key === " ") {
                                  e.preventDefault();
                                  setSelectedDetailItem(item);
                                }
                              }}
                            >
                              🎬
                            </div>
                          )}

                          <div style={{ flex: 1, minWidth: 0 }}>
                            <div
                              role="button"
                              tabIndex={0}
                              style={{
                                fontWeight: 600,
                                wordBreak: "break-word",
                                cursor: "pointer",
                              }}
                              onClick={() => { setSelectedDetailItem(item); }}
                              onKeyDown={(e) => {
                                if (e.key === "Enter" || e.key === " ") {
                                  e.preventDefault();
                                  setSelectedDetailItem(item);
                                }
                              }}
                            >
                              {displayTitle}{" "}
                              {meta?.year ? (
                                <span
                                  style={{
                                    color: "var(--text-muted, #888)",
                                    fontWeight: 400,
                                  }}
                                >
                                  ({meta.year})
                                </span>
                              ) : null}
                            </div>
                            <div
                              style={{
                                fontSize: "0.75rem",
                                color: "var(--text-muted, #777)",
                                fontFamily: "monospace",
                                marginTop: "0.2rem",
                                display: "flex",
                                gap: "0.5rem",
                                alignItems: "center",
                                flexWrap: "wrap",
                              }}
                            >
                              <span>{item.infoHash}</span>
                              {item.source &&
                                (arrLink ? (
                                  <a
                                    href={arrLink.url}
                                    target="_blank"
                                    rel="noopener noreferrer"
                                    className="badge badge-secondary"
                                    style={{
                                      fontSize: "0.7rem",
                                      padding: "0.1rem 0.4rem",
                                      textDecoration: "none",
                                      color: "inherit",
                                    }}
                                    title={arrLink.label}
                                    onClick={(e) => { e.stopPropagation(); }}
                                  >
                                    {item.source} ↗
                                  </a>
                                ) : (
                                  <span
                                    className="badge badge-secondary"
                                    style={{
                                      fontSize: "0.7rem",
                                      padding: "0.1rem 0.4rem",
                                    }}
                                  >
                                    {item.source}
                                  </span>
                                ))}
                              {item.primaryTracker && (
                                <span
                                  role="button"
                                  tabIndex={0}
                                  style={{
                                    color: "var(--text-dim, #999)",
                                    cursor: "pointer",
                                  }}
                                  onClick={() => { setSearchTerm(item.primaryTracker || ""); }
                                  }
                                  onKeyDown={(e) => {
                                    if (e.key === "Enter" || e.key === " ") {
                                      e.preventDefault();
                                      setSearchTerm(item.primaryTracker || "");
                                    }
                                  }}
                                  title="Filter by tracker"
                                >
                                  • {item.primaryTracker}
                                </span>
                              )}
                            </div>
                          </div>
                        </div>
                      </td>

                      <td
                        style={{ padding: "0.75rem 1rem", fontSize: "0.85rem" }}
                      >
                        {formatBytes(item.totalSize)}
                      </td>

                      <td
                        style={{ padding: "0.75rem 1rem", fontSize: "0.85rem" }}
                      >
                        {formatBytes(item.uploaded)}
                      </td>

                      <td style={{ padding: "0.75rem 1rem" }}>
                        <span
                          className={`badge ${
                            item.ratio >= 1.0
                              ? "badge-success"
                              : "badge-secondary"
                          }`}
                          style={{ fontSize: "0.8rem" }}
                        >
                          {formatRatio(item.ratio)}
                        </span>
                      </td>

                      <td
                        style={{ padding: "0.75rem 1rem", fontSize: "0.85rem" }}
                      >
                        {formatDuration(item.seedingTime)}
                      </td>

                      <td
                        style={{ padding: "0.75rem 1rem", fontSize: "0.85rem" }}
                      >
                        <div>{formatDate(item.dateAdded)}</div>
                        {item.dateRemoved && (
                          <div
                            style={{
                              fontSize: "0.75rem",
                              color: "var(--text-muted, #777)",
                            }}
                          >
                            Removed {formatDate(item.dateRemoved)}
                          </div>
                        )}
                      </td>

                      <td style={{ padding: "0.75rem 1rem" }}>
                        <span
                          className={`badge ${
                            item.status === "Active"
                              ? "badge-success"
                              : item.status === "Completed"
                                ? "badge-primary"
                                : "badge-stopped"
                          }`}
                        >
                          {item.status}
                        </span>
                      </td>

                      <td
                        style={{
                          padding: "0.75rem 1rem",
                          textAlign: "right",
                          whiteSpace: "nowrap",
                        }}
                      >
                        <div
                          style={{
                            display: "inline-flex",
                            alignItems: "center",
                            gap: "0.45rem",
                            whiteSpace: "nowrap",
                          }}
                        >
                          <button
                            className="btn btn-outline"
                            style={{
                              fontSize: "0.75rem",
                              padding: "0.3rem 0.65rem",
                              display: "inline-flex",
                              alignItems: "center",
                              gap: "0.35rem",
                              whiteSpace: "nowrap",
                            }}
                            onClick={() => { setSelectedDetailItem(item); }}
                            title="View synopsis, actors, and Arr links"
                          >
                            <span>ℹ️</span>
                            <span>Details</span>
                          </button>
                          <button
                            className="btn btn-outline"
                            style={{
                              fontSize: "0.75rem",
                              padding: "0.3rem 0.65rem",
                              display: "inline-flex",
                              alignItems: "center",
                              gap: "0.35rem",
                              whiteSpace: "nowrap",
                            }}
                            onClick={() => { setSearchModalQuery(item.title); }}
                            title="Search for this release again on configured indexers"
                          >
                            <span>🔍</span>
                            <span>Search</span>
                          </button>
                          <button
                            className="btn btn-primary"
                            style={{
                              fontSize: "0.75rem",
                              padding: "0.3rem 0.65rem",
                              display: "inline-flex",
                              alignItems: "center",
                              gap: "0.35rem",
                              whiteSpace: "nowrap",
                            }}
                            onClick={() => { handleReAdd(item.id, item.title); }}
                            disabled={
                              reAddMutation.isPending ||
                              item.status === "Active"
                            }
                            title={
                              item.status === "Active"
                                ? "Already in library"
                                : "Re-add to active seeding library"
                            }
                          >
                            <span>🔄</span>
                            <span>Re-add</span>
                          </button>
                          <button
                            className="btn btn-outline"
                            style={{
                              fontSize: "0.75rem",
                              padding: "0.3rem 0.55rem",
                              color: "var(--danger, #dc3545)",
                              display: "inline-flex",
                              alignItems: "center",
                              justifyContent: "center",
                              whiteSpace: "nowrap",
                            }}
                            onClick={() => { handleDelete(item.id, item.title); }}
                            title="Delete historical record"
                          >
                            ✕
                          </button>
                        </div>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        </div>
      )}

      {/* Pagination Controls */}
      {!isLoading && !isError && totalCount > 0 && (
        <div
          className="card"
          style={{
            display: "flex",
            alignItems: "center",
            justifyContent: "space-between",
            padding: "0.65rem 1rem",
            marginTop: "1rem",
            flexWrap: "wrap",
            gap: "0.75rem",
            fontSize: "0.85rem",
            color: "var(--text-muted)",
            borderRadius: "8px",
            flexShrink: 0,
            boxShadow:
              "0 4px 14px rgba(0, 0, 0, 0.32), 0 1px 3px rgba(0, 0, 0, 0.18)",
          }}
        >
          <div
            style={{
              display: "flex",
              alignItems: "center",
              gap: "0.75rem",
              flexWrap: "wrap",
            }}
          >
            <span>
              Showing {startIndex + 1}–{endIndex} of {totalCount} records
            </span>
            <div
              style={{
                display: "flex",
                alignItems: "center",
                gap: "0.35rem",
              }}
            >
              <span style={{ fontSize: "0.8rem" }}>Per page:</span>
              <select
                aria-label="Items per page"
                className="form-control"
                value={pageSize}
                onChange={(e) => {
                  setPageSize(Number(e.target.value));
                  setPage(1);
                }}
                style={{
                  padding: "0.2rem 0.4rem",
                  fontSize: "0.8rem",
                  backgroundColor: "var(--bg-primary)",
                  color: "inherit",
                  border: "1px solid var(--border-light)",
                  borderRadius: "4px",
                  width: "auto",
                }}
              >
                <option value={25}>25</option>
                <option value={50}>50</option>
                <option value={100}>100</option>
                <option value={250}>250</option>
              </select>
            </div>
          </div>

          <div
            style={{
              display: "flex",
              alignItems: "center",
              gap: "0.5rem",
            }}
          >
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => { setPage((p) => Math.max(1, p - 1)); }}
              disabled={currentPage <= 1}
              style={{
                padding: "0.25rem 0.65rem",
                fontSize: "0.8rem",
                borderRadius: "4px",
                cursor: currentPage <= 1 ? "default" : "pointer",
                opacity: currentPage <= 1 ? 0.5 : 1,
              }}
            >
              ◀ Previous
            </button>
            <span style={{ fontWeight: 500 }}>
              Page {currentPage} of {totalPages}
            </span>
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => { setPage((p) => Math.min(totalPages, p + 1)); }}
              disabled={currentPage >= totalPages}
              style={{
                padding: "0.25rem 0.65rem",
                fontSize: "0.8rem",
                borderRadius: "4px",
                cursor: currentPage >= totalPages ? "default" : "pointer",
                opacity: currentPage >= totalPages ? 0.5 : 1,
              }}
            >
              Next ▶
            </button>
          </div>
        </div>
      )}

      {/* RICH MEDIA DETAILS MODAL WITH DEEP-LINK INTEGRATIONS */}
      {selectedDetailItem && (
        <div
          role="dialog"
          aria-modal="true"
          tabIndex={-1}
          className="modal-overlay"
          onClick={() => { setSelectedDetailItem(null); }}
          onKeyDown={(e) => {
            if (e.key === "Escape") {
              setSelectedDetailItem(null);
            }
          }}
        >
          <div
            role="button"
            tabIndex={0}
            className="modal"
            style={{
              maxWidth: "860px",
              width: "95%",
              padding: 0,
              overflow: "hidden",
              borderRadius: "10px",
              backgroundColor: "var(--bg-primary, #1a1a1a)",
            }}
            onClick={(e) => { e.stopPropagation(); }}
            onKeyDown={(e) => {
              if (e.key === "Enter" || e.key === " ") {
                e.stopPropagation();
              }
            }}
          >
            {/* Fanart Backdrop Header */}
            <div
              style={{
                position: "relative",
                height: "230px",
                backgroundImage: selectedDetailItem.metadata?.fanartUrl
                  ? `url(${selectedDetailItem.metadata.fanartUrl})`
                  : undefined,
                backgroundSize: "cover",
                backgroundPosition: "center",
                backgroundColor: "#111",
                display: "flex",
                alignItems: "flex-end",
                padding: "1.5rem",
              }}
            >
              <div
                style={{
                  position: "absolute",
                  inset: 0,
                  background:
                    "linear-gradient(180deg, rgba(0,0,0,0.35) 0%, rgba(20,20,20,0.96) 100%)",
                }}
              />

              <button
                type="button"
                className="btn btn-outline"
                style={{
                  position: "absolute",
                  top: "1rem",
                  right: "1rem",
                  zIndex: 10,
                  backgroundColor: "rgba(0,0,0,0.6)",
                  border: "none",
                  color: "#fff",
                  padding: "0.25rem 0.6rem",
                  fontSize: "1rem",
                }}
                onClick={() => { setSelectedDetailItem(null); }}
              >
                ✕
              </button>

              <div
                style={{
                  position: "relative",
                  zIndex: 2,
                  display: "flex",
                  gap: "1.5rem",
                  alignItems: "flex-end",
                  width: "100%",
                }}
              >
                {posterFor(selectedDetailItem) && (
                  <img
                    src={posterFor(selectedDetailItem)}
                    alt=""
                    style={{
                      width: "110px",
                      height: "160px",
                      objectFit: "cover",
                      borderRadius: "6px",
                      boxShadow: "0 6px 16px rgba(0,0,0,0.6)",
                      border: "1px solid var(--border-light)",
                      marginBottom: "-1.5rem",
                    }}
                  />
                )}

                <div style={{ flex: 1, minWidth: 0 }}>
                  <h2
                    style={{
                      margin: "0 0 0.35rem 0",
                      fontSize: "1.55rem",
                      fontWeight: 700,
                      wordBreak: "break-word",
                    }}
                  >
                    {selectedDetailItem.metadata?.title ||
                      selectedDetailItem.title}
                    {selectedDetailItem.metadata?.year && (
                      <span
                        style={{
                          color: "var(--text-muted, #aaa)",
                          fontWeight: 400,
                          fontSize: "1.1rem",
                          marginLeft: "0.5rem",
                        }}
                      >
                        ({selectedDetailItem.metadata.year})
                      </span>
                    )}
                  </h2>

                  {/* Arr & External Database Links Bar */}
                  <div
                    style={{
                      display: "flex",
                      gap: "0.5rem",
                      alignItems: "center",
                      flexWrap: "wrap",
                    }}
                  >
                    {(() => {
                      const arrLink = getMediaDeepLink(
                        selectedDetailItem,
                        arrConnections,
                      );
                      if (arrLink) {
                        return (
                          <a
                            href={arrLink.url}
                            target="_blank"
                            rel="noopener noreferrer"
                            className="btn btn-primary"
                            style={{
                              fontSize: "0.8rem",
                              padding: "0.25rem 0.65rem",
                              textDecoration: "none",
                              display: "inline-flex",
                              alignItems: "center",
                              gap: "0.3rem",
                            }}
                            title={`Open in ${arrLink.appName} (${arrLink.url})`}
                          >
                            🔗 {arrLink.label} ↗
                          </a>
                        );
                      }
                      if (selectedDetailItem.source) {
                        return (
                          <span className="badge badge-primary">
                            {selectedDetailItem.source}
                          </span>
                        );
                      }
                      return null;
                    })()}

                    {/* IMDb link */}
                    <a
                      href={getImdbUrl(
                        selectedDetailItem.metadata?.imdbId,
                        selectedDetailItem.metadata?.title ||
                          selectedDetailItem.title,
                      )}
                      target="_blank"
                      rel="noopener noreferrer"
                      className="badge"
                      style={{
                        backgroundColor: "#f5c518",
                        color: "#000",
                        fontWeight: 700,
                        textDecoration: "none",
                        fontSize: "0.75rem",
                        padding: "0.25rem 0.5rem",
                      }}
                      title="View on IMDb"
                    >
                      IMDb ↗
                    </a>

                    {/* TMDb link */}
                    {selectedDetailItem.metadata?.tmdbId && (
                      <a
                        href={
                          getTmdbUrl(
                            selectedDetailItem.metadata.tmdbId,
                            selectedDetailItem.metadata.mediaType,
                          ) || "#"
                        }
                        target="_blank"
                        rel="noopener noreferrer"
                        className="badge"
                        style={{
                          backgroundColor: "#01b4e4",
                          color: "#fff",
                          fontWeight: 700,
                          textDecoration: "none",
                          fontSize: "0.75rem",
                          padding: "0.25rem 0.5rem",
                        }}
                        title="View on The Movie Database (TMDb)"
                      >
                        TMDb ↗
                      </a>
                    )}

                    {/* TheTVDB link */}
                    {selectedDetailItem.metadata?.tvdbId && (
                      <a
                        href={
                          getTvdbUrl(selectedDetailItem.metadata.tvdbId) || "#"
                        }
                        target="_blank"
                        rel="noopener noreferrer"
                        className="badge"
                        style={{
                          backgroundColor: "#228b22",
                          color: "#fff",
                          fontWeight: 700,
                          textDecoration: "none",
                          fontSize: "0.75rem",
                          padding: "0.25rem 0.5rem",
                        }}
                        title="View on TheTVDB"
                      >
                        TheTVDB ↗
                      </a>
                    )}

                    {/* MusicBrainz link */}
                    {selectedDetailItem.metadata?.musicBrainzId && (
                      <a
                        href={
                          getMusicBrainzUrl(
                            selectedDetailItem.metadata.musicBrainzId,
                          ) || "#"
                        }
                        target="_blank"
                        rel="noopener noreferrer"
                        className="badge"
                        style={{
                          backgroundColor: "#ba478f",
                          color: "#fff",
                          fontWeight: 700,
                          textDecoration: "none",
                          fontSize: "0.75rem",
                          padding: "0.25rem 0.5rem",
                        }}
                        title="View on MusicBrainz"
                      >
                        MusicBrainz ↗
                      </a>
                    )}

                    {/* Prowlarr Deep Link if configured */}
                    {getProwlarrUrl(
                      indexers,
                      selectedDetailItem.metadata?.title ||
                        selectedDetailItem.title,
                    ) && (
                      <a
                        href={
                          getProwlarrUrl(
                            indexers,
                            selectedDetailItem.metadata?.title ||
                              selectedDetailItem.title,
                          ) || "#"
                        }
                        target="_blank"
                        rel="noopener noreferrer"
                        className="badge badge-secondary"
                        style={{
                          textDecoration: "none",
                          fontSize: "0.75rem",
                          padding: "0.25rem 0.5rem",
                        }}
                        title="Search in Prowlarr Web UI"
                      >
                        Prowlarr ↗
                      </a>
                    )}

                    {selectedDetailItem.metadata?.studioOrNetwork && (
                      <span
                        style={{
                          color: "var(--text-muted, #bbb)",
                          fontSize: "0.85rem",
                          marginLeft: "0.25rem",
                        }}
                      >
                        {selectedDetailItem.metadata.studioOrNetwork}
                      </span>
                    )}

                    {selectedDetailItem.metadata?.rating && (
                      <span className="badge badge-success">
                        ⭐ {selectedDetailItem.metadata.rating}
                      </span>
                    )}
                  </div>
                </div>
              </div>
            </div>

            {/* Modal Body */}
            <div style={{ padding: "2rem 1.5rem 1.5rem 1.5rem" }}>
              {/* Genres (Click to filter in Seedarr) */}
              {selectedDetailItem.metadata?.genres &&
                selectedDetailItem.metadata.genres.length > 0 && (
                  <div
                    style={{
                      display: "flex",
                      gap: "0.4rem",
                      marginBottom: "1rem",
                      flexWrap: "wrap",
                      alignItems: "center",
                    }}
                  >
                    <span
                      style={{
                        fontSize: "0.75rem",
                        color: "var(--text-muted, #888)",
                      }}
                    >
                      Genres:
                    </span>
                    {selectedDetailItem.metadata.genres.map((g, i) => (
                      <span
                        key={i}
                        role="button"
                        tabIndex={0}
                        className="badge badge-secondary"
                        style={{
                          fontSize: "0.75rem",
                          padding: "0.2rem 0.5rem",
                          cursor: "pointer",
                        }}
                        onClick={() => {
                          setSearchTerm(g);
                          setSelectedDetailItem(null);
                        }}
                        onKeyDown={(e) => {
                          if (e.key === "Enter" || e.key === " ") {
                            e.preventDefault();
                            setSearchTerm(g);
                            setSelectedDetailItem(null);
                          }
                        }}
                        title={`Filter history by genre "${g}"`}
                      >
                        {g}
                      </span>
                    ))}
                  </div>
                )}

              {/* Overview / Synopsis */}
              {selectedDetailItem.metadata?.overview && (
                <div style={{ marginBottom: "1.5rem" }}>
                  <h4
                    style={{
                      margin: "0 0 0.4rem 0",
                      fontSize: "0.95rem",
                      color: "var(--text-muted, #aaa)",
                    }}
                  >
                    Overview
                  </h4>
                  <p
                    style={{
                      margin: 0,
                      fontSize: "0.9rem",
                      lineHeight: "1.5",
                      color: "var(--text-normal, #ddd)",
                    }}
                  >
                    {selectedDetailItem.metadata.overview}
                  </p>
                </div>
              )}

              {/* Cast & Actors with Click-to-Search and Profile links */}
              {selectedDetailItem.metadata?.actors &&
                selectedDetailItem.metadata.actors.length > 0 && (
                  <div style={{ marginBottom: "1.5rem" }}>
                    <h4
                      style={{
                        margin: "0 0 0.6rem 0",
                        fontSize: "0.95rem",
                        color: "var(--text-muted, #aaa)",
                      }}
                    >
                      Cast & Actors
                    </h4>
                    <div
                      style={{
                        display: "grid",
                        gridTemplateColumns:
                          "repeat(auto-fill, minmax(170px, 1fr))",
                        gap: "0.75rem",
                        maxHeight: "190px",
                        overflowY: "auto",
                        paddingRight: "0.5rem",
                      }}
                    >
                      {selectedDetailItem.metadata.actors
                        .slice(0, 12)
                        .map((actor, idx) => (
                          <div
                            key={idx}
                            style={{
                              display: "flex",
                              gap: "0.5rem",
                              alignItems: "center",
                              backgroundColor: "var(--bg-secondary, #222)",
                              padding: "0.4rem",
                              borderRadius: "4px",
                              border: "1px solid var(--border-color, #333)",
                              position: "relative",
                            }}
                          >
                            {actor.imageUrl ? (
                              <img
                                src={actor.imageUrl}
                                alt=""
                                style={{
                                  width: "38px",
                                  height: "38px",
                                  borderRadius: "50%",
                                  objectFit: "cover",
                                  flexShrink: 0,
                                }}
                                loading="lazy"
                              />
                            ) : (
                              <div
                                style={{
                                  width: "38px",
                                  height: "38px",
                                  borderRadius: "50%",
                                  backgroundColor: "#333",
                                  display: "flex",
                                  alignItems: "center",
                                  justifyContent: "center",
                                  fontSize: "0.9rem",
                                  flexShrink: 0,
                                }}
                              >
                                👤
                              </div>
                            )}
                            <div style={{ minWidth: 0, flex: 1 }}>
                              <div
                                role="button"
                                tabIndex={0}
                                style={{
                                  fontSize: "0.8rem",
                                  fontWeight: 600,
                                  overflow: "hidden",
                                  textOverflow: "ellipsis",
                                  whiteSpace: "nowrap",
                                  cursor: "pointer",
                                }}
                                onClick={() => {
                                  setSearchTerm(actor.name);
                                  setSelectedDetailItem(null);
                                }}
                                onKeyDown={(e) => {
                                  if (e.key === "Enter" || e.key === " ") {
                                    e.preventDefault();
                                    setSearchTerm(actor.name);
                                    setSelectedDetailItem(null);
                                  }
                                }}
                                title={`Click to filter Seedarr history by "${actor.name}"`}
                              >
                                {actor.name}
                              </div>
                              {actor.character && (
                                <div
                                  style={{
                                    fontSize: "0.7rem",
                                    color: "var(--text-muted, #888)",
                                    overflow: "hidden",
                                    textOverflow: "ellipsis",
                                    whiteSpace: "nowrap",
                                  }}
                                >
                                  {actor.character}
                                </div>
                              )}
                            </div>

                            {/* External TMDb actor link */}
                            <a
                              href={getActorSearchUrl(actor.name)}
                              target="_blank"
                              rel="noopener noreferrer"
                              style={{
                                fontSize: "0.75rem",
                                color: "var(--text-dim, #777)",
                                textDecoration: "none",
                                padding: "0.2rem",
                              }}
                              title={`View ${actor.name} on TMDb`}
                            >
                              ↗
                            </a>
                          </div>
                        ))}
                    </div>
                  </div>
                )}

              {/* BitTorrent Performance Stats Grid */}
              <div
                style={{
                  display: "grid",
                  gridTemplateColumns: "repeat(auto-fill, minmax(160px, 1fr))",
                  gap: "0.75rem",
                  backgroundColor: "var(--bg-secondary, #202020)",
                  padding: "1rem",
                  borderRadius: "6px",
                  border: "1px solid var(--border-color, #333)",
                  marginBottom: "1.5rem",
                }}
              >
                <div>
                  <div
                    style={{
                      fontSize: "0.75rem",
                      color: "var(--text-muted, #888)",
                    }}
                  >
                    Final Ratio
                  </div>
                  <div
                    style={{
                      fontSize: "1.1rem",
                      fontWeight: 700,
                      color:
                        selectedDetailItem.ratio >= 1.0
                          ? "var(--success, #28a745)"
                          : "inherit",
                    }}
                  >
                    {formatRatio(selectedDetailItem.ratio)}
                  </div>
                </div>

                <div>
                  <div
                    style={{
                      fontSize: "0.75rem",
                      color: "var(--text-muted, #888)",
                    }}
                  >
                    Total Uploaded
                  </div>
                  <div style={{ fontSize: "1.1rem", fontWeight: 700 }}>
                    {formatBytes(selectedDetailItem.uploaded)}
                  </div>
                </div>

                <div>
                  <div
                    style={{
                      fontSize: "0.75rem",
                      color: "var(--text-muted, #888)",
                    }}
                  >
                    Total Size
                  </div>
                  <div style={{ fontSize: "1.1rem", fontWeight: 700 }}>
                    {formatBytes(selectedDetailItem.totalSize)}
                  </div>
                </div>

                <div>
                  <div
                    style={{
                      fontSize: "0.75rem",
                      color: "var(--text-muted, #888)",
                    }}
                  >
                    Seeding Duration
                  </div>
                  <div style={{ fontSize: "1.1rem", fontWeight: 700 }}>
                    {formatDuration(selectedDetailItem.seedingTime)}
                  </div>
                </div>

                <div>
                  <div
                    style={{
                      fontSize: "0.75rem",
                      color: "var(--text-muted, #888)",
                    }}
                  >
                    Primary Tracker
                  </div>
                  <div
                    role={selectedDetailItem.primaryTracker ? "button" : undefined}
                    tabIndex={selectedDetailItem.primaryTracker ? 0 : undefined}
                    style={{
                      fontSize: "0.85rem",
                      wordBreak: "break-all",
                      cursor: selectedDetailItem.primaryTracker
                        ? "pointer"
                        : "default",
                    }}
                    onClick={() => {
                      if (selectedDetailItem.primaryTracker) {
                        setSearchTerm(selectedDetailItem.primaryTracker);
                        setSelectedDetailItem(null);
                      }
                    }}
                    onKeyDown={(e) => {
                      if ((e.key === "Enter" || e.key === " ") && selectedDetailItem.primaryTracker) {
                        e.preventDefault();
                        setSearchTerm(selectedDetailItem.primaryTracker);
                        setSelectedDetailItem(null);
                      }
                    }}
                    title={
                      selectedDetailItem.primaryTracker
                        ? "Click to filter by tracker"
                        : undefined
                    }
                  >
                    {selectedDetailItem.primaryTracker || "None"}
                  </div>
                </div>

                <div>
                  <div
                    style={{
                      fontSize: "0.75rem",
                      color: "var(--text-muted, #888)",
                    }}
                  >
                    Added Date
                  </div>
                  <div style={{ fontSize: "0.85rem" }}>
                    {formatDate(selectedDetailItem.dateAdded)}
                  </div>
                </div>
              </div>

              {/* Modal Actions */}
              <div
                style={{
                  display: "flex",
                  justifyContent: "space-between",
                  alignItems: "center",
                  flexWrap: "wrap",
                  gap: "0.5rem",
                }}
              >
                <button
                  className="btn btn-outline"
                  onClick={() => { handleEnrich(selectedDetailItem); }}
                  disabled={enrichMutation.isPending}
                  title="Query connected Arr instance again to refresh metadata"
                  style={{ fontSize: "0.85rem" }}
                >
                  ⚡ Re-enrich Metadata
                </button>

                <div style={{ display: "flex", gap: "0.5rem" }}>
                  <button
                    className="btn btn-outline"
                    onClick={() => {
                      setSearchModalQuery(selectedDetailItem.title);
                      setSelectedDetailItem(null);
                    }}
                  >
                    🔍 Search Indexers
                  </button>
                  <button
                    className="btn btn-primary"
                    onClick={() => { handleReAdd(
                        selectedDetailItem.id,
                        selectedDetailItem.title,
                      ); }
                    }
                    disabled={
                      reAddMutation.isPending ||
                      selectedDetailItem.status === "Active"
                    }
                  >
                    🔄 Re-add Torrent
                  </button>
                </div>
              </div>
            </div>
          </div>
        </div>
      )}

      {/* Indexer Search / Add Modal */}
      {searchModalQuery && (
        <AddTorrentModal
          initialMode="search"
          initialQuery={searchModalQuery}
          onClose={() => { setSearchModalQuery(null); }}
        />
      )}

      {/* History Export Modal */}
      {showExportModal && (
        <div
          className="modal-overlay"
          role="button"
          tabIndex={0}
          onClick={() => { setShowExportModal(false); }}
          onKeyDown={(e) => {
            if (e.key === "Enter" || e.key === " ") {
              e.preventDefault();
              setShowExportModal(false);
            }
          }}
        >
          <div
            className="modal"
            role="button"
            tabIndex={0}
            onClick={(e) => { e.stopPropagation(); }}
            onKeyDown={(e) => {
              if (e.key === "Enter" || e.key === " ") {
                e.stopPropagation();
              }
            }}
            style={{
              maxWidth: 500,
              borderRadius: "8px",
              boxShadow: "0 16px 40px rgba(0,0,0,0.7)",
              border: "1px solid var(--border-light)",
            }}
          >
            <h3
              className="modal-title"
              style={{ fontSize: "1.15rem", marginBottom: "0.75rem" }}
            >
              📥 Export Download History
            </h3>
            <p
              style={{
                fontSize: "0.875rem",
                color: "var(--text-secondary)",
                marginBottom: "1.25rem",
                lineHeight: 1.5,
              }}
            >
              Export historical download records in JSON or CSV format.
            </p>

            <div style={{ marginBottom: "1.25rem" }}>
              <span
                style={{
                  display: "block",
                  fontSize: "0.85rem",
                  fontWeight: 600,
                  marginBottom: "0.5rem",
                  color: "var(--text-primary)",
                }}
              >
                Export Format
              </span>
              <div style={{ display: "flex", gap: "1rem" }}>
                <label
                  htmlFor="export-format-json"
                  style={{
                    display: "flex",
                    alignItems: "center",
                    gap: "0.4rem",
                    cursor: "pointer",
                    fontSize: "0.9rem",
                  }}
                >
                  <input
                    id="export-format-json"
                    type="radio"
                    name="exportFormat"
                    value="json"
                    checked={exportFormat === "json"}
                    onChange={() => { setExportFormat("json"); }}
                  />
                  <span>JSON (.json)</span>
                </label>
                <label
                  htmlFor="export-format-csv"
                  style={{
                    display: "flex",
                    alignItems: "center",
                    gap: "0.4rem",
                    cursor: "pointer",
                    fontSize: "0.9rem",
                  }}
                >
                  <input
                    id="export-format-csv"
                    type="radio"
                    name="exportFormat"
                    value="csv"
                    checked={exportFormat === "csv"}
                    onChange={() => { setExportFormat("csv"); }}
                  />
                  <span>CSV (.csv)</span>
                </label>
              </div>
            </div>

            <div
              className="modal-actions"
              style={{
                display: "flex",
                justifyContent: "flex-end",
                gap: "0.5rem",
              }}
            >
              <button
                className="btn btn-outline btn-small"
                onClick={() => { setShowExportModal(false); }}
                disabled={isExporting}
              >
                Cancel
              </button>
              <button
                className="btn btn-primary btn-small"
                disabled={isExporting}
                onClick={() => { void (async () => {
                  setIsExporting(true);
                  try {
                    const searchParams = new URLSearchParams();
                    if (searchTerm.trim())
                      searchParams.set("query", searchTerm.trim());
                    if (statusFilter !== "all")
                      searchParams.set("status", statusFilter);
                    const qStr = searchParams.toString();
                    const exportUrl = `/downloadhistory/export${qStr ? `?${qStr}` : ""}`;
                    const fullData =
                      await apiClient.get<DownloadHistoryEntry[]>(exportUrl);

                    if (!fullData || fullData.length === 0) {
                      showToast(
                        "No download history records to export",
                        "info",
                      );
                      return;
                    }

                    const dateStr = new Date().toISOString().slice(0, 10);
                    if (exportFormat === "json") {
                      const blob = new Blob(
                        [JSON.stringify(fullData, null, 2)],
                        {
                          type: "application/json",
                        },
                      );
                      const url = URL.createObjectURL(blob);
                      const a = document.createElement("a");
                      a.href = url;
                      a.download = `seedarr-history-${dateStr}.json`;
                      a.click();
                      URL.revokeObjectURL(url);
                    } else {
                      const headers = [
                        "ID",
                        "Title",
                        "InfoHash",
                        "Source",
                        "Status",
                        "TotalSize",
                        "Uploaded",
                        "Ratio",
                        "SeedingTimeSeconds",
                        "DateAdded",
                        "DateCompleted",
                      ];
                      const rows = fullData.map((h) => [
                        h.id,
                        sanitizeCsvField(h.title),
                        sanitizeCsvField(h.infoHash),
                        sanitizeCsvField(h.source),
                        sanitizeCsvField(h.status),
                        h.totalSize,
                        h.uploaded,
                        h.ratio,
                        h.seedingTime,
                        sanitizeCsvField(h.dateAdded),
                        sanitizeCsvField(h.dateCompleted),
                      ]);
                      const csvContent = [
                        headers.join(","),
                        ...rows.map((r) => r.join(",")),
                      ].join("\r\n");
                      const blob = new Blob([csvContent], {
                        type: "text/csv;charset=utf-8;",
                      });
                      const url = URL.createObjectURL(blob);
                      const a = document.createElement("a");
                      a.href = url;
                      a.download = `seedarr-history-${dateStr}.csv`;
                      a.click();
                      URL.revokeObjectURL(url);
                    }
                    setShowExportModal(false);
                    showToast(
                      "Download history exported successfully",
                      "success",
                    );
                  } catch (err: unknown) {
                    showToast(
                      `Failed to export history: ${(err as { message?: string }).message || "Unknown error"}`,
                      "error",
                    );
                  } finally {
                    setIsExporting(false);
                  }
                })(); }}
              >
                {isExporting
                  ? "Exporting..."
                  : `Download ${exportFormat.toUpperCase()}`}
              </button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}
