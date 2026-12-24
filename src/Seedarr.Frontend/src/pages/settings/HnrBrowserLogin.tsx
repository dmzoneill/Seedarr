import { useEffect, useRef, useState } from "react";
import {
  useHnrBrowserScreenshot,
  useHnrBrowserSession,
  useSendHnrBrowserInput,
  useStartHnrBrowserSession,
} from "../../api/hnr";

export function HnrBrowserLogin({ pluginId, onClose, onAuthenticated }: { pluginId: string; onClose: () => void; onAuthenticated?: () => void }) {
  const start = useStartHnrBrowserSession(pluginId);
  const [sessionId, setSessionId] = useState<string | null>(null);
  const { data: session } = useHnrBrowserSession(pluginId, sessionId);
  const { data: screenshot } = useHnrBrowserScreenshot(pluginId, sessionId);
  const sendInput = useSendHnrBrowserInput(pluginId, sessionId || "");
  const imageRef = useRef<HTMLImageElement | null>(null);
  const [imageUrl, setImageUrl] = useState<string | null>(null);
  const authenticatedRef = useRef(false);

  useEffect(() => {
    start.mutate(undefined, { onSuccess: (value) => setSessionId(value.sessionId) });
  }, []);

  useEffect(() => {
    if (!screenshot) {
      setImageUrl(null);
      return undefined;
    }

    const url = URL.createObjectURL(screenshot);
    setImageUrl(url);
    return () => URL.revokeObjectURL(url);
  }, [screenshot]);

  useEffect(() => {
    if (session?.status === "authenticated" && !authenticatedRef.current) {
      authenticatedRef.current = true;
      onAuthenticated?.();
    }
  }, [session?.status, onAuthenticated]);

  const sendClick = (event: React.MouseEvent<HTMLImageElement>) => {
    const image = imageRef.current;
    if (!image || !sessionId) return;
    const bounds = image.getBoundingClientRect();
    const scaleX = image.naturalWidth / bounds.width;
    const scaleY = image.naturalHeight / bounds.height;
    sendInput.mutate({
      type: "click",
      x: (event.clientX - bounds.left) * scaleX,
      y: (event.clientY - bounds.top) * scaleY,
    });
  };

  const sendWheel = (event: React.WheelEvent<HTMLImageElement>) => {
    const image = imageRef.current;
    if (!image || !sessionId) return;
    event.preventDefault();
    const bounds = image.getBoundingClientRect();
    const scaleX = image.naturalWidth / bounds.width;
    const scaleY = image.naturalHeight / bounds.height;
    sendInput.mutate({
      type: "wheel",
      x: (event.clientX - bounds.left) * scaleX,
      y: (event.clientY - bounds.top) * scaleY,
      deltaX: event.deltaX * scaleX,
      deltaY: event.deltaY * scaleY,
    });
  };

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" style={{ position: "fixed", inset: 0, background: "rgba(0,0,0,.75)", zIndex: 10000, padding: "2rem" }}>
      <div className="modal" style={{ background: "var(--bg-card, #2a2620)", maxWidth: 900, margin: "auto", padding: "1rem" }}>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
          <h3>Sign in to PrivateHD</h3>
          <button type="button" className="btn btn-secondary" onClick={onClose}>Close</button>
        </div>
        <p>Complete the login and CAPTCHA in the embedded browser. Credentials and page contents are not sent to the frontend.</p>
        {imageUrl ? (
          <img
            ref={imageRef}
            src={imageUrl}
            alt="PrivateHD browser login"
            tabIndex={0}
            onClick={sendClick}
            onWheel={sendWheel}
            onKeyDown={(event) => {
              if (!sessionId) return;
              event.preventDefault();
              sendInput.mutate({ type: "key", key: event.key, text: event.key.length === 1 ? event.key : undefined });
            }}
            style={{ width: "100%", maxHeight: 560, objectFit: "contain", background: "#111", cursor: "default" }}
          />
        ) : (
          <p>{start.isPending ? "Starting secure login session..." : "Waiting for the in-container browser..."}</p>
        )}
        <small>Session status: {session?.status || "starting"}. {session?.error || ""}</small>
      </div>
    </div>
  );
}
