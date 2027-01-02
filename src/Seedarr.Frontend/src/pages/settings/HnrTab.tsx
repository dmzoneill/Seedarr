import { useEffect, useMemo, useState } from "react";
import {
  useHnrPlugin,
  useHnrPlugins,
  useRefreshHnrPlugin,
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
  const { data, isLoading, isFetching, refetch } = useHnrPlugin(pluginId);
  const { data: cleanupQueue } = useHnrQueue();
  const save = useSaveHnrPlugin(pluginId);
  const test = useTestHnrPlugin(pluginId);
  const refresh = useRefreshHnrPlugin(pluginId);
  const [settings, setSettings] = useState<HnrPluginSettings | null>(null);
  const [poll, setPoll] = useState<HnrPollResponse | null>(null);
  const [actionStatus, setActionStatus] = useState<string | null>(null);

  useEffect(() => {
    if (data?.settings) {
      setSettings({
        ...data.settings,
        extra: { ...(data.settings.extra || {}) },
      });
    }
    if (data) {
      const isRelayPoll = data.lastPoll?.trace?.session?.mode === "browser-relay";
      setPoll(data.id === "privatehd" && !isRelayPoll ? null : data.lastPoll || null);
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

  const isPrivateHd = data?.id === "privatehd";
  const isIpTorrents = data?.id === "iptorrents";
  const isTorrentLeech = data?.id === "torrentleech";
  const visibleExtraSchema = isPrivateHd
    ? extraSchema.filter((field) => !["profileUsername", "hnrUrl", "pid"].includes(field.key))
    : extraSchema;
  const relayMode = poll?.trace?.session?.mode === "browser-relay";
  const directMode = poll?.trace?.session?.mode || "HTTP";
  const health = useMemo(() => {
    if (poll?.trace) {
      if (relayMode) {
        return poll.success ? "browser relay snapshot OK" : poll.error || "browser relay failed";
      }

      return poll.success
        ? `direct ${directMode} OK`
        : `direct ${directMode} failed: ${poll.error || "unknown error"}`;
    }
    return isPrivateHd ? "awaiting browser relay snapshot" : data?.lastHealth || "never scraped";
  }, [data, directMode, isPrivateHd, poll, relayMode]);

  if (isLoading || !data || !settings) {
    return <p>Loading plugin...</p>;
  }

  const update = (patch: Partial<HnrPluginSettings>) => {
    setSettings((current) => (current ? { ...current, ...patch } : current));
  };

  const summarizePoll = (source: string, result: HnrPollResponse) => {
    const rowsParsed = result.trace?.parse?.rowsEmitted ?? result.rows?.length ?? 0;
    return result.success
      ? `${source} complete: ${rowsParsed} rows parsed.`
      : `${source} failed: ${result.error || "unknown error"}`;
  };

  const handleTest = () => {
    setActionStatus("Saving settings before testing...");
    save.mutate(settings, {
      onSuccess: () => {
        setActionStatus("Testing direct HTTP...");
        test.mutate(undefined, {
          onSuccess: (result) => {
            setPoll(result);
            setActionStatus(summarizePoll("Direct HTTP test", result));
          },
          onError: (error) => {
            setActionStatus(`Direct HTTP test failed: ${error instanceof Error ? error.message : "unknown error"}`);
          },
        });
      },
      onError: (error) => {
        setActionStatus(`Could not save settings for test: ${error instanceof Error ? error.message : "unknown error"}`);
      },
    });
  };

  const handleRefresh = () => {
    setActionStatus("Saving settings before refresh...");
    save.mutate(settings, {
      onSuccess: () => {
        setActionStatus("Refreshing direct HTTP...");
        refresh.mutate(undefined, {
          onSuccess: (result) => {
            setPoll(result);
            setActionStatus(summarizePoll("Direct HTTP refresh", result));
          },
          onError: (error) => {
            setActionStatus(`Direct HTTP refresh failed: ${error instanceof Error ? error.message : "unknown error"}`);
          },
        });
      },
      onError: (error) => {
        setActionStatus(`Could not save settings for refresh: ${error instanceof Error ? error.message : "unknown error"}`);
      },
    });
  };

  const handleRelayStatusRefresh = async () => {
    setActionStatus("Checking the latest desktop browser relay snapshot...");
    try {
      const result = await refetch();
      const latestPoll = result.data?.lastPoll || null;
      const isRelayPoll = latestPoll?.trace?.session?.mode === "browser-relay";
      if (!latestPoll || (isPrivateHd && !isRelayPoll)) {
        setPoll(null);
        setActionStatus("No browser relay snapshot has been received yet.");
        return;
      }

      setPoll(latestPoll);
      setActionStatus(summarizePoll("Browser relay status", latestPoll));
    } catch (error) {
      setActionStatus(`Browser relay status failed: ${error instanceof Error ? error.message : "unknown error"}`);
    }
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
          {!isPrivateHd ? (
            <>
              <button
                type="button"
                className="btn btn-secondary"
                onClick={handleTest}
                disabled={test.isPending || save.isPending}
              >
                {save.isPending ? "Saving..." : test.isPending ? "Testing..." : "Test"}
              </button>
              <button
                type="button"
                className="btn btn-secondary"
                onClick={handleRefresh}
                disabled={refresh.isPending || save.isPending}
              >
                {save.isPending ? "Saving..." : refresh.isPending ? "Refreshing..." : "Refresh now"}
              </button>
            </>
          ) : (
            <button
              type="button"
              className="btn btn-secondary"
              onClick={() => { void handleRelayStatusRefresh(); }}
              disabled={isFetching}
            >
              {isFetching ? "Checking relay..." : "Refresh relay status"}
            </button>
          )}
          <button
            type="button"
            className="btn btn-primary"
            onClick={() => {
              setActionStatus("Saving settings...");
              save.mutate(settings, {
                onSuccess: (detail) => {
                  const isRelayPoll = detail?.lastPoll?.trace?.session?.mode === "browser-relay";
                  if (detail?.lastPoll && (!isPrivateHd || isRelayPoll)) {
                    setPoll(detail.lastPoll);
                  } else if (isPrivateHd) {
                    setPoll(null);
                  }
                  setActionStatus("Settings saved.");
                },
                onError: (error) => {
                  setActionStatus(`Save failed: ${error instanceof Error ? error.message : "unknown error"}`);
                },
              });
            }}
            disabled={save.isPending}
          >
            {save.isPending ? "Saving..." : "Save"}
          </button>
        </div>
      </div>
      {actionStatus ? (
        <p role="status" style={{ margin: "-0.5rem 0 1rem", color: "var(--text-muted, #888)" }}>
          {actionStatus}
        </p>
      ) : null}

      <section className="card" style={{ marginBottom: "1.5rem" }}>
        <h3>Settings</h3>
        {isPrivateHd ? (
          <p style={{ color: "var(--text-muted, #888)" }}>
            PrivateHD relay is active. Direct cookie, username, password, PID, and polling controls
            are hidden because the desktop Chrome session supplies the rendered HnR page. Save here
            only for Seedarr processing options such as auto-add and cleanup.
          </p>
        ) : null}
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          <input
            type="checkbox"
            checked={settings.enabled}
            onChange={(e) => { update({ enabled: e.target.checked }); }}
            style={{ marginInlineEnd: "0.35rem" }}
          />{" "}
          Enabled
        </label>
        {isIpTorrents ? (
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
            <div style={{ fontSize: "0.8rem", color: "var(--text-muted, #888)" }}>
              IPTorrents uses the saved tracker cookie for authentication.
            </div>
          </label>
        ) : null}
        {isTorrentLeech ? (
          <>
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
            <p style={{ color: "var(--text-muted, #888)" }}>
              TorrentLeech logs in through its account page and keeps the authenticated session for H&amp;R and seeding requests.
            </p>
          </>
        ) : null}
        {isIpTorrents ? (
          <label style={{ display: "block", marginBottom: "0.75rem" }}>
            Linked indexer ID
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
            <div style={{ fontSize: "0.8rem", color: "var(--text-muted, #888)" }}>
              Optional indexer used for info-hash matching during IPTorrents cleanup.
            </div>
          </label>
        ) : null}
        {!isPrivateHd ? (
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
        ) : null}
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          <input
            type="checkbox"
            checked={settings.autoAddTorrent}
            onChange={(e) => { update({ autoAddTorrent: e.target.checked }); }}
            style={{ marginInlineEnd: "0.35rem" }}
          />{" "}
          Auto-add missing .torrent files
        </label>
        <label style={{ display: "block", marginBottom: "0.75rem" }}>
          <input
            type="checkbox"
            checked={settings.autoDownloadPayload}
            onChange={(e) => { update({ autoDownloadPayload: e.target.checked }); }}
            style={{ marginInlineEnd: "0.35rem" }}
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
            style={{ marginInlineEnd: "0.35rem" }}
          />{" "}
          Include HTML in debug
        </label>
        {visibleExtraSchema.map((field) => (
          <label
            key={field.key}
            style={{ display: "block", marginBottom: "0.75rem" }}
          >
            {field.label}
            {field.type === "boolean" ? (
              <input
                type="checkbox"
                style={{ marginInlineStart: "0.35rem" }}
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
      {isPrivateHd ? (
        <section className="card" style={{ marginBottom: "1.5rem" }}>
          <h3>Desktop Chrome browser relay</h3>
          <p>
            The desktop Chrome extension is the PrivateHD acquisition path. After its one-time
            setup, it watches authenticated PrivateHD HnR/history pages and periodically opens the
            last HnR URL in an inactive tab every 15 minutes. It sends rendered HTML only, never
            cookies or passwords.
          </p>
          <p style={{ color: "var(--text-muted, #888)" }}>
            Relay imports are preview-only. They update the latest parsed snapshot and do not add,
            delete, or change torrents. Use <strong>Refresh relay status</strong> after the extension
            reports a capture, or reload this page to see the latest state.
          </p>
        </section>
      ) : null}
      <section className="card" style={{ marginBottom: "1.5rem" }}>
        <h3>Parsed torrents from tracker HnR page</h3>
        <p style={{ color: "var(--text-muted, #888)" }}>
          These are the latest scrape results. Test is preview-only and does not change the persisted
          HnR queue. Use Refresh now to apply the scrape and update the catalog counts.
        </p>
        {rows.length === 0 ? (
          <p>
            {isPrivateHd
              ? "No desktop browser-relay snapshot has been received yet. Open or refresh the authenticated PrivateHD HnR page once, then use Refresh relay status."
              : "Run Test to parse the tracker page without adding torrents."}
          </p>
        ) : (
          <div className="hnr-table-wrap">
            <table className="hnr-table">
              <thead>
                <tr>
                  {columns.map((column) => (
                    <th key={column.key}>{column.label}</th>
                  ))}
                  <th>Seedarr preview</th>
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
        <h3>Tracker active torrents cleanup</h3>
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
                      {candidate.externalId ? <small>{isPrivateHd ? "PrivateHD #" : "Tracker #"}{candidate.externalId}</small> : null}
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
          <p>
            {isPrivateHd
              ? "No capture or direct HTTP trace is available yet. The browser relay and direct HTTP actions are reported separately here."
              : "Test or Refresh to capture a debug trace."}
          </p>
        ) : (
          <>
            <p>
              Source: {relayMode ? "Desktop browser relay · preview only" : `Direct ${directMode}`} ·{" "}
              {relayMode
                ? "rendered page import"
                : `HTTP ${poll.trace.http?.[poll.trace.http.length - 1]?.status ?? "-"}`} ·{" "}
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
