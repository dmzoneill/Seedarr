import { useMemo, useState } from "react";
import { Link, useNavigate } from "react-router";
import { useHnrPlugins, useHnrQueue, type HnrQueueItem } from "../api/hnr";
import MediaArtwork from "../components/MediaArtwork";
import { TableIcon, GridIcon } from "../components/icons/UIIcons";
import { formatBytes, formatRatio } from "../utils/formatters";
import { HnrFavicon } from "./hnr/HnrFavicon";
import {
  formatAgo,
  pluginStats,
  readHnrView,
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

function QueueMeta({ item }: { item: HnrQueueItem }) {
  const title = item.mediaTitle || item.name;
  const year = item.year ? ` (${item.year})` : "";
  return (
    <div>
      <div style={{ fontWeight: 700 }}>
        {title}
        {year}
      </div>
      {item.mediaTitle && item.mediaTitle !== item.name ? (
        <div style={{ fontSize: "0.8rem", color: "var(--text-muted, #888)" }}>{item.name}</div>
      ) : null}
      <div
        style={{
          display: "flex",
          gap: "0.45rem",
          flexWrap: "wrap",
          marginTop: "0.35rem",
          fontSize: "0.8rem",
          color: "var(--text-muted, #888)",
        }}
      >
        {item.category ? <span>{item.category}</span> : null}
        {item.source ? <span>{item.source}</span> : null}
        {item.rating ? <span>{item.rating.toFixed(1)}</span> : null}
        {item.sizeBytes ? <span>{formatBytes(item.sizeBytes)}</span> : null}
        {(item.genres || []).slice(0, 3).map((genre) => (
          <span key={genre}>{genre}</span>
        ))}
      </div>
    </div>
  );
}

function RemainingBar({ item }: { item: HnrQueueItem }) {
  const pct = Math.round((item.progress ?? 0) * 100);
  return (
    <div>
      <div style={{ display: "flex", justifyContent: "space-between", fontSize: "0.8rem" }}>
        <span>{item.remainingLabel}</span>
        <span>{formatRatio(item.ratio ?? item.torrentRatio ?? 0)}</span>
      </div>
      <div
        style={{
          height: 6,
          borderRadius: 99,
          background: "rgba(255,255,255,0.08)",
          overflow: "hidden",
          marginTop: 4,
        }}
      >
        <div
          style={{
            width: `${pct}%`,
            height: "100%",
            background: pct >= 100 ? "#4ade80" : "#60a5fa",
          }}
        />
      </div>
    </div>
  );
}

export default function HnrQueue() {
  const navigate = useNavigate();
  const { data: plugins } = useHnrPlugins();
  const { data: queue, isLoading } = useHnrQueue();
  const [view, setView] = useState<HnrViewMode>(() => readHnrView(VIEW_KEY, "card"));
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
      missing: items.filter((item) => item.state === "Missing" || item.state === "FilesMissing").length,
      locked: items.filter((item) => item.state === "Obligated").length,
    };
  }, [items]);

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
          <p style={{ margin: "0.35rem 0 0", color: "var(--text-muted, #888)" }}>
            {totals.queue} obligated · {totals.locked} locked · {totals.missing} missing. Tracker list
            is the source of truth until the row disappears.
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
            <div key={plugin.id} className="card" style={{ padding: "0.85rem" }}>
              <div style={{ display: "flex", gap: "0.6rem", alignItems: "center" }}>
                <HnrFavicon
                  pluginId={plugin.id}
                  displayName={plugin.displayName}
                  faviconUrl={plugin.faviconUrl}
                  size={24}
                />
                <strong>{plugin.displayName}</strong>
              </div>
              <div style={{ marginTop: "0.55rem", fontSize: "0.85rem", color: "var(--text-muted, #888)" }}>
                {stats.queueCount} on list · {stats.obligatedCount} locked · {stats.missingCount}{" "}
                missing · scrape {formatAgo(stats.lastScrapedAt)}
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
            No obligated torrents yet. Open a plugin, paste a site cookie, Save, then Refresh now.
          </p>
        </div>
      ) : view === "list" ? (
        <div className="card" style={{ overflowX: "auto" }}>
          <table className="table" style={{ width: "100%" }}>
            <thead>
              <tr>
                <th></th>
                <th>Title</th>
                <th>Plugin</th>
                <th>Remaining</th>
                <th>Ratio</th>
                <th>Last action</th>
                <th>State</th>
              </tr>
            </thead>
            <tbody>
              {items.map((item) => (
                <tr
                  key={item.id}
                  onClick={() => item.torrentId && navigate(`/torrents/${item.torrentId}`)}
                  style={{ cursor: item.torrentId ? "pointer" : "default" }}
                >
                  <td style={{ width: 52 }}>
                    <MediaArtwork
                      src={item.posterUrl}
                      title={item.mediaTitle || item.name}
                      category={item.category || item.source || undefined}
                      width={40}
                      height={60}
                      borderRadius="4px"
                    />
                  </td>
                  <td>
                    <QueueMeta item={item} />
                  </td>
                  <td>
                    <div style={{ display: "flex", gap: "0.4rem", alignItems: "center" }}>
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
                  <td>{formatRatio(item.ratio ?? item.torrentRatio ?? 0)}</td>
                  <td>{item.lastActionAt ? formatAgo(item.lastActionAt) : "-"}</td>
                  <td>{stateLabel(item.state)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : (
        <div
          style={{
            display: "grid",
            gridTemplateColumns: "repeat(auto-fill, minmax(260px, 1fr))",
            gap: "1rem",
          }}
        >
          {items.map((item) => (
            <button
              key={item.id}
              type="button"
              className="card"
              onClick={() => item.torrentId && navigate(`/torrents/${item.torrentId}`)}
              style={{
                padding: 0,
                overflow: "hidden",
                textAlign: "left",
                color: "inherit",
                cursor: item.torrentId ? "pointer" : "default",
              }}
            >
              <MediaArtwork
                src={item.posterUrl}
                title={item.mediaTitle || item.name}
                category={item.category || item.source || undefined}
                aspectRatio="2 / 3"
              />
              <div style={{ padding: "0.85rem" }}>
                <div style={{ display: "flex", justifyContent: "space-between", gap: "0.5rem" }}>
                  <QueueMeta item={item} />
                  <HnrFavicon
                    pluginId={item.pluginId}
                    displayName={item.pluginDisplayName || item.pluginId}
                    faviconUrl={item.pluginFaviconUrl}
                    size={20}
                  />
                </div>
                {item.overview ? (
                  <p
                    style={{
                      fontSize: "0.8rem",
                      color: "var(--text-muted, #888)",
                      display: "-webkit-box",
                      WebkitLineClamp: 3,
                      WebkitBoxOrient: "vertical",
                      overflow: "hidden",
                    }}
                  >
                    {item.overview}
                  </p>
                ) : null}
                <RemainingBar item={item} />
                <div style={{ marginTop: "0.5rem", fontSize: "0.8rem", color: "var(--text-muted, #888)" }}>
                  {stateLabel(item.state)} · last action{" "}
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
