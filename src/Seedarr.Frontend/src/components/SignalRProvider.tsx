import {
  useEffect,
  useRef,
  createContext,
  useContext,
  useMemo,
  type ReactNode,
} from "react";
import type { HubConnection } from "@microsoft/signalr";
import { HubConnectionState } from "@microsoft/signalr";
import { useQueryClient } from "@tanstack/react-query";
import {
  useSignalR,
  getSignalRConnection,
  reconnectSignalR,
  subscribeToTorrent,
  unsubscribeFromTorrent,
  subscribeToChannel,
  unsubscribeFromChannel,
  type ConnectionStatus,
} from "../api/signalr";
import { useToast } from "../context/ToastContext";
import { useTorrentStore } from "../stores/useTorrentStore";
import type { Torrent } from "../api/types";
import {
  normalizePieceMapWirePayload,
  resolvePieceMapTorrentId,
  type PieceMapWirePayload,
} from "../utils/pieceMapSignalR";
import {
  enqueueTorrentUpdatedPatch,
  isTorrentDeletedEvent,
  isTorrentUpdatedEvent,
  removeTorrentsFromQueryCache,
  torrentIdFromSignalRPayload,
  torrentPatchFromSignalRPayload,
} from "../utils/torrentSignalRCache";
import { ownValue } from "../utils/ownValue";
import {
  createRecentKeyGate,
  uniqueSignalRListenerEvents,
} from "../utils/signalRListeners";

export {
  subscribeToTorrent,
  unsubscribeFromTorrent,
  subscribeToChannel,
  unsubscribeFromChannel,
};

export interface SignalRContextValue {
  connection: HubConnection;
  status: ConnectionStatus;
  connected: boolean;
  isReconnecting: boolean;
  reconnect: () => Promise<void>;
  subscribeToTorrent: (id: number) => Promise<void>;
  unsubscribeFromTorrent: (id: number) => Promise<void>;
  subscribeToChannel: (name: string) => Promise<void>;
  unsubscribeFromChannel: (name: string) => Promise<void>;
}

export const SignalRContext = createContext<SignalRContextValue | null>(null);

export function useSignalRContext(): SignalRContextValue {
  const context = useContext(SignalRContext);
  if (context) {
    return context;
  }
  const conn = getSignalRConnection();
  return {
    connection: conn,
    status:
      conn.state === HubConnectionState.Connected
        ? "connected"
        : "disconnected",
    connected: conn.state === HubConnectionState.Connected,
    isReconnecting: conn.state === HubConnectionState.Reconnecting,
    reconnect: reconnectSignalR,
    subscribeToTorrent,
    unsubscribeFromTorrent,
    subscribeToChannel,
    unsubscribeFromChannel,
  };
}

export const EVENT_INVALIDATION_MAP: Record<string, string[][]> = {
  TorrentAdded: [["torrents"], ["trackerboost"]],
  torrent_added: [["torrents"], ["trackerboost"]],
  torrentAdded: [["torrents"], ["trackerboost"]],
  // Progress ticks publish TorrentUpdated for every active torrent. The named
  // handler patches ["torrents"] / ["torrents", id] instead of refetching.
  // An empty key list keeps the listener registered without a REST stampede.
  TorrentUpdated: [],
  torrent_updated: [],
  torrentUpdated: [],
  TorrentDeleted: [["trackerboost"]],
  torrent_deleted: [["trackerboost"]],
  torrentDeleted: [["trackerboost"]],
  TorrentRecheckProgress: [["torrents"]],
  torrent_recheck_progress: [["torrents"]],
  SeedingStatsUpdated: [["seeding", "stats"]],
  speed_update: [["seeding", "stats"]],
  speedPulse: [["seeding", "stats"]],
  speedUpdate: [["seeding", "stats"]],
  HealthCheckCompleted: [["health"]],
  health_warning: [["health"]],
  healthWarning: [["health"]],
  CommandStarted: [
    ["system", "status"],
    ["system", "commands"],
  ],
  CommandCompleted: [
    ["system", "status"],
    ["system", "commands"],
  ],
  CommandFailed: [
    ["system", "status"],
    ["system", "commands"],
  ],
  TaskStarted: [
    ["system", "tasks"],
    ["system", "status"],
  ],
  TaskCompleted: [
    ["system", "tasks"],
    ["system", "status"],
  ],
  TaskFailed: [
    ["system", "tasks"],
    ["system", "status"],
  ],
  task_failed: [
    ["system", "tasks"],
    ["system", "status"],
  ],
  taskFailed: [
    ["system", "tasks"],
    ["system", "status"],
  ],
  task_progress: [
    ["system", "tasks"],
    ["system", "status"],
  ],
  taskProgress: [
    ["system", "tasks"],
    ["system", "status"],
  ],
  AutomationExecuted: [["automation", "scripts"], ["automation"]],
  AutomationTriggerEvaluated: [["automation", "scripts"], ["automation"]],
  TrackerUpdated: [["trackerboost"]],
  TrackerAnnounced: [["trackerboost"]],
};

export const RECONNECT_QUERY_KEYS: string[][] = [
  ["torrents"],
  ["trackerboost"],
  ["seeding", "stats"],
  ["seeding", "history"],
  ["categories"],
  ["tags"],
  ["speedschedule"],
  ["speedschedule", "active"],
  ["health"],
  ["system", "status"],
  ["system", "commands"],
  ["system", "tasks"],
  ["diskspace"],
  ["automation"],
  ["automation", "scripts"],
];

/**
 * Determines whether a SignalR message name is handled by dedicated named event handlers
 * (e.g. TorrentAdded, SeedingStatsUpdated, HealthCheckCompleted, CommandStarted, etc.)
 * to avoid duplicate query invalidation storms from generic receiveMessage dispatch.
 */
export function isHandledByNamedEvent(name?: string): boolean {
  if (!name) return false;
  const lower = name.toLowerCase();
  return (
    lower.includes("torrent") ||
    lower.includes("seeding") ||
    lower.includes("health") ||
    lower.includes("command") ||
    lower.includes("system") ||
    lower.includes("task") ||
    lower.includes("automation") ||
    lower === "trackerupdated" ||
    lower === "trackerannounced" ||
    lower === "trackerannounceevent"
  );
}

export default function SignalRProvider({
  children,
}: { children?: ReactNode } = {}) {
  const queryClient = useQueryClient();
  const {
    connection,
    status,
    connected,
    isReconnecting,
    reconnect,
    subscribeToTorrent: subTorrent,
    unsubscribeFromTorrent: unsubTorrent,
    subscribeToChannel: subChannel,
    unsubscribeFromChannel: unsubChannel,
  } = useSignalR(queryClient);
  const { showToast } = useToast();
  const showToastRef = useRef(showToast);
  showToastRef.current = showToast;

  useEffect(() => {
    const handleTelemetryPayload = (body: unknown) => {
      if (!body) return;
      let updates: Array<{ id: number; [key: string]: unknown }> = [];
      if (Array.isArray(body)) {
        updates = body as Array<{ id: number; [key: string]: unknown }>;
      } else if (typeof body === "object") {
        const obj = body as Record<string, unknown>;
        if (Array.isArray(obj.torrents)) {
          updates = obj.torrents as Array<{
            id: number;
            [key: string]: unknown;
          }>;
        } else if (typeof obj.id === "number") {
          updates = [obj as { id: number; [key: string]: unknown }];
        } else {
          updates = Object.entries(obj).map(([id, data]) => ({
            id: Number(id) || (data as { id?: number }).id || 0,
            ...(typeof data === "object" && data !== null ? data : {}),
          }));
        }
      }
      if (updates.length > 0) {
        useTorrentStore.getState().updateTelemetry(updates);
      }
    };

    const handlePieceMapPayload = (body: unknown) => {
      if (!body || typeof body !== "object") return;
      const wire = body as PieceMapWirePayload;
      const torrents = queryClient.getQueryData<Torrent[]>(["torrents"]);
      const tid = resolvePieceMapTorrentId(wire, torrents);
      if (!tid) return;
      const normalized = normalizePieceMapWirePayload(wire);
      useTorrentStore.getState().updatePieceMap(tid, normalized);
      if (normalized.pieceState === 3) {
        void queryClient.invalidateQueries({
          queryKey: ["torrents", tid, "piecemap"],
        });
      }
    };

    const onSpeedPulse = (data: unknown) => {
      handleTelemetryPayload(data);
    };
    connection.on("speedPulse", onSpeedPulse);

    const onStateSnapshot = (data: unknown) => {
      handleTelemetryPayload(data);
    };
    connection.on("stateSnapshot", onStateSnapshot);

    const onPieceMapUpdated = (data: unknown) => {
      handlePieceMapPayload(data);
    };
    connection.on("pieceMapUpdated", onPieceMapUpdated);

    // 1. Generic receiveMessage dispatcher for unmapped events only (e.g. tracker, category, tag)
    const onReceiveMessage = (msg: unknown) => {
      if (!msg || typeof msg !== "object") return;
      const message = msg as {
        name?: string;
        body?: unknown;
        action?: string;
      };
      const name = (message.name ?? "").toLowerCase();

      if (name === "speedpulse" || name === "statesnapshot") {
        handleTelemetryPayload(message.body);
        return;
      }
      if (name === "piecemapupdated") {
        handlePieceMapPayload(message.body);
        return;
      }

      // Eliminate duplicate invalidations for events already handled by named event listeners
      if (isHandledByNamedEvent(name)) {
        return;
      }

      if (name.includes("tracker")) {
        void queryClient.invalidateQueries({ queryKey: ["trackerboost"] });
        void queryClient.invalidateQueries({ queryKey: ["torrents"] });
        const bodyObj = message.body as Record<string, unknown> | undefined;
        const torrentId =
          typeof bodyObj?.torrentId === "number"
            ? bodyObj.torrentId
            : typeof bodyObj?.TorrentId === "number"
              ? bodyObj.TorrentId
              : undefined;
        if (torrentId) {
          void queryClient.invalidateQueries({
            queryKey: ["torrents", torrentId, "trackers"],
          });
        }
      } else if (name.includes("category")) {
        void queryClient.invalidateQueries({ queryKey: ["categories"] });
      } else if (name.includes("tag")) {
        void queryClient.invalidateQueries({ queryKey: ["tags"] });
      } else if (name.includes("seeding")) {
        void queryClient.invalidateQueries({ queryKey: ["seeding", "stats"] });
        // Do NOT invalidate ["torrents"] on 1-second ticks. TorrentUpdated
        // patches the list cache in place.
      } else if (name.includes("schedule") || name.includes("speedschedule")) {
        void queryClient.invalidateQueries({ queryKey: ["speedschedule"] });
        void queryClient.invalidateQueries({
          queryKey: ["speedschedule", "active"],
        });
      }
    };

    connection.on("receiveMessage", onReceiveMessage);

    // 2. Direct named event handlers
    const handlers: Array<[string, (data?: unknown) => void]> = [];
    const allowToast = createRecentKeyGate();

    for (const event of uniqueSignalRListenerEvents(
      Object.keys(EVENT_INVALIDATION_MAP),
    )) {
      const queryKeys = ownValue(EVENT_INVALIDATION_MAP, event);
      if (!queryKeys) continue;
      const handler = (data?: unknown) => {
        if (isTorrentUpdatedEvent(event)) {
          const patch = torrentPatchFromSignalRPayload(data);
          if (patch) {
            enqueueTorrentUpdatedPatch(queryClient, patch);
            useTorrentStore.getState().updateTelemetry([patch]);
          }
          return;
        }

        if (isTorrentDeletedEvent(event)) {
          const torrentId = torrentIdFromSignalRPayload(data);
          if (torrentId) {
            removeTorrentsFromQueryCache(queryClient, [torrentId]);
            useTorrentStore.getState().removeTorrent(torrentId);
          }
          void queryClient.invalidateQueries({ queryKey: ["trackerboost"] });
          if (
            (event.toLowerCase() === "torrentdeleted" ||
              event.toLowerCase() === "torrent_deleted") &&
            allowToast("torrent-removed")
          ) {
            showToastRef.current("Torrent removed", "info");
          }
          return;
        }

        for (const key of queryKeys) {
          void queryClient.invalidateQueries({ queryKey: key });
        }

        // Entity-specific invalidations for torrents
        const lowerEvent = event.toLowerCase();
        if (lowerEvent.includes("torrent")) {
          const bodyObj = data as Record<string, unknown> | undefined;
          const torrentId =
            typeof bodyObj?.id === "number"
              ? bodyObj.id
              : typeof bodyObj?.torrentId === "number"
                ? bodyObj.torrentId
                : typeof bodyObj?.TorrentId === "number"
                  ? bodyObj.TorrentId
                  : undefined;

          if (torrentId) {
            void queryClient.invalidateQueries({
              queryKey: ["torrents", torrentId],
            });
            void queryClient.invalidateQueries({
              queryKey: ["torrents", torrentId, "trackers"],
            });

            if (lowerEvent.includes("deleted")) {
              useTorrentStore.getState().removeTorrent(torrentId);
            } else if (bodyObj) {
              useTorrentStore
                .getState()
                .updateTelemetry([{ id: torrentId, ...bodyObj }]);
            }
          }
        }

        // Entity-specific invalidations for trackers
        if (lowerEvent.includes("tracker")) {
          const bodyObj = data as Record<string, unknown> | undefined;
          const torrentId =
            typeof bodyObj?.torrentId === "number"
              ? bodyObj.torrentId
              : typeof bodyObj?.TorrentId === "number"
                ? bodyObj.TorrentId
                : undefined;

          if (torrentId) {
            void queryClient.invalidateQueries({
              queryKey: ["torrents", torrentId, "trackers"],
            });
          }
        }

        // Fire toast notifications for key events. The hub emits PascalCase,
        // snake_case, and camelCase aliases, then fans those out to All plus
        // the torrents channel. Gate so one user action yields one toast.
        if (lowerEvent === "torrentadded" || lowerEvent === "torrent_added") {
          const name =
            data && typeof data === "object" && "name" in data
              ? String((data as Record<string, unknown>).name)
              : undefined;
          const message = name ? `Torrent added: ${name}` : "Torrent added";
          if (allowToast(`torrent-added:${message}`)) {
            showToastRef.current(message, "success");
          }
        } else if (
          lowerEvent === "torrentdeleted" ||
          lowerEvent === "torrent_deleted"
        ) {
          if (allowToast("torrent-removed")) {
            showToastRef.current("Torrent removed", "info");
          }
        } else if (lowerEvent.includes("automationexecuted")) {
          const body = data as Record<string, unknown> | undefined;
          const isSuccess = body?.success !== false && body?.Success !== false;
          const message = isSuccess
            ? "Automation execution completed"
            : "Automation execution encountered error";
          if (allowToast(`automation-executed:${message}`)) {
            showToastRef.current(message, isSuccess ? "success" : "error");
          }
        }
      };

      handlers.push([event, handler]);
      connection.on(event, handler);
    }

    // 3. Reconnection query cache synchronization
    const handleReconnected = () => {
      for (const key of RECONNECT_QUERY_KEYS) {
        void queryClient.invalidateQueries({ queryKey: key });
      }
    };

    connection.onreconnected(handleReconnected);

    return () => {
      connection.off("receiveMessage", onReceiveMessage);
      connection.off("speedPulse", onSpeedPulse);
      connection.off("stateSnapshot", onStateSnapshot);
      connection.off("pieceMapUpdated", onPieceMapUpdated);
      for (const [event, handler] of handlers) {
        connection.off(event, handler);
      }
      const callbacks = (
        connection as unknown as { _reconnectedCallbacks?: Array<unknown> }
      )._reconnectedCallbacks;
      if (callbacks) {
        const idx = callbacks.indexOf(handleReconnected);
        if (idx !== -1) {
          callbacks.splice(idx, 1);
        }
      }
    };
  }, [connection, queryClient]);

  const dotColor =
    status === "connected"
      ? "var(--signalr-connected, #22c55e)"
      : status === "reconnecting"
        ? "var(--signalr-reconnecting, #f59e0b)"
        : "var(--signalr-disconnected, #ef4444)";

  const title =
    status === "connected"
      ? "Real-time: connected"
      : status === "reconnecting"
        ? "Real-time: reconnecting..."
        : "Real-time: disconnected";

  const contextValue = useMemo<SignalRContextValue>(
    () => ({
      connection,
      status,
      connected,
      isReconnecting,
      reconnect,
      subscribeToTorrent: subTorrent,
      unsubscribeFromTorrent: unsubTorrent,
      subscribeToChannel: subChannel,
      unsubscribeFromChannel: unsubChannel,
    }),
    [
      connection,
      status,
      connected,
      isReconnecting,
      reconnect,
      subTorrent,
      unsubTorrent,
      subChannel,
      unsubChannel,
    ],
  );

  return (
    <SignalRContext.Provider value={contextValue}>
      {children}
      <span
        title={title}
        aria-label={title}
        style={{
          display: "inline-block",
          width: 8,
          height: 8,
          borderRadius: "50%",
          backgroundColor: dotColor,
          position: "fixed",
          bottom: 12,
          right: 12,
          zIndex: 9999,
          transition: "background-color 0.3s ease",
        }}
      />
    </SignalRContext.Provider>
  );
}
