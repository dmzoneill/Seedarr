import React, { useEffect, useRef } from "react";
import { formatSpeed } from "../utils/formatters";
import {
  isTelemetryStale,
  useTorrentStore,
  type TorrentTelemetry,
} from "../stores/useTorrentStore";

const MAX_SAMPLES = 48;
const FRAME_INTERVAL_MS = 1000 / 24;
const UPLOAD_COLOR = "#c8a84e";
const DOWNLOAD_COLOR = "#35c987";

type BandwidthSample = {
  timestamp: number;
  upload: number;
  download: number;
};

type RenderTarget = {
  canvas: HTMLCanvasElement;
  history: React.MutableRefObject<BandwidthSample[]>;
  dirty: React.MutableRefObject<boolean>;
  animated: React.MutableRefObject<boolean>;
};

const targets = new Set<RenderTarget>();
let animationFrame = 0;
let lastFrameAt = 0;

function drawTarget(target: RenderTarget, timestamp: number): void {
  const { canvas, history } = target;
  const rect = canvas.getBoundingClientRect();
  if (rect.width <= 0 || rect.height <= 0) {
    return;
  }

  const dpr = Math.min(window.devicePixelRatio || 1, 2);
  const width = Math.max(1, Math.round(rect.width * dpr));
  const height = Math.max(1, Math.round(rect.height * dpr));
  if (canvas.width !== width || canvas.height !== height) {
    canvas.width = width;
    canvas.height = height;
    target.dirty.current = true;
  }

  const context = canvas.getContext("2d");
  if (!context) {
    return;
  }

  context.setTransform(dpr, 0, 0, dpr, 0, 0);
  context.clearRect(0, 0, rect.width, rect.height);

  const samples = history.current;
  if (samples.length === 0) {
    return;
  }

  const maxSpeed = Math.max(
    1,
    ...samples.map((sample) => Math.max(sample.upload, sample.download)),
  );
  const left = 6;
  const right = Math.max(left + 1, rect.width - 6);
  const top = 5;
  const bottom = Math.max(top + 1, rect.height - 5);
  const chartWidth = right - left;
  const chartHeight = bottom - top;

  context.lineWidth = 1.5;
  context.lineJoin = "round";
  context.lineCap = "round";
  context.globalCompositeOperation = "lighter";

  drawSeries(context, samples, chartWidth, chartHeight, left, top, maxSpeed, "download", timestamp);
  drawSeries(context, samples, chartWidth, chartHeight, left, top, maxSpeed, "upload", timestamp);

  context.globalCompositeOperation = "source-over";
  target.dirty.current = false;
}

function drawSeries(
  context: CanvasRenderingContext2D,
  samples: BandwidthSample[],
  width: number,
  height: number,
  left: number,
  top: number,
  maxSpeed: number,
  series: "upload" | "download",
  timestamp: number,
): void {
  context.strokeStyle = series === "upload" ? UPLOAD_COLOR : DOWNLOAD_COLOR;
  context.globalAlpha = series === "upload" ? 0.88 : 0.72;
  context.beginPath();

  samples.forEach((sample, index) => {
    const progress = samples.length <= 1 ? 1 : index / (samples.length - 1);
    const value = series === "upload" ? sample.upload : sample.download;
    const movement = value > 0 ? Math.sin(timestamp / 420 + index * 0.45) * 0.025 : 0;
    const normalized = Math.max(0, Math.min(1, value / maxSpeed + movement));
    const x = left + progress * width;
    const y = top + height - normalized * height;
    if (index === 0) {
      context.moveTo(x, y);
    } else {
      context.lineTo(x, y);
    }
  });

  context.stroke();
}

function ensureAnimationLoop(): void {
  if (animationFrame || typeof window === "undefined") {
    return;
  }

  const render = (timestamp: number) => {
    animationFrame = 0;
    if (targets.size === 0) {
      return;
    }

    if (timestamp - lastFrameAt >= FRAME_INTERVAL_MS) {
      let shouldContinue = false;
      for (const target of targets) {
        if (target.animated.current || target.dirty.current) {
          drawTarget(target, timestamp);
        }
        shouldContinue ||= target.animated.current || target.dirty.current;
      }
      lastFrameAt = timestamp;
      if (!shouldContinue) {
        return;
      }
    }

    animationFrame = window.requestAnimationFrame(render);
  };

  animationFrame = window.requestAnimationFrame(render);
}

function registerTarget(target: RenderTarget): () => void {
  targets.add(target);
  ensureAnimationLoop();

  return () => {
    targets.delete(target);
    if (targets.size === 0 && animationFrame && typeof window !== "undefined") {
      window.cancelAnimationFrame(animationFrame);
      animationFrame = 0;
      lastFrameAt = 0;
    }
  };
}

function toNonNegativeSpeed(value: number | undefined): number {
  return typeof value === "number" && Number.isFinite(value) ? Math.max(0, value) : 0;
}

export function effectiveTelemetry(
  telemetry: TorrentTelemetry | undefined,
  fallbackUploadSpeed: number,
  fallbackDownloadSpeed: number,
): { upload: number; download: number; status?: string; animate: boolean } {
  if (!telemetry || isTelemetryStale(telemetry)) {
    return {
      upload: toNonNegativeSpeed(fallbackUploadSpeed),
      download: toNonNegativeSpeed(fallbackDownloadSpeed),
      animate: false,
    };
  }

  const status = telemetry.status?.toLowerCase();
  if (status === "paused" || status === "stopped" || status === "error" || status === "queued") {
    return { upload: 0, download: 0, status: telemetry.status, animate: false };
  }

  const upload = toNonNegativeSpeed(telemetry.uploadSpeed ?? fallbackUploadSpeed);
  const download = toNonNegativeSpeed(telemetry.downloadSpeed ?? fallbackDownloadSpeed);
  return {
    upload,
    download,
    status: telemetry.status,
    animate: upload > 0 || download > 0,
  };
}

export interface TorrentBandwidthSparklineProps {
  torrentId: number;
  fallbackUploadSpeed?: number;
  fallbackDownloadSpeed?: number;
  className?: string;
  style?: React.CSSProperties;
  showValues?: boolean;
  ariaLabel?: string;
}

export const TorrentBandwidthSparkline = React.memo<TorrentBandwidthSparklineProps>(
  ({
    torrentId,
    fallbackUploadSpeed = 0,
    fallbackDownloadSpeed = 0,
    className,
    style,
    showValues = false,
    ariaLabel,
  }) => {
    const canvasRef = useRef<HTMLCanvasElement>(null);
    const historyRef = useRef<BandwidthSample[]>([]);
    const dirtyRef = useRef(true);
    const animatedRef = useRef(false);
    const telemetry = useTorrentStore((state) => state.telemetry[torrentId]);
    const effective = effectiveTelemetry(
      telemetry,
      fallbackUploadSpeed,
      fallbackDownloadSpeed,
    );

    useEffect(() => {
      const nextSample = {
        timestamp: Date.now(),
        upload: effective.upload,
        download: effective.download,
      };
      const previous = historyRef.current[historyRef.current.length - 1];
      if (
        previous &&
        previous.upload === nextSample.upload &&
        previous.download === nextSample.download &&
        nextSample.timestamp - previous.timestamp < 250
      ) {
        return;
      }

      historyRef.current = [...historyRef.current, nextSample].slice(-MAX_SAMPLES);
      animatedRef.current = effective.animate;
      dirtyRef.current = true;
      ensureAnimationLoop();
    }, [effective.animate, effective.download, effective.upload]);

    useEffect(() => {
      const canvas = canvasRef.current;
      if (!canvas) {
        return undefined;
      }

      const target: RenderTarget = {
        canvas,
        history: historyRef,
        dirty: dirtyRef,
        animated: animatedRef,
      };
      const unregister = registerTarget(target);
      const observer = typeof ResizeObserver === "undefined"
        ? undefined
        : new ResizeObserver(() => {
            dirtyRef.current = true;
            ensureAnimationLoop();
          });
      observer?.observe(canvas);

      return () => {
        observer?.disconnect();
        unregister();
      };
    }, []);

    const latest = historyRef.current[historyRef.current.length - 1];
    const label = ariaLabel ?? `Upload ${formatSpeed(latest?.upload ?? effective.upload)}, download ${formatSpeed(latest?.download ?? effective.download)}`;

    return (
      <span
        className={className}
        style={{
          position: "relative",
          display: "block",
          overflow: "hidden",
          pointerEvents: "none",
          ...style,
        }}
        role="img"
        aria-label={label}
      >
        <canvas ref={canvasRef} aria-hidden="true" style={{ display: "block", width: "100%", height: "100%" }} />
        {showValues && (
          <span
            aria-hidden="true"
            style={{
              position: "absolute",
              right: 6,
              bottom: 3,
              display: "flex",
              gap: 8,
              fontSize: 10,
              lineHeight: 1,
              textShadow: "0 1px 3px rgba(0,0,0,.9)",
              whiteSpace: "nowrap",
            }}
          >
            <span style={{ color: DOWNLOAD_COLOR }}>↓ {formatSpeed(latest?.download ?? effective.download)}</span>
            <span style={{ color: UPLOAD_COLOR }}>↑ {formatSpeed(latest?.upload ?? effective.upload)}</span>
          </span>
        )}
      </span>
    );
  },
);

TorrentBandwidthSparkline.displayName = "TorrentBandwidthSparkline";
