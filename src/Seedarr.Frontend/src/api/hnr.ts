import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { apiClient } from "./client";

const HNR_REFRESH_INTERVAL_MS = 30 * 60 * 1000;

export interface HnrSettingsField {
  key: string;
  label: string;
  type: string;
  helpText?: string | null;
  defaultValue?: string | null;
  secret?: boolean;
}

export interface HnrListColumn {
  key: string;
  label: string;
  field?: string;
}

export interface HnrPluginSettings {
  enabled: boolean;
  cookie?: string | null;
  username?: string | null;
  password?: string | null;
  linkedIndexerId?: number | null;
  pollIntervalMinutes: number;
  autoAddTorrent: boolean;
  autoDownloadPayload: boolean;
  sizeCapBytes: number;
  includeHtmlInDebug: boolean;
  extra: Record<string, string>;
}

export interface HnrPluginStats {
  lastRowCount: number;
  obligatedCount: number;
  missingCount: number;
  filesMissingCount: number;
  needsReviewCount: number;
  cleanupPendingCount: number;
  queueCount: number;
  lastScrapedAt?: string | null;
  lastHealth?: string | null;
  lastError?: string | null;
  lastHttpStatus?: number | null;
  lastDurationMs?: number | null;
  pollIntervalMinutes: number;
  autoAddTorrent: boolean;
  autoDownloadPayload: boolean;
  cookiePresent: boolean;
  clearanceMode?: string | null;
  requiredSeedSeconds?: number | null;
  requiredRatio?: number | null;
}

export interface HnrPluginCatalogItem {
  id: string;
  displayName: string;
  hosts: string[];
  defaultHnrUrl: string;
  enabled: boolean;
  lastHealth?: string | null;
  lastScrapedAt?: string | null;
  lastRowCount: number;
  lastError?: string | null;
  cookiePresent: boolean;
  hasPassword: boolean;
  siteUrl?: string | null;
  faviconUrl?: string | null;
  pollIntervalMinutes?: number;
  stats?: HnrPluginStats | null;
}

export interface HnrPluginDetail extends HnrPluginCatalogItem {
  extraSettingsSchema: HnrSettingsField[];
  listColumns: HnrListColumn[];
  settings: HnrPluginSettings;
  clearanceMode?: string | null;
  requiredSeedSeconds?: number | null;
  requiredRatio?: number | null;
  lastPoll?: HnrPollResponse | null;
}

export interface HnrBrowserSession {
  sessionId: string;
  pluginId: string;
  status: string;
  loginUrl?: string | null;
  createdAt: string;
  expiresAt: string;
  cookieCaptured: boolean;
  error?: string | null;
}

export interface HnrBrowserInput {
  type: "click" | "mouseDown" | "mouseUp" | "key" | "text" | "wheel";
  x?: number;
  y?: number;
  key?: string;
  text?: string;
  deltaX?: number;
  deltaY?: number;
}

export interface HnrParsedRow {
  externalId?: string | null;
  name?: string | null;
  infoHash?: string | null;
  downloadUrl?: string | null;
  currentSeedSeconds?: number | null;
  requiredSeedSeconds?: number | null;
  remainingSeedSeconds?: number | null;
  remainingLabel?: string | null;
  ratio?: number | null;
  ratioTarget?: number | null;
  ratioCurrent?: number | null;
  lastActionAt?: string | null;
  seedarrState?: string | null;
  torrentId?: number | null;
  matchReason?: string | null;
}

export interface HnrDebugLogLine {
  timestamp: string;
  message: string;
}

export interface HnrDebugTrace {
  startedAt: string;
  finishedAt?: string | null;
  durationMs: number;
  ok: boolean;
  error?: string | null;
  session?: {
    mode?: string;
    cookiePresent?: boolean;
    loginUrl?: string | null;
    httpStatus?: number | null;
    redirectedTo?: string | null;
    error?: string | null;
  };
  http?: Array<{
    method: string;
    url: string;
    status: number;
    bytes: number;
    elapsedMs: number;
  }>;
  parse?: {
    rowSelector?: string;
    rowsFound: number;
    rowsEmitted: number;
    unmappedColumns: string[];
    warnings: string[];
  };
  match?: {
    matched: number;
    missing: number;
    needsReview: number;
    ignored: number;
    reasons: string[];
  };
  log?: HnrDebugLogLine[];
  htmlPreview?: string | null;
}

export interface HnrCleanupResponse {
  success: boolean;
  error?: string | null;
  rowCount: number;
}

export interface HnrCleanupCandidate {
  externalId?: string | null;
  name?: string | null;
  infoHash?: string | null;
  detailsUrl?: string | null;
  status?: string | null;
  requirementLabel?: string | null;
  requirementMet: boolean;
  torrentId?: number | null;
  seedarrState?: string | null;
  matchReason?: string | null;
  snapshotAt?: string | null;
  snapshotComplete?: boolean;
  parserWarnings?: string[];
  safetyEligible?: boolean;
  eligible: boolean;
  deleted: boolean;
  blockedReason?: string | null;
}

export interface HnrPollResponse {
  pluginId: string;
  applied: boolean;
  success: boolean;
  error?: string | null;
  rows: HnrParsedRow[];
  cleanup?: HnrCleanupResponse | null;
  cleanupCandidates: HnrCleanupCandidate[];
  trace: HnrDebugTrace;
}

export interface HnrQueueItem {
  id: number;
  pluginId: string;
  name: string;
  torrentId?: number | null;
  state: string;
  remainingSeedSeconds: number;
  remainingLabel: string;
  requiredSeedSeconds: number;
  currentSeedSeconds?: number | null;
  ratioTarget?: number | null;
  ratioCurrent?: number | null;
  ratio?: number | null;
  lastActionAt?: string | null;
  lastSyncedAt?: string | null;
  pluginDisplayName?: string | null;
  pluginFaviconUrl?: string | null;
  trackerHost?: string | null;
  externalId?: string | null;
  infoHash?: string | null;
  torrentStatus?: string | null;
  category?: string | null;
  sizeBytes?: number | null;
  uploaded?: number | null;
  downloaded?: number | null;
  torrentRatio?: number | null;
  seedingTime?: number | null;
  progress?: number | null;
  posterUrl?: string | null;
  fanartUrl?: string | null;
  mediaTitle?: string | null;
  year?: number | null;
  overview?: string | null;
  rating?: number | null;
  genres?: string[] | null;
  source?: string | null;
}

export interface HnrActiveQueueItem extends HnrQueueItem {
  queueKey: string;
  isActive: boolean;
  trackerStatus?: string | null;
  requirementLabel?: string | null;
  requirementMet: boolean;
  localState?: string | null;
  matchReason?: string | null;
  snapshotAt?: string | null;
  snapshotComplete?: boolean;
  parserWarnings?: string[];
  safetyEligible?: boolean;
  cleanupEligible: boolean;
  blockedReason?: string | null;
}

export interface HnrCompletedRemovalRequest {
  pluginId: string;
  externalIds: string[];
}

export interface HnrCompletedRemovalResponse {
  successCount: number;
  failedCount: number;
  errors: string[];
  failedItems: Record<string, string>;
}

export function useHnrPlugins() {
  return useQuery({
    queryKey: ["hnr", "plugins"],
    queryFn: () => apiClient.get<HnrPluginCatalogItem[]>("/hnr/plugins"),
    refetchInterval: HNR_REFRESH_INTERVAL_MS,
    refetchOnWindowFocus: false,
    staleTime: HNR_REFRESH_INTERVAL_MS,
  });
}

export function useHnrPlugin(id: string | null) {
  return useQuery({
    queryKey: ["hnr", "plugins", id],
    queryFn: () => apiClient.get<HnrPluginDetail>(`/hnr/plugins/${id}`),
    enabled: Boolean(id),
  });
}

export function useSaveHnrPlugin(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (settings: HnrPluginSettings) =>
      apiClient.put<HnrPluginDetail>(`/hnr/plugins/${id}`, settings),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["hnr"] });
    },
  });
}

export function useTestHnrPlugin(id: string) {
  return useMutation({
    mutationFn: () =>
      apiClient.post<HnrPollResponse>(`/hnr/plugins/${id}/test`, {}),
  });
}

export function useStartHnrBrowserSession(id: string) {
  return useMutation({
    mutationFn: () => apiClient.post<HnrBrowserSession>(`/hnr/plugins/${id}/browser-session`, {}),
  });
}

export function useHnrBrowserSession(id: string, sessionId: string | null) {
  return useQuery({
    queryKey: ["hnr", "browser-session", id, sessionId],
    queryFn: () => apiClient.get<HnrBrowserSession>(`/hnr/plugins/${id}/browser-session/${sessionId}`),
    enabled: Boolean(sessionId),
    refetchInterval: 2000,
  });
}

export function useHnrBrowserScreenshot(id: string, sessionId: string | null, enabled = true) {
  return useQuery({
    queryKey: ["hnr", "browser-screenshot", id, sessionId],
    queryFn: () => apiClient.get<Blob>(`/hnr/plugins/${id}/browser-session/${sessionId}/screenshot`, { responseType: "blob" }),
    enabled: Boolean(sessionId) && enabled,
    refetchInterval: 1000,
    staleTime: 0,
    retry: false,
  });
}

export function useSendHnrBrowserInput(id: string, sessionId: string) {
  return useMutation({
    mutationFn: (input: HnrBrowserInput) => apiClient.post<void>(`/hnr/plugins/${id}/browser-session/${sessionId}/input`, input),
  });
}

export function useRefreshHnrPlugin(id: string) {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () =>
      apiClient.post<HnrPollResponse>(`/hnr/plugins/${id}/refresh`, {}),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["hnr"] });
    },
  });
}

export function useHnrQueue() {
  return useQuery({
    queryKey: ["hnr", "queue"],
    queryFn: () => apiClient.get<HnrQueueItem[]>("/hnr/queue"),
  });
}

export function useHnrActiveQueue() {
  return useQuery({
    queryKey: ["hnr", "queue", "active"],
    queryFn: () =>
      apiClient.get<HnrActiveQueueItem[]>("/hnr/queue/active"),
    refetchInterval: HNR_REFRESH_INTERVAL_MS,
    refetchOnWindowFocus: false,
    staleTime: HNR_REFRESH_INTERVAL_MS,
  });
}

export function useRemoveCompletedHnrItems() {
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: HnrCompletedRemovalRequest) =>
      apiClient.post<HnrCompletedRemovalResponse>("/hnr/queue/remove-completed", request),
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["hnr"] });
      void queryClient.invalidateQueries({ queryKey: ["torrents"] });
    },
  });
}
