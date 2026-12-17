import { useMemo, useState } from "react";
import { useNavigate } from "react-router";
import {
  useHnrActiveQueue,
  useHnrPlugins,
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

const VIEW_KEY = "seedarr.hnr.queueView";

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
  const pct = item.requirementMet ? 100 : 0;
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
    </div>
  );
}

export function HnrQueuePanel() {
  const navigate = useNavigate();
  const { data: plugins } = useHnrPlugins();
  const { data: queue, isLoading } = useHnrActiveQueue();
  const [view, setView] = useState<HnrViewMode>(() =>
    readHnrView(VIEW_KEY, "list"),
  );
  const pluginList = Array.isArray(plugins) ? plugins : [];
  const items = useMemo(
    () => (Array.isArray(queue) ? queue : []),
    [queue],
  );

  const setMode = (mode: HnrViewMode) => {
    setView(mode);
    writeHnrView(VIEW_KEY, mode);
  };

  const totals = useMemo(() => {
    return {
      active: items.length,
      met: items.filter((item) => item.requirementMet).length,
      remaining: items.filter((item) => !item.requirementMet).length,
      cleanup: items.filter((item) => item.cleanupEligible).length,
    };
  }, [items]);

  const requiredRatioFor = (pluginId: string): number | null => {
    return (
      pluginList.find((plugin) => plugin.id === pluginId)?.stats
        ?.requiredRatio ?? null
    );
  };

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
            {totals.active} active · {totals.met} requirement met · {totals.remaining}{" "}
            days remaining · {totals.cleanup} ready to remove. This mirrors the
            tracker active torrents page. Added torrents stay on the Torrents page.
          </p>
        </div>
        <div className="view-toggle">
          <button
            type="button"
            className={`view-toggle-btn${view === "list" ? " active" : ""}`}
            onClick={() => setMode("list")}
            title="List view"
            aria-pressed={view === "list"}
          >
            <TableIcon size={14} />
          </button>
          <button
            type="button"
            className={`view-toggle-btn${view === "card" ? " active" : ""}`}
            onClick={() => setMode("card")}
            title="Card view"
            aria-pressed={view === "card"}
          >
            <GridIcon size={14} />
          </button>
        </div>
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
                <th className="hnr-table-poster"></th>
                <th>Title</th>
                <th>Tracker</th>
                <th>Requirement</th>
                <th>Local status</th>
                <th>Ratio</th>
                <th>Last action</th>
                <th>Status</th>
              </tr>
            </thead>
            <tbody>
              {items.map((item) => (
                <tr
                  key={item.queueKey}
                  onClick={() => {
                    if (item.torrentId) {
                      navigate(`/torrents?select=${item.torrentId}`);
                    }
                  }}
                  style={{ cursor: item.torrentId ? "pointer" : "default" }}
                >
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
                    <span className={stateBadgeClass(item.localState || "Unmatched")}>
                      {stateLabel(item.localState || "Unmatched")}
                    </span>
                  </td>
                  <td>
                    {formatRatioTarget(
                      item.ratio ?? item.torrentRatio,
                      requiredRatioFor(item.pluginId),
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
          {items.map((item) => (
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
                    item.ratio ?? item.torrentRatio,
                    requiredRatioFor(item.pluginId),
                  )}
                  {" · last action "}
                  {item.lastActionAt ? formatAgo(item.lastActionAt) : "unknown"}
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
