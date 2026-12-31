/**
 * Largest-Triangle-Three-Buckets (LTTB) downsampling algorithm.
 *
 * Downsamples time series data down to `targetPoints` while preserving visual peaks,
 * troughs, and overall curve geometry without sacrificing peak bandwidth spikes.
 *
 * @param data Source dataset to downsample
 * @param targetPoints Desired number of points in the downsampled output
 * @param getX Accessor for the X dimension (e.g. index, timestamp)
 * @param getY Accessor for the Y dimension (e.g. speed, value)
 */
export function downsampleLTTB<T>(
  data: T[] | null | undefined,
  targetPoints: number,
  getX: (d: T) => number,
  getY: (d: T) => number,
): T[] {
  if (!data || data.length === 0) {
    return [];
  }

  if (targetPoints <= 0) {
    return [];
  }

  if (targetPoints >= data.length) {
    return data;
  }

  if (targetPoints === 1) {
    return [data[0]];
  }

  if (targetPoints === 2) {
    return [data[0], data[data.length - 1]];
  }

  const sampled: T[] = [data[0]];
  const bucketSize = (data.length - 2) / (targetPoints - 2);

  let aPoint = data[0]; // Point A initially points to the first point

  for (let i = 0; i < targetPoints - 2; i++) {
    // Point C: calculate average of the next bucket (i + 1)
    const nextBucketStart = Math.floor((i + 1) * bucketSize) + 1;
    const nextBucketEnd = Math.min(
      Math.floor((i + 2) * bucketSize) + 1,
      data.length,
    );

    let avgX = 0;
    let avgY = 0;
    const nextCount = nextBucketEnd - nextBucketStart;

    if (nextCount > 0) {
      for (const point of data.slice(nextBucketStart, nextBucketEnd)) {
        avgX += getX(point);
        avgY += getY(point);
      }
      avgX /= nextCount;
      avgY /= nextCount;
    } else {
      const last = data[data.length - 1];
      avgX = getX(last);
      avgY = getY(last);
    }

    // Current bucket (bucket i)
    const currBucketStart = Math.floor(i * bucketSize) + 1;
    const currBucketEnd = Math.min(
      Math.floor((i + 1) * bucketSize) + 1,
      data.length,
    );

    const aX = getX(aPoint);
    const aY = getY(aPoint);

    let maxArea = -1;
    let maxAreaPoint = aPoint;

    for (const point of data.slice(currBucketStart, currBucketEnd)) {
      const bX = getX(point);
      const bY = getY(point);

      // Triangle area = 0.5 * |(Ax - Cx)(By - Ay) - (Ax - Bx)(Cy - Ay)|
      const area =
        Math.abs((aX - avgX) * (bY - aY) - (aX - bX) * (avgY - aY)) * 0.5;

      if (area > maxArea) {
        maxArea = area;
        maxAreaPoint = point;
      }
    }

    sampled.push(maxAreaPoint);
    aPoint = maxAreaPoint; // Next Point A is the chosen Point B
  }

  // Always retain the final point
  sampled.push(data[data.length - 1]);

  return sampled;
}

export interface SpeedDataPoint {
  uploadSpeed: number;
  downloadSpeed: number;
  timestamp?: number;
}

/**
 * Fixed-size circular ring buffer backed by typed Float64Array and Float32Arrays.
 *
 * Avoids object allocation and GC churn for high-frequency telemetry data streams.
 */
export class SpeedRingBuffer {
  private capacity: number;
  private timestamps: DataView;
  private uploadSpeeds: DataView;
  private downloadSpeeds: DataView;
  private head: number = 0;
  private count: number = 0;

  constructor(capacity: number = 1800) {
    this.capacity = capacity;
    this.timestamps = new DataView(new ArrayBuffer(capacity * 8));
    this.uploadSpeeds = new DataView(new ArrayBuffer(capacity * 4));
    this.downloadSpeeds = new DataView(new ArrayBuffer(capacity * 4));
  }

  public push(
    timestamp: number,
    uploadSpeed: number,
    downloadSpeed: number,
  ): void {
    if (this.count < this.capacity) {
      const idx = (this.head + this.count) % this.capacity;
      this.timestamps.setFloat64(idx * 8, timestamp, true);
      this.uploadSpeeds.setFloat32(idx * 4, uploadSpeed, true);
      this.downloadSpeeds.setFloat32(idx * 4, downloadSpeed, true);
      this.count++;
    } else {
      this.timestamps.setFloat64(this.head * 8, timestamp, true);
      this.uploadSpeeds.setFloat32(this.head * 4, uploadSpeed, true);
      this.downloadSpeeds.setFloat32(this.head * 4, downloadSpeed, true);
      this.head = (this.head + 1) % this.capacity;
    }
  }

  public getPoints(maxCount?: number): SpeedDataPoint[] {
    const n =
      maxCount !== undefined ? Math.min(this.count, maxCount) : this.count;
    if (n === 0) return [];

    const startIndex = (this.head + this.count - n) % this.capacity;
    const result: SpeedDataPoint[] = [];

    for (let i = 0; i < n; i++) {
      const idx = (startIndex + i) % this.capacity;
      result.push({
        timestamp: this.timestamps.getFloat64(idx * 8, true),
        uploadSpeed: this.uploadSpeeds.getFloat32(idx * 4, true),
        downloadSpeed: this.downloadSpeeds.getFloat32(idx * 4, true),
      });
    }

    return result;
  }

  public get size(): number {
    return this.count;
  }

  public get maxCapacity(): number {
    return this.capacity;
  }

  public clear(): void {
    this.head = 0;
    this.count = 0;
  }
}
