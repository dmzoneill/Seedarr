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
  const { data: screenshot } = useHnrBrowserScreenshot(pluginId, sessionId, session?.status !== "authenticated");
  const sendInput = useSendHnrBrowserInput(pluginId, sessionId || "");
  const imageRef = useRef<HTMLImageElement | null>(null);
  const [imageUrl, setImageUrl] = useState<string | null>(null);
  const authenticatedRef = useRef(false);
  const startedRef = useRef(false);

  useEffect(() => {
    if (startedRef.current) return;
    startedRef.current = true;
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
    const { x, y } = browserPoint(image, event.clientX, event.clientY);
    sendInput.mutate({
      type: "click",
      x,
      y,
    });
  };

  const sendWheel = (event: React.WheelEvent<HTMLImageElement>) => {
    const image = imageRef.current;
    if (!image || !sessionId) return;
    event.preventDefault();
    const { x, y, scale } = browserPoint(image, event.clientX, event.clientY);
    sendInput.mutate({
      type: "wheel",
      x,
      y,
      deltaX: event.deltaX / scale,
      deltaY: event.deltaY / scale,
    });
  };

  return (
    <div className="modal-overlay" role="dialog" aria-modal="true" style={{ position: "fixed", inset: 0, background: "rgba(0,0,0,.75)", zIndex: 10000, padding: "2rem" }}>
      <div className="modal" style={{ background: "var(--bg-card, #2a2620)", maxWidth: 900, margin: "auto", padding: "1rem" }}>
        <div style={{ display: "flex", justifyContent: "space-between", alignItems: "center" }}>
          <h3>Sign in to PrivateHD</h3>
          <button type="button" className="btn btn-secondary" onClick={onClose}>Close</button>
        </div>
        <p>Complete the login and any security challenge in the Botasaurus browser. Credentials and page contents are not sent to the frontend. Seedarr does not solve or bypass CAPTCHA.</p>
        {imageUrl ? (
          <img
            ref={imageRef}
            src={imageUrl}
            alt="PrivateHD Botasaurus browser login"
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

function browserPoint(image: HTMLImageElement, clientX: number, clientY: number) {
  const bounds = image.getBoundingClientRect();
  const scale = Math.min(
    bounds.width / image.naturalWidth,
    bounds.height / image.naturalHeight,
  );
  const renderedWidth = image.naturalWidth * scale;
  const renderedHeight = image.naturalHeight * scale;
  const offsetX = (bounds.width - renderedWidth) / 2;
  const offsetY = (bounds.height - renderedHeight) / 2;

  return {
    x: Math.max(
      0,
      Math.min(image.naturalWidth, (clientX - bounds.left - offsetX) / scale),
    ),
    y: Math.max(
      0,
      Math.min(image.naturalHeight, (clientY - bounds.top - offsetY) / scale),
    ),
    scale,
  };
}
