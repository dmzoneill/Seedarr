export interface PerpetualStatusPresentation {
  key: "torrents.seedingPerpetual" | "torrents.downloadingPerpetual";
  fallback: "Seeding ♾️" | "Downloading ♾️";
}

/**
 * Returns a distinct label for perpetual torrents while keeping the regular
 * backend status unchanged. This is intentionally centralized so additional
 * perpetual state variants can be added without duplicating status rules.
 */
export function getPerpetualStatusPresentation(
  status: string | null | undefined,
  perpetualDownload = false,
  downloadSpeed = 0,
): PerpetualStatusPresentation | null {
  if (!perpetualDownload) {
    return null;
  }

  if (downloadSpeed > 0) {
    return {
      key: "torrents.downloadingPerpetual",
      fallback: "Downloading ♾️",
    };
  }

  switch ((status ?? "").toLowerCase()) {
    case "seeding":
      return {
        key: "torrents.seedingPerpetual",
        fallback: "Seeding ♾️",
      };
    case "downloading":
      return {
        key: "torrents.downloadingPerpetual",
        fallback: "Downloading ♾️",
      };
    default:
      return null;
  }
}
