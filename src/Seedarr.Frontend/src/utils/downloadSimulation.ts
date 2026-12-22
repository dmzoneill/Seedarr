import type { Torrent } from "../api/types";

export function setSimulatedDownloadSpeed(torrent: Torrent, speed: number): Torrent {
  return { ...torrent, simulatedDownloadSpeed: speed > 0 ? speed : null };
}

export function setPerpetualDownload(torrent: Torrent, enabled: boolean): Torrent {
  return { ...torrent, perpetualDownload: enabled };
}

export function resetDownloadSimulation(torrent: Torrent): Torrent {
  return { ...torrent, perpetualDownload: false, simulatedDownloadSpeed: null };
}
