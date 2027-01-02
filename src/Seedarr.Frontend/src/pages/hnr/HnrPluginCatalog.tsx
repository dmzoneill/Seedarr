import { useState } from "react";
import { useRefreshHnrPlugin, type HnrPluginCatalogItem } from "../../api/hnr";
import { TableIcon, GridIcon } from "../../components/icons/UIIcons";
import { HnrFavicon } from "./HnrFavicon";
import {
  clearanceLabel,
  formatAgo,
  healthTone,
  pluginStats,
  readHnrView,
  writeHnrView,
  type HnrViewMode,
} from "./hnrViewUtils";

const VIEW_KEY = "seedarr.hnr.pluginView";

function Stat({ label, value }: { label: string; value: string | number }) {
  return (
    <div>
      <div
        style={{
          fontSize: "0.7rem",
          color: "var(--text-muted, #888)",
          textTransform: "uppercase",
        }}
      >
        {label}
      </div>
      <div style={{ fontWeight: 600 }}>{value}</div>
    </div>
  );
}

function catalogHealth(plugin: HnrPluginCatalogItem, health?: string | null) {
  if (plugin.id === "privatehd" && health !== "ok") {
    return "awaiting browser relay";
  }

  return health || "never scraped";
}

function catalogScrape(
  plugin: HnrPluginCatalogItem,
  scrapedAt?: string | null,
) {
  if (plugin.id === "privatehd" && !scrapedAt) {
    return "not yet";
  }

  return formatAgo(scrapedAt);
}

function PluginStatsRow({ plugin }: { plugin: HnrPluginCatalogItem }) {
  const stats = pluginStats(plugin);
  const trackerTorrentCount = stats.trackerTorrentCount ?? stats.queueCount;
  return (
    <div
      style={{
        display: "grid",
        gridTemplateColumns: "repeat(auto-fit, minmax(90px, 1fr))",
        gap: "0.75rem",
        marginTop: "0.75rem",
        fontSize: "0.85rem",
      }}
    >
      <Stat label="Total" value={trackerTorrentCount} />
      <Stat label="Locked" value={stats.obligatedCount} />
      <Stat label="Missing" value={stats.missingCount} />
      <Stat label="Rows scraped" value={stats.lastRowCount} />
      <Stat label="Poll" value={`${stats.pollIntervalMinutes}m`} />
      <Stat label="Rule" value={clearanceLabel(stats)} />
    </div>
  );
}

function PluginActions({
  plugin,
  onOpen,
}: {
  plugin: HnrPluginCatalogItem;
  onOpen: () => void;
}) {
  const refresh = useRefreshHnrPlugin(plugin.id);
  return (
    <div className="hnr-plugin-cell">
      <button type="button" className="btn btn-secondary" onClick={onOpen}>
        Settings
      </button>
      {plugin.enabled && plugin.id !== "privatehd" ? (
        <button
          type="button"
          className="btn btn-secondary"
          onClick={() => {
            refresh.mutate();
          }}
          disabled={refresh.isPending}
        >
          {refresh.isPending ? "Refreshing..." : "Refresh now"}
        </button>
      ) : null}
    </div>
  );
}

export function HnrPluginCatalog({
  plugins,
  onOpen,
}: {
  plugins: HnrPluginCatalogItem[];
  onOpen: (id: string) => void;
}) {
  const [view, setView] = useState<HnrViewMode>(() =>
    readHnrView(VIEW_KEY, "card"),
  );

  const setMode = (mode: HnrViewMode) => {
    setView(mode);
    writeHnrView(VIEW_KEY, mode);
  };

  return (
    <div>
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
          <h2 style={{ margin: 0 }}>Hit and Run plugins</h2>
          <p
            style={{ margin: "0.35rem 0 0", color: "var(--text-muted, #888)" }}
          >
            Enable a plugin when that tracker is in use. The plugin is the
            decider while a torrent is on the tracker HnR list. Inbuilt ratio
            and seed-time rules remain the fallback.
          </p>
        </div>
        <div style={{ display: "flex", gap: "0.5rem", alignItems: "center" }}>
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

      {plugins.length === 0 ? (
        <div className="card">
          <p>
            No concrete tracker plugins are installed yet. The generic engine is
            ready: each tracker will appear here with its own settings, parsed
            HnR list, and debug output.
          </p>
        </div>
      ) : view === "list" ? (
        <div className="card hnr-table-wrap">
          <table className="hnr-table">
            <thead>
              <tr>
                <th>Plugin</th>
                <th>Status</th>
                <th>Health</th>
                <th>Last scrape</th>
                <th>Total</th>
                <th>Locked</th>
                <th>Missing</th>
                <th>Rule</th>
                <th></th>
              </tr>
            </thead>
            <tbody>
              {plugins.map((plugin) => {
                const stats = pluginStats(plugin);
                return (
                  <tr key={plugin.id}>
                    <td className="hnr-table-title">
                      <div className="hnr-plugin-cell">
                        <HnrFavicon
                          pluginId={plugin.id}
                          displayName={plugin.displayName}
                          faviconUrl={plugin.faviconUrl}
                          size={22}
                        />
                        <div className="hnr-title-text">
                          <div className="hnr-title-primary">
                            {plugin.displayName}
                          </div>
                          <div className="hnr-title-secondary">
                            {plugin.hosts.slice(0, 2).join(", ")}
                          </div>
                        </div>
                      </div>
                    </td>
                    <td>{plugin.enabled ? "Enabled" : "Disabled"}</td>
                    <td
                      style={{
                        color: healthTone(
                          catalogHealth(plugin, stats.lastHealth),
                        ),
                      }}
                    >
                      {catalogHealth(plugin, stats.lastHealth)}
                    </td>
                    <td>{catalogScrape(plugin, stats.lastScrapedAt)}</td>
                    <td>{stats.trackerTorrentCount ?? stats.queueCount}</td>
                    <td>{stats.obligatedCount}</td>
                    <td>{stats.missingCount}</td>
                    <td>{clearanceLabel(stats)}</td>
                    <td>
                      <PluginActions
                        plugin={plugin}
                        onOpen={() => {
                          onOpen(plugin.id);
                        }}
                      />
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      ) : (
        <div
          style={{
            display: "grid",
            gridTemplateColumns: "repeat(auto-fill, minmax(320px, 1fr))",
            gap: "1rem",
          }}
        >
          {plugins.map((plugin) => {
            const stats = pluginStats(plugin);
            return (
              <div
                key={plugin.id}
                className="card"
                style={{ border: "1px solid var(--border, #333)" }}
              >
                <div
                  style={{
                    display: "flex",
                    justifyContent: "space-between",
                    gap: "0.75rem",
                  }}
                >
                  <button
                    type="button"
                    onClick={() => {
                      onOpen(plugin.id);
                    }}
                    style={{
                      display: "flex",
                      gap: "0.75rem",
                      alignItems: "center",
                      background: "transparent",
                      border: 0,
                      color: "inherit",
                      textAlign: "left",
                      cursor: "pointer",
                      padding: 0,
                    }}
                  >
                    <HnrFavicon
                      pluginId={plugin.id}
                      displayName={plugin.displayName}
                      faviconUrl={plugin.faviconUrl}
                      size={32}
                    />
                    <div>
                      <strong>{plugin.displayName}</strong>
                      <div
                        style={{
                          fontSize: "0.8rem",
                          color: "var(--text-muted, #888)",
                        }}
                      >
                        {plugin.siteUrl || plugin.hosts[0]}
                      </div>
                    </div>
                  </button>
                  <span
                    style={{
                      color: plugin.enabled
                        ? "#4ade80"
                        : "var(--text-muted, #888)",
                    }}
                  >
                    {plugin.enabled ? "Enabled" : "Disabled"}
                  </span>
                </div>
                <div
                  style={{
                    marginTop: "0.5rem",
                    color: healthTone(catalogHealth(plugin, stats.lastHealth)),
                    fontSize: "0.85rem",
                  }}
                >
                  {catalogHealth(plugin, stats.lastHealth)} · scraped{" "}
                  {catalogScrape(plugin, stats.lastScrapedAt)}
                  {plugin.id !== "privatehd" && stats.lastError
                    ? ` · ${stats.lastError}`
                    : ""}
                </div>
                <PluginStatsRow plugin={plugin} />
                <div style={{ marginTop: "0.9rem" }}>
                  <PluginActions
                    plugin={plugin}
                    onOpen={() => onOpen(plugin.id)}
                  />
                </div>
              </div>
            );
          })}
        </div>
      )}
    </div>
  );
}
