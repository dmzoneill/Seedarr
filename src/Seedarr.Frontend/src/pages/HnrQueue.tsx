import { useMemo, useState } from "react";
import { Link, useNavigate } from "react-router";
import { useHnrPlugins, useHnrQueue, type HnrQueueItem } from "../api/hnr";
import MediaArtwork from "../components/MediaArtwork";
import { TableIcon, GridIcon } from "../components/icons/UIIcons";
import { formatBytes } from "../utils/formatters";
import { HnrFavicon } from "./hnr/HnrFavicon";
import {
  formatAgo,
  formatRatioTarget,
  pluginStats,
  readHnrView,
  remainingPercent,
  stateBadgeClass,
  writeHnrView,
  type HnrViewMode,
} from "./hnr/hnrViewUtils";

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
    default:
      return state;
  }
}

function displayTitle(item: HnrQueueItem): string {
  const title = item.mediaTitle || item.name;
  return item.year ? `${title} (${item.year})` : title;
}

function QueueMeta({
  item,
  compact = false,
}: {
  item: HnrQueueItem;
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

function RemainingBar({ item }: { item: HnrQueueItem }) {
  const pct = remainingPercent(
    item.progress,
    item.remainingSeedSeconds,
    item.requiredSeedSeconds,
  );
  return (
    <div className="hnr-remaining">
      <div className="hnr-remaining-bar" title={`${pct}% seeded`}>
        <div
          className={`hnr-remaining-fill${pct >= 100 ? " complete" : ""}`}
          style={{ width: `${pct}%` }}
        />
      </div>
      <span className="hnr-remaining-label">{item.remainingLabel}</span>
    </div>
  );
}

export default function HnrQueue() {
  const navigate = useNavigate();
  const { data: plugins } = useHnrPlugins();
  const { data: queue, isLoading } = useHnrQueue();
  const [view, setView] = useState<HnrViewMode>(() =>
    readHnrView(VIEW_KEY, "card"),
  );
  const pluginList = Array.isArray(plugins) ? plugins : [];
  const items = Array.isArray(queue) ? queue : [];
  const enabled = pluginList.filter((plugin) => plugin.enabled);

  const setMode = (mode: HnrViewMode) => {
    setView(mode);
    writeHnrView(VIEW_KEY, mode);
  };

  const totals = useMemo(() => {
    return {
      queue: items.length,
      missing: items.filter(
        (item) => item.state === "Missing" || item.state === "FilesMissing",
      ).length,
      locked: items.filter((item) => item.state === "Obligated").length,
    };
  }, [items]);

  const requiredRatioFor = (pluginId: string): number | null => {
    return (
      pluginList.find((plugin) => plugin.id === pluginId)?.stats
        ?.requiredRatio ?? null
    );
  };

  if (enabled.length === 0) {
    return (
      <div className="content-area" style={{ padding: "1.5rem" }}>
        <h1>Hit and Run</h1>
        <p>Enable a tracker plugin under Settings to populate this queue.</p>
        <Link to="/settings/hnr" className="btn btn-primary">
          Open plugin settings
        </Link>
      </div>
    );
  }

  return (
    <div className="content-area" style={{ padding: "1.5rem" }}>
      <div
        style={{
          display: "flex",
          justifyContent: "space-between",
          gap: "1rem",
          alignItems: "center",
          flexWrap: "wrap",
          marginBottom: "1.25rem",
        }}
      >
        <div>
          <h1 style={{ margin: 0 }}>Hit and Run</h1>
          <p
            style={{ margin: "0.35rem 0 0", color: "var(--text-muted, #888)" }}
          >
            {totals.queue} obligated · {totals.locked} locked · {totals.missing}{" "}
            missing. Tracker list is the source of truth until the row
            disappears.
          </p>
        </div>
        <div style={{ display: "flex", gap: "0.5rem", alignItems: "center" }}>
          <Link to="/settings/hnr" className="btn btn-secondary">
            Plugin settings
          </Link>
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
      </div>

      <div
        style={{
          display: "grid",
          gridTemplateColumns: "repeat(auto-fit, minmax(220px, 1fr))",
          gap: "0.75rem",
          marginBottom: "1.25rem",
        }}
      >
        {enabled.map((plugin) => {
          const stats = pluginStats(plugin);
          return (
            <div
              key={plugin.id}
              className="card"
              style={{ padding: "0.85rem" }}
            >
              <div className="hnr-plugin-cell">
                <HnrFavicon
                  pluginId={plugin.id}
                  displayName={plugin.displayName}
                  faviconUrl={plugin.faviconUrl}
                  size={24}
                />
                <strong>{plugin.displayName}</strong>
              </div>
              <div
                style={{
                  marginTop: "0.55rem",
                  fontSize: "0.85rem",
                  color: "var(--text-muted, #888)",
                }}
              >
                {stats.queueCount} on list · {stats.obligatedCount} locked ·{" "}
                {stats.missingCount} missing · scrape{" "}
                {formatAgo(stats.lastScrapedAt)}
              </div>
            </div>
          );
        })}
      </div>

      {isLoading ? (
        <p>Loading HnR queue...</p>
      ) : items.length === 0 ? (
        <div className="card">
          <p>
            No obligated torrents yet. Open a plugin, paste a site cookie, Save,
            then Refresh now.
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
                <th>Remaining</th>
                <th>Ratio</th>
                <th>Last action</th>
                <th>Status</th>
              </tr>
            </thead>
            <tbody>
              {items.map((item) => (
                <tr
                  key={item.id}
                  onClick={() =>
                    item.torrentId &&
                    navigate(`/torrents?select=${item.torrentId}`)
                  }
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
                    <RemainingBar item={item} />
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
                      {stateLabel(item.state)}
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
              key={item.id}
              type="button"
              className="card hnr-card"
              onClick={() =>
                item.torrentId && navigate(`/torrents?select=${item.torrentId}`)
              }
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
                <RemainingBar item={item} />
                <div className="hnr-card-meta">
                  <span className={stateBadgeClass(item.state)}>
                    {stateLabel(item.state)}
                  </span>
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
    </div>
  );
}
