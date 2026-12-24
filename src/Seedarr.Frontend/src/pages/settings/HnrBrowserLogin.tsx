import { useEffect, useState } from "react";
import { useHnrBrowserSession, useStartHnrBrowserSession } from "../../api/hnr";

export function HnrBrowserLogin({ pluginId, onClose }: { pluginId: string; onClose: () => void }) {
  const start = useStartHnrBrowserSession(pluginId);
  const [sessionId, setSessionId] = useState<string | null>(null);
  const { data: session } = useHnrBrowserSession(pluginId, sessionId);

  useEffect(() => {
    start.mutate(undefined, { onSuccess: (value) => setSessionId(value.sessionId) });
  }, []);

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" style={{ position: "fixed", inset: 0, background: "rgba(0,0,0,.75)", zIndex: 10000, padding: "2rem" }}>
      <div className="modal" style={{ background: "var(--bg-card, #2a2620)", maxWidth: 900, margin: "auto", padding: "1rem" }}>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
          <h3>Sign in to tracker</h3>
          <button type="button" className="btn btn-secondary" onClick={onClose}>Close</button>
        </div>
        <p>Use the tracker login page below. Seedarr does not record credentials or page contents.</p>
        {session?.status === "provider-unavailable" ? (
          <p>The in-container browser provider is not configured. Screenshot and input relay remain unavailable. Open the tracker site separately if needed, then paste the resulting cookie into HnR settings.</p>
        ) : session?.loginUrl ? (
          <iframe title="Tracker login" src={session.loginUrl} style={{ width: "100%", height: 560, border: "1px solid var(--border-light)" }} />
        ) : (
          <p>{start.isPending ? "Starting secure login session..." : "The in-container browser provider is unavailable."}</p>
        )}
        <small>Session status: {session?.status || "starting"}. {session?.error || ""}</small>
      </div>
    </div>
  );
}
