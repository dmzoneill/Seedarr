import { useState } from "react";
import { getUrlBase } from "../../api/client";

export function hnrFaviconSrc(pluginId: string, faviconUrl?: string | null): string {
  if (faviconUrl && (faviconUrl.startsWith("http://") || faviconUrl.startsWith("https://"))) {
    return faviconUrl;
  }
  return `${getUrlBase()}/api/v1/hnr/plugins/${encodeURIComponent(pluginId)}/favicon`;
}

export function HnrFavicon({
  pluginId,
  displayName,
  faviconUrl,
  size = 20,
}: {
  pluginId: string;
  displayName?: string;
  faviconUrl?: string | null;
  size?: number;
}) {
  const [failed, setFailed] = useState(false);
  const initial = (displayName || pluginId || "?").trim().charAt(0).toUpperCase() || "?";

  if (failed || !pluginId) {
    return (
      <span
        title={displayName || pluginId}
        style={{
          display: "inline-flex",
          alignItems: "center",
          justifyContent: "center",
          width: size,
          height: size,
          borderRadius: 4,
          background: "rgba(255,255,255,0.08)",
          fontSize: Math.max(10, size * 0.55),
          fontWeight: 700,
          flexShrink: 0,
        }}
      >
        {initial}
      </span>
    );
  }

  return (
    <img
      src={hnrFaviconSrc(pluginId, faviconUrl)}
      alt={displayName || pluginId}
      width={size}
      height={size}
      onError={() => {
        setFailed(true);
      }}
      style={{
        width: size,
        height: size,
        borderRadius: 4,
        objectFit: "contain",
        background: "rgba(255,255,255,0.04)",
        flexShrink: 0,
      }}
    />
  );
}
