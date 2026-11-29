import { useEffect, useMemo, useState } from "react";
import {
  useHnrPlugin,
  useHnrPlugins,
  useHnrQueue,
  useRefreshHnrPlugin,
  useSaveHnrPlugin,
  useTestHnrPlugin,
  type HnrPluginSettings,
  type HnrPollResponse,
} from "../../api/hnr";

export function HnrTab() {
  const { data: plugins, isLoading, isError, error, refetch } = useHnrPlugins();
  const { data: queue } = useHnrQueue();
  const [selectedId, setSelectedId] = useState<string | null>(null);

  if (isLoading) {
    return <p>Loading Hit and Run plugins...</p>;
  }

  if (isError) {
    return (
      <div className="card">
        <h2 style={{ marginTop: 0 }}>Hit and Run plugins</h2>
        <p>Could not load tracker plugins: {error instanceof Error ? error.message : "unknown error"}.</p>
        <button type="button" className="btn btn-secondary" onClick={() => refetch()}>
          Retry
        </button>
      </div>
    );
  }

  if (selectedId) {
    return (
      <HnrPluginPage
        pluginId={selectedId}
        onBack={() => setSelectedId(null)}
      />
    );
  }

  return (
    <div>
      <p style={{ color: "var(--text-muted, #888)" }}>
        Enable a plugin when that tracker is in use. The plugin is the decider
        while a torrent is on the tracker HnR list. Inbuilt ratio and seed-time
        rules remain the fallback.
      </p>
      <HnrQueueTable items={queue || []} />
      {(!plugins || plugins.length === 0) && (
        <div className="card">
          <h2 style={{ marginTop: 0 }}>Hit and Run plugins</h2>
          <p>
            No concrete tracker plugins are installed yet. The generic engine is
            ready: each tracker will appear here with its own settings, parsed HnR
            list, and debug output.
          </p>
        </div>
      )}
      <div style={{ display: "grid", gap: "1rem" }}>
        {(plugins ?? []).map((plugin) => (
          <button
            key={plugin.id}
            type="button"
            className="card"
            onClick={() => setSelectedId(plugin.id)}
            style={{
              textAlign: "left",
              cursor: "pointer",
              border: "1px solid var(--border, #333)",
            }}
          >
            <div style={{ display: "flex", justifyContent: "space-between" }}>
              <strong>{plugin.displayName}</strong>
              <span>{plugin.enabled ? "Enabled" : "Disabled"}</span>
            </div>
            <div style={{ fontSize: "0.85rem", color: "var(--text-muted, #888)" }}>
              {plugin.hosts.join(", ")} · {plugin.lastRowCount} row(s) ·{" "}
              {plugin.lastHealth || "never scraped"}
            </div>
          </button>
        ))}
      </div>
    </div>
  );
}

function HnrQueueTable({
  items,
}: {
  items: Array<{
    id: number;
    pluginId: string;
    name: string;
    state: string;
    remainingLabel: string;
    ratio?: number | null;
    lastActionAt?: string | null;
  }>;
}) {
  return (
    <div className="card" style={{ marginBottom: "1.5rem" }}>
      <h2 style={{ marginTop: 0 }}>HnR queue</h2>
      {items.length === 0 ? (
        <p>No obligated torrents yet. Enable a plugin and Refresh to populate this list.</p>
      ) : (
        <div style={{ overflowX: "auto" }}>
          <table className="table" style={{ width: "100%" }}>
            <thead>
              <tr>
                <th>Name</th>
                <th>Plugin</th>
                <th>Remaining</th>
                <th>Ratio</th>
                <th>Last action</th>
                <th>State</th>
              </tr>
            </thead>
            <tbody>
              {items.map((item) => (
                <tr key={item.id}>
                  <td>{item.name}</td>
                  <td>{item.pluginId}</td>
                  <td>{item.remainingLabel}</td>
                  <td>{item.ratio ?? "-"}</td>
                  <td>{item.lastActionAt || "-"}</td>
                  <td>{item.state}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}

function HnrPluginPage({
  pluginId,
  onBack,
}: {
  pluginId: string;
  onBack: () => void;
}) {
  const { data, isLoading } = useHnrPlugin(pluginId);
  const save = useSaveHnrPlugin(pluginId);
  const test = useTestHnrPlugin(pluginId);
  const refresh = useRefreshHnrPlugin(pluginId);
  const [settings, setSettings] = useState<HnrPluginSettings | null>(null);
  const [poll, setPoll] = useState<HnrPollResponse | null>(null);

  useEffect(() => {
    if (data?.settings) {
      setSettings({
        ...data.settings,
        extra: { ...(data.settings.extra || {}) },
      });
    }
  }, [data]);

  const columns = data?.listColumns || [];
  const extraSchema = data?.extraSettingsSchema || [];
  const rows = poll?.rows || [];

  const health = useMemo(() => {
    if (poll?.trace) {
      return poll.success ? "session OK" : poll.error || "failed";
    }
    return data?.lastHealth || "never scraped";
  }, [data, poll]);

  if (isLoading || !data || !settings) {
    return <p>Loading plugin...</p>;
  }

  const update = (patch: Partial<HnrPluginSettings>) =>
    setSettings((current) => (current ? { ...current, ...patch } : current));

  return (
    <div>
      <button type="button" className="btn btn-secondary" onClick={onBack}>
        Back to catalog
      </button>
      <div
        style={{
          display: "flex",
          justifyContent: "space-between",
          gap: "1rem",
          flexWrap: "wrap",
          margin: "1rem 0",
        }}
      >
        <div>
          <h2 style={{ margin: 0 }}>{data.displayName}</h2>
          <p style={{ margin: "0.25rem 0 0", color: "var(--text-muted, #888)" }}>
            {health}
            {data.lastScrapedAt ? ` · last scrape ${data.lastScrapedAt}` : ""}
          </p>
        </div>
        <div style={{ display: "flex", gap: "0.5rem" }}>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => test.mutate(undefined, { onSuccess: setPoll })}
            disabled={test.isPending}
          >
            Test
          </button>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => refresh.mutate(undefined, { onSuccess: setPoll })}
            disabled={refresh.isPending}
          >
            Refresh now
          </button>
          <button
            type="button"
            className="btn btn-primary"
            onClick={() => save.mutate(settings)}
            disabled={save.isPending}
          >
            Save
          </button>
        </div>
      </div>

      <section className="card" style={{ marginBottom: "1.5rem" }}>
        <h3>Settings</h3>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          <input
            type="checkbox"
            checked={settings.enabled}
            onChange={(e) => update({ enabled: e.target.checked })}
          />{" "}
          Enabled
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Cookie paste
          <textarea
            value={settings.cookie || ""}
            onChange={(e) => update({ cookie: e.target.value })}
            rows={3}
            style={{ width: "100%" }}
            placeholder={data.cookiePresent ? "Cookie present. Paste to replace." : "uid=...; pass=..."}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Username
          <input
            value={settings.username || ""}
            onChange={(e) => update({ username: e.target.value })}
            style={{ width: "100%" }}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Password
          <input
            type="password"
            value={settings.password || ""}
            onChange={(e) => update({ password: e.target.value })}
            style={{ width: "100%" }}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Linked indexer id
          <input
            type="number"
            value={settings.linkedIndexerId ?? ""}
            onChange={(e) =>
              update({
                linkedIndexerId: e.target.value ? Number(e.target.value) : null,
              })
            }
            style={{ width: "100%" }}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Poll interval (minutes)
          <input
            type="number"
            value={settings.pollIntervalMinutes}
            onChange={(e) =>
              update({ pollIntervalMinutes: Number(e.target.value) || 45 })
            }
            style={{ width: "100%" }}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          <input
            type="checkbox"
            checked={settings.autoAddTorrent}
            onChange={(e) => update({ autoAddTorrent: e.target.checked })}
          />{" "}
          Auto-add missing .torrent files
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          <input
            type="checkbox"
            checked={settings.autoDownloadPayload}
            onChange={(e) => update({ autoDownloadPayload: e.target.checked })}
          />{" "}
          Auto-download payload from the swarm
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Payload size cap (GB)
          <input
            type="number"
            value={Math.round((settings.sizeCapBytes || 0) / (1024 * 1024 * 1024))}
            onChange={(e) =>
              update({
                sizeCapBytes: Math.max(0, Number(e.target.value) || 0) * 1024 * 1024 * 1024,
              })
            }
            style={{ width: "100%" }}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          <input
            type="checkbox"
            checked={settings.includeHtmlInDebug}
            onChange={(e) => update({ includeHtmlInDebug: e.target.checked })}
          />{" "}
          Include HTML in debug
        </label>
        {extraSchema.map((field) => (
          <label key={field.key} style={{ display: "block", marginBottom: "0.75rem" }}>
            {field.label}
            {field.type === "boolean" ? (
              <input
                type="checkbox"
                checked={settings.extra[field.key] === "true"}
                onChange={(e) =>
                  update({
                    extra: {
                      ...settings.extra,
                      [field.key]: e.target.checked ? "true" : "false",
                    },
                  })
                }
              />
            ) : (
              <input
                type={field.secret ? "password" : field.type === "number" ? "number" : "text"}
                value={settings.extra[field.key] ?? field.defaultValue ?? ""}
                onChange={(e) =>
                  update({
                    extra: { ...settings.extra, [field.key]: e.target.value },
                  })
                }
                style={{ width: "100%" }}
              />
            )}
            {field.helpText ? (
              <div style={{ fontSize: "0.8rem", color: "var(--text-muted, #888)" }}>
                {field.helpText}
              </div>
            ) : null}
          </label>
        ))}
      </section>

      <section className="card" style={{ marginBottom: "1.5rem" }}>
        <h3>Parsed torrents from tracker HnR page</h3>
        {rows.length === 0 ? (
          <p>Run Test to parse the tracker page without adding torrents.</p>
        ) : (
          <div style={{ overflowX: "auto" }}>
            <table className="table" style={{ width: "100%" }}>
              <thead>
                <tr>
                  {columns.map((column) => (
                    <th key={column.key}>{column.label}</th>
                  ))}
                  <th>Seedarr</th>
                </tr>
              </thead>
              <tbody>
                {rows.map((row) => (
                  <tr key={`${row.externalId}-${row.name}`}>
                    {columns.map((column) => (
                      <td key={column.key}>
                        {cellValue(row as unknown as Record<string, unknown>, column.field || column.key)}
                      </td>
                    ))}
                    <td>{row.seedarrState || "-"}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="card">
        <h3>Debug</h3>
        {!poll?.trace ? (
          <p>Test or Refresh to capture a debug trace.</p>
        ) : (
          <>
            <p>
              HTTP {poll.trace.http?.at(-1)?.status ?? "-"} · {poll.trace.parse?.rowsEmitted ?? 0} rows ·{" "}
              {poll.trace.match?.matched ?? 0} matched · {poll.trace.match?.missing ?? 0} missing
            </p>
            <pre
              style={{
                maxHeight: 320,
                overflow: "auto",
                background: "rgba(0,0,0,0.25)",
                padding: "0.75rem",
                fontSize: "0.8rem",
              }}
            >
              {(poll.trace.log || [])
                .map((line) => `${line.timestamp}  ${line.message}`)
                .join("\n")}
            </pre>
            {poll.trace.htmlPreview ? (
              <details>
                <summary>Raw HTML preview</summary>
                <pre style={{ maxHeight: 240, overflow: "auto", fontSize: "0.75rem" }}>
                  {poll.trace.htmlPreview}
                </pre>
              </details>
            ) : null}
          </>
        )}
      </section>
    </div>
  );
}

function cellValue(row: Record<string, unknown>, field: string): string {
  const mapped: Record<string, string> = {
    name: "name",
    remaining: "remainingLabel",
    required: "requiredSeedSeconds",
    ratio: "ratio",
    lastAction: "lastActionAt",
    current: "currentSeedSeconds",
  };
  const key = mapped[field] || field;
  const value = row[key];
  if (value === null || value === undefined || value === "") {
    return "-";
  }
  return String(value);
}
