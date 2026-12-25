import { useEffect, useMemo, useState } from "react";
import {
  useHnrPlugin,
  useHnrPlugins,
  useRefreshHnrPlugin,
  useCreateHnrBrowserRelayPair,
  useSaveHnrPlugin,
  useTestHnrPlugin,
  useHnrQueue,
  type HnrPluginSettings,
  type HnrPollResponse,
} from "../../api/hnr";
import { HnrPluginCatalog } from "../hnr/HnrPluginCatalog";
import { HnrFavicon } from "../hnr/HnrFavicon";
import { stateBadgeClass } from "../hnr/hnrViewUtils";

export function HnrTab() {
  const { data: plugins, isLoading, isError, error, refetch } = useHnrPlugins();
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const pluginList = Array.isArray(plugins) ? plugins : [];

  if (isLoading) {
    return <p>Loading Hit and Run plugins...</p>;
  }

  if (isError) {
    return (
      <div className="card">
        <h2 style={{ marginTop: 0 }}>Hit and Run plugins</h2>
        <p>
          Could not load tracker plugins:{" "}
          {error instanceof Error ? error.message : "unknown error"}.
        </p>
        <button
          type="button"
          className="btn btn-secondary"
          onClick={() => refetch()}
        >
          Retry
        </button>
      </div>
    );
  }

  if (selectedId) {
    return (
      <HnrPluginPage pluginId={selectedId} onBack={() => { setSelectedId(null); }} />
    );
  }

  return (
    <div>
      <HnrPluginCatalog plugins={pluginList} onOpen={setSelectedId} />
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
  const { data: cleanupQueue } = useHnrQueue();
  const save = useSaveHnrPlugin(pluginId);
  const test = useTestHnrPlugin(pluginId);
  const refresh = useRefreshHnrPlugin(pluginId);
  const relay = useCreateHnrBrowserRelayPair(pluginId);
  const [settings, setSettings] = useState<HnrPluginSettings | null>(null);
  const [poll, setPoll] = useState<HnrPollResponse | null>(null);
  const [relayPair, setRelayPair] = useState<{ pairingCode: string; expiresAt: string } | null>(null);

  useEffect(() => {
    if (data?.settings) {
      setSettings({
        ...data.settings,
        extra: { ...(data.settings.extra || {}) },
      });
    }
    if (data?.lastPoll) {
      setPoll(data.lastPoll);
    }
  }, [data]);

  const columns = data?.listColumns || [];
  const extraSchema = data?.extraSettingsSchema || [];
  const extra = settings?.extra ?? {};
  const rows = poll?.rows || [];
  const persistedCleanupCandidates = (cleanupQueue || [])
    .filter((item) => item.pluginId === data?.id && item.state === "CleanupPending")
    .map((item) => ({
      externalId: item.externalId,
      name: item.name,
      status: item.torrentStatus || "Seeding",
      requirementLabel: "Requirement met",
      requirementMet: true,
      torrentId: item.torrentId,
      seedarrState: "cleanup pending",
      matchReason: "persisted obligation",
      eligible: true,
      deleted: false,
      blockedReason: undefined,
    }));
  const cleanupCandidates = [
    ...(poll?.cleanupCandidates || []),
    ...persistedCleanupCandidates.filter(
      (persisted) =>
        !(poll?.cleanupCandidates || []).some(
          (candidate) => candidate.externalId === persisted.externalId,
        ),
    ),
  ];
  const cleanupEnabled = extra.deleteClearedTorrents === "true";

  const health = useMemo(() => {
    if (poll?.trace) {
      return poll.success ? "session OK" : poll.error || "failed";
    }
    return data?.lastHealth || "never scraped";
  }, [data, poll]);

  if (isLoading || !data || !settings) {
    return <p>Loading plugin...</p>;
  }

  const update = (patch: Partial<HnrPluginSettings>) => {
    setSettings((current) => (current ? { ...current, ...patch } : current));
  };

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
        <div style={{ display: "flex", gap: "0.75rem", alignItems: "center" }}>
          <HnrFavicon
            pluginId={data.id}
            displayName={data.displayName}
            faviconUrl={data.faviconUrl}
            size={28}
          />
          <div>
            <h2 style={{ margin: 0 }}>{data.displayName}</h2>
            <p
              style={{
                margin: "0.25rem 0 0",
                color: "var(--text-muted, #888)",
              }}
            >
              {health}
              {data.lastScrapedAt ? ` · last scrape ${data.lastScrapedAt}` : ""}
            </p>
          </div>
        </div>
        <div style={{ display: "flex", gap: "0.5rem" }}>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => { test.mutate(undefined, { onSuccess: setPoll }); }}
            disabled={test.isPending}
          >
            Test
          </button>
          <button
            type="button"
            className="btn btn-secondary"
            onClick={() => { refresh.mutate(undefined, { onSuccess: setPoll }); }}
            disabled={refresh.isPending}
          >
            Refresh now
          </button>
          <button
            type="button"
            className="btn btn-primary"
            onClick={() => {
              save.mutate(settings, {
                onSuccess: (detail) => {
                  if (detail?.lastPoll) {
                    setPoll(detail.lastPoll);
                  }
                },
              });
            }}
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
            onChange={(e) => { update({ enabled: e.target.checked }); }}
          />{" "}
          Enabled
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Cookie paste
          <textarea
            value={settings.cookie || ""}
            onChange={(e) => { update({ cookie: e.target.value }); }}
            rows={3}
            style={{ width: "100%" }}
            placeholder={
              data.cookiePresent
                ? "Cookie present. Paste to replace."
                : "uid=...; pass=..."
            }
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Username
          <input
            value={settings.username || ""}
            onChange={(e) => { update({ username: e.target.value }); }}
            style={{ width: "100%" }}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Password
          <input
            type="password"
            value={settings.password || ""}
            onChange={(e) => { update({ password: e.target.value }); }}
            style={{ width: "100%" }}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Linked indexer ID (not the PrivateHD PID)
          <input
            type="number"
            value={settings.linkedIndexerId ?? ""}
            onChange={(e) => {
              update({
                linkedIndexerId: e.target.value ? Number(e.target.value) : null,
              });
            }}
            style={{ width: "100%" }}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Poll interval (minutes)
          <input
            type="number"
            value={settings.pollIntervalMinutes}
            onChange={(e) => {
              update({ pollIntervalMinutes: Number(e.target.value) || 45 });
            }}
            style={{ width: "100%" }}
          />
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          <input
            type="checkbox"
            checked={settings.autoAddTorrent}
            onChange={(e) => { update({ autoAddTorrent: e.target.checked }); }}
          />{" "}
          Auto-add missing .torrent files
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          <input
            type="checkbox"
            checked={settings.autoDownloadPayload}
            onChange={(e) => { update({ autoDownloadPayload: e.target.checked }); }}
          />{" "}
          Auto-download payload from the swarm
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          Payload size cap (GB)
          <input
            type="number"
            value={Math.round(
              (settings.sizeCapBytes || 0) / (1024 * 1024 * 1024),
            )}
            onChange={(e) =>
              update({
                sizeCapBytes:
                  Math.max(0, Number(e.target.value) || 0) * 1024 * 1024 * 1024,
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
          <label
            key={field.key}
            style={{ display: "block", marginBottom: "0.75rem" }}
          >
            {field.label}
            {field.type === "boolean" ? (
              <input
                type="checkbox"
                checked={
                  (extra[field.key] ?? field.defaultValue ?? "false") ===
                  "true"
                }
                onChange={(e) =>
                  update({
                    extra: {
                      ...extra,
                      [field.key]: e.target.checked ? "true" : "false",
                    },
                  })
                }
              />
            ) : (
              <input
                type={
                  field.secret
                    ? "password"
                    : field.type === "number"
                      ? "number"
                      : "text"
                }
                value={extra[field.key] ?? field.defaultValue ?? ""}
                onChange={(e) =>
                  update({
                    extra: { ...extra, [field.key]: e.target.value },
                  })
                }
                style={{ width: "100%" }}
              />
            )}
            {field.helpText ? (
              <div
                style={{ fontSize: "0.8rem", color: "var(--text-muted, #888)" }}
              >
                {field.helpText}
              </div>
            ) : null}
          </label>
        ))}
      </section>
      <section className="card" style={{ marginBottom: "1.5rem" }}>
        <h3>Desktop Chrome browser relay</h3>
        <p>
          Use the normal Chrome session on your desktop to render an authenticated HnR page,
          without exporting cookies or passwords. Install the Seedarr Browser Relay extension,
          create a pairing code, then capture the current indexer tab from the extension popup.
        </p>
        <p style={{ color: "var(--text-muted, #888)" }}>
          Pairing is preview-only. It parses the imported page and does not add, delete, or
          change torrents.
        </p>
        <button
          type="button"
          className="btn btn-secondary"
          onClick={() => {
            relay.mutate(false, { onSuccess: (result) => setRelayPair(result) });
          }}
          disabled={relay.isPending}
        >
          {relay.isPending ? "Creating pairing code..." : "Create pairing code"}
        </button>
        {relayPair ? (
          <div style={{ marginTop: "0.75rem" }}>
            <strong>{relayPair.pairingCode}</strong>
            <div style={{ color: "var(--text-muted, #888)" }}>
              Expires {new Date(relayPair.expiresAt).toLocaleTimeString()}. The code can be claimed once.
            </div>
          </div>
        ) : null}
      </section>
      <section className="card" style={{ marginBottom: "1.5rem" }}>
        <h3>Parsed torrents from tracker HnR page</h3>
        {rows.length === 0 ? (
          <p>Run Test to parse the tracker page without adding torrents.</p>
        ) : (
          <div className="hnr-table-wrap">
            <table className="hnr-table">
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
                    {columns.map((column) => {
                      const value = cellValue(
                        row as unknown as Record<string, unknown>,
                        column.field || column.key,
                      );
                      const isName =
                        column.key === "name" || column.field === "name";
                      return (
                        <td
                          key={column.key}
                          className={isName ? "hnr-table-title" : undefined}
                          title={value}
                        >
                          {isName ? (
                            <div className="hnr-title-primary">{value}</div>
                          ) : (
                            value
                          )}
                        </td>
                      );
                    })}
                    <td>
                      <span className={stateBadgeClass(row.seedarrState || "")}>
                        {row.seedarrState || "-"}
                      </span>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}
      </section>

      <section className="card" style={{ marginBottom: "1.5rem" }}>
        <h3>IPTorrents active torrents cleanup</h3>
        <p>
          {cleanupEnabled
            ? "Deletion is enabled. Eligible torrents marked Requirement met are removed from Seedarr during Refresh."
            : "Deletion is off. Eligible torrents are listed here and will remain in Seedarr until you enable deletion and Refresh."}
        </p>
        {poll?.cleanup?.success === false ? (
          <p className="text-danger">
            Active torrents list was not available: {poll.cleanup.error || "unknown error"}.
          </p>
        ) : null}
        {cleanupCandidates.length === 0 ? (
          <p>No cleared active torrents were found in the latest scrape.</p>
        ) : (
          <div className="hnr-table-wrap">
            <table className="hnr-table">
              <thead>
                <tr>
                  <th>Torrent</th>
                  <th>Tracker</th>
                  <th>Seedarr</th>
                  <th>Match</th>
                </tr>
              </thead>
              <tbody>
                {cleanupCandidates.map((candidate) => (
                  <tr key={`${candidate.externalId}-${candidate.name}`}>
                    <td className="hnr-table-title">
                      <div className="hnr-title-primary">{candidate.name || "Unknown torrent"}</div>
                      {candidate.externalId ? <small>IPT #{candidate.externalId}</small> : null}
                    </td>
                    <td>
                      <div>{candidate.status || "-"}</div>
                      <small>{candidate.requirementLabel || "Requirement met"}</small>
                    </td>
                    <td>
                      <span className={stateBadgeClass(candidate.seedarrState || "")}>{candidate.deleted ? "deleted" : candidate.seedarrState || "-"}</span>
                      {candidate.blockedReason ? <div><small>{candidate.blockedReason}</small></div> : null}
                    </td>
                    <td>{candidate.matchReason || "-"}</td>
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
              HTTP {poll.trace.http?.[poll.trace.http.length - 1]?.status ?? "-"} ·{" "}
              {poll.trace.parse?.rowsEmitted ?? 0} rows ·{" "}
              {poll.trace.match?.matched ?? 0} matched ·{" "}
              {poll.trace.match?.missing ?? 0} missing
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
                <pre
                  style={{
                    maxHeight: 240,
                    overflow: "auto",
                    fontSize: "0.75rem",
                  }}
                >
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
