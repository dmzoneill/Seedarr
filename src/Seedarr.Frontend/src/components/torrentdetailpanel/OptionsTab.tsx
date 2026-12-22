import { useState, useEffect } from "react";
import { useUpdateTorrent } from "../../api/hooks";
import type { Torrent } from "../../api/types";
import { trackTorrentOptionsSave } from "../../utils/analytics";

const PRIORITY_OPTIONS = [
  { value: "0", label: "Low" },
  { value: "1", label: "Normal" },
  { value: "2", label: "High" },
];

export function OptionsTab({ torrent }: { torrent: Torrent }) {
  const updateTorrent = useUpdateTorrent();
  const [priority, setPriority] = useState(String(torrent.priority));
  const [uploadLimit, setUploadLimit] = useState(torrent.uploadLimit);
  const [downloadLimit, setDownloadLimit] = useState(torrent.downloadLimit);
  const [superSeeding, setSuperSeeding] = useState(torrent.superSeeding);
  const [forceStart, setForceStart] = useState(torrent.forceStart);
  const [sequentialDownload, setSequentialDownload] = useState(
    torrent.sequentialDownload,
  );
  const [firstLastPiecePrio, setFirstLastPiecePrio] = useState(
    torrent.firstLastPiecePrio ?? false,
  );
  const [active, setActive] = useState(torrent.active);
  const [label, setLabel] = useState(torrent.label ?? "");
  const [simulatedUploadSpeed, setSimulatedUploadSpeed] = useState<number | "">(
    torrent.simulatedUploadSpeed ?? "",
  );
  const [downloadSpeed, setDownloadSpeed] = useState(torrent.downloadSpeed);
  const [announceInterval, setAnnounceInterval] = useState(
    torrent.announceInterval,
  );
  const [nextUpdate, setNextUpdate] = useState(torrent.nextUpdate);
  const [threshold, setThreshold] = useState(torrent.threshold);
  const [smallTorrentLimit, setSmallTorrentLimit] = useState(
    torrent.smallTorrentLimit,
  );
  const [uploaded, setUploaded] = useState(torrent.uploaded);
  const [downloaded, setDownloaded] = useState(torrent.downloaded);
  const [sessionUploaded, setSessionUploaded] = useState(
    torrent.sessionUploaded,
  );
  const [sessionDownloaded, setSessionDownloaded] = useState(
    torrent.sessionDownloaded,
  );
  const [perpetualDownload, setPerpetualDownload] = useState(torrent.perpetualDownload ?? false);
  const [simulatedDownloadSpeed, setSimulatedDownloadSpeed] = useState(torrent.simulatedDownloadSpeed ?? 0);
  const [dirty, setDirty] = useState(false);

  useEffect(() => {
    if (dirty) return;
    setPriority(String(torrent.priority));
    setUploadLimit(torrent.uploadLimit);
    setDownloadLimit(torrent.downloadLimit);
    setSuperSeeding(torrent.superSeeding);
    setForceStart(torrent.forceStart);
    setSequentialDownload(torrent.sequentialDownload);
    setFirstLastPiecePrio(torrent.firstLastPiecePrio ?? false);
    setActive(torrent.active);
    setLabel(torrent.label ?? "");
    setSimulatedUploadSpeed(torrent.simulatedUploadSpeed ?? "");
    setDownloadSpeed(torrent.downloadSpeed);
    setAnnounceInterval(torrent.announceInterval);
    setNextUpdate(torrent.nextUpdate);
    setThreshold(torrent.threshold);
    setSmallTorrentLimit(torrent.smallTorrentLimit);
    setUploaded(torrent.uploaded);
    setDownloaded(torrent.downloaded);
    setSessionUploaded(torrent.sessionUploaded);
    setSessionDownloaded(torrent.sessionDownloaded);
    setPerpetualDownload(torrent.perpetualDownload ?? false);
    setSimulatedDownloadSpeed(torrent.simulatedDownloadSpeed ?? 0);
  }, [torrent, dirty]);

  const handleSave = () => {
    const prioVal = Number.parseInt(priority, 10);
    trackTorrentOptionsSave({
      super_seeding: superSeeding,
      force_start: forceStart,
      has_upload_limit: uploadLimit > 0,
      has_download_limit: downloadLimit > 0,
      priority: prioVal,
    });
    updateTorrent.mutate(
      {
        ...torrent,
        priority: prioVal,
        uploadLimit,
        downloadLimit,
        superSeeding,
        forceStart,
        sequentialDownload,
        firstLastPiecePrio,
        active,
        label: label || null,
        simulatedUploadSpeed: simulatedUploadSpeed === "" ? null : simulatedUploadSpeed,
        downloadSpeed,
        announceInterval,
        nextUpdate,
        threshold,
        smallTorrentLimit,
        uploaded,
        downloaded,
        sessionUploaded,
        sessionDownloaded,
        perpetualDownload,
        simulatedDownloadSpeed: simulatedDownloadSpeed > 0 ? simulatedDownloadSpeed : null,
      },
      { onSuccess: () => { setDirty(false); } },
    );
  };

  const mark =
    <T,>(setter: (v: T) => void) =>
    (v: T) => {
      setter(v);
      setDirty(true);
    };
  const numChange =
    (setter: (v: number) => void) => (e: React.ChangeEvent<HTMLInputElement>) => {
      mark(setter)(Number.parseInt(e.target.value, 10) || 0);
    };
  const uploadSpeedChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const value = e.target.value;
    mark(setSimulatedUploadSpeed)(value === "" ? "" : Number.parseInt(value, 10) || 0);
  };

  return (
    <div className="detail-panel-options">
      <div className="options-section-title">Transfer</div>
      <div className="options-grid">
        <div className="form-group form-group-inline">
          <label htmlFor="opt-priority" className="form-label">Priority</label>
          <select
            id="opt-priority"
            className="form-select"
            value={priority}
            onChange={(e) => { mark(setPriority)(e.target.value); }}
          >
            {PRIORITY_OPTIONS.map((o) => (
              <option key={o.value} value={o.value}>
                {o.label}
              </option>
            ))}
          </select>
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-upload-limit" className="form-label">Upload Limit (KB/s)</label>
          <input
            id="opt-upload-limit"
            type="number"
            className="form-input"
            value={uploadLimit}
            onChange={numChange(setUploadLimit)}
            min={0}
          />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-download-limit" className="form-label">Download Limit (KB/s)</label>
          <input
            id="opt-download-limit"
            type="number"
            className="form-input"
            value={downloadLimit}
            onChange={numChange(setDownloadLimit)}
            min={0}
          />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-upload-speed" className="form-label">Upload Speed Override (B/s)</label>
          <input
            id="opt-upload-speed"
            type="number"
            className="form-input"
            value={simulatedUploadSpeed}
            onChange={uploadSpeedChange}
            min={0}
          />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-download-speed" className="form-label">Download Speed (B/s)</label>
          <input
            id="opt-download-speed"
            type="number"
            className="form-input"
            value={downloadSpeed}
            onChange={numChange(setDownloadSpeed)}
            min={0}
          />
        </div>
      </div>

      <div className="options-section-title">Seeding</div>
      <div className="options-grid">
        <div className="form-group form-group-inline">
          <label htmlFor="opt-active" className="form-label">Active</label>
          <label htmlFor="opt-active" className="toggle-switch" aria-label="Active">
            <input
              id="opt-active"
              type="checkbox"
              checked={active}
              onChange={(e) => { mark(setActive)(e.target.checked); }}
            />
            <span className="toggle-slider" />
          </label>
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-super-seeding" className="form-label">Super Seeding</label>
          <label htmlFor="opt-super-seeding" className="toggle-switch" aria-label="Super Seeding">
            <input
              id="opt-super-seeding"
              type="checkbox"
              checked={superSeeding}
              onChange={(e) => { mark(setSuperSeeding)(e.target.checked); }}
            />
            <span className="toggle-slider" />
          </label>
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-force-start" className="form-label">Force Start</label>
          <label htmlFor="opt-force-start" className="toggle-switch" aria-label="Force Start">
            <input
              id="opt-force-start"
              type="checkbox"
              checked={forceStart}
              onChange={(e) => { mark(setForceStart)(e.target.checked); }}
            />
            <span className="toggle-slider" />
          </label>
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-sequential-download" className="form-label">Sequential Download</label>
          <label htmlFor="opt-sequential-download" className="toggle-switch" aria-label="Sequential Download">
            <input
              id="opt-sequential-download"
              type="checkbox"
              checked={sequentialDownload}
              onChange={(e) => { mark(setSequentialDownload)(e.target.checked); }}
            />
            <span className="toggle-slider" />
          </label>
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-first-last-prio" className="form-label">First & Last Piece Priority</label>
          <label htmlFor="opt-first-last-prio" className="toggle-switch" aria-label="First & Last Piece Priority">
            <input
              id="opt-first-last-prio"
              type="checkbox"
              checked={firstLastPiecePrio}
              onChange={(e) => { mark(setFirstLastPiecePrio)(e.target.checked); }}
            />
            <span className="toggle-slider" />
          </label>
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-label" className="form-label">Label</label>
          <input
            id="opt-label"
            type="text"
            className="form-input"
            value={label}
            onChange={(e) => { mark(setLabel)(e.target.value); }}
            placeholder="e.g. movies"
          />
        </div>
      </div>

      <div className="options-section-title">Simulation</div>
      <div className="options-grid">
        <div className="form-group form-group-inline">
          <label htmlFor="opt-perpetual-download" className="form-label">Perpetual Download</label>
          <label htmlFor="opt-perpetual-download" className="toggle-switch" aria-label="Perpetual Download">
            <input id="opt-perpetual-download" type="checkbox" checked={perpetualDownload} onChange={(e) => { mark(setPerpetualDownload)(e.target.checked); }} />
            <span className="toggle-slider" />
          </label>
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-simulated-download-speed" className="form-label">Simulated Download Override (B/s)</label>
          <input id="opt-simulated-download-speed" type="number" className="form-input" value={simulatedDownloadSpeed} onChange={numChange(setSimulatedDownloadSpeed)} min={0} />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-announce-interval" className="form-label">Announce Interval (s)</label>
          <input
            id="opt-announce-interval"
            type="number"
            className="form-input"
            value={announceInterval}
            onChange={numChange(setAnnounceInterval)}
            min={0}
          />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-next-update" className="form-label">Next Update (s)</label>
          <input
            id="opt-next-update"
            type="number"
            className="form-input"
            value={nextUpdate}
            onChange={numChange(setNextUpdate)}
            min={0}
          />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-threshold" className="form-label">Threshold</label>
          <input
            id="opt-threshold"
            type="number"
            className="form-input"
            value={threshold}
            onChange={numChange(setThreshold)}
            min={0}
          />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-small-torrent-limit" className="form-label">Small Torrent Limit</label>
          <input
            id="opt-small-torrent-limit"
            type="number"
            className="form-input"
            value={smallTorrentLimit}
            onChange={numChange(setSmallTorrentLimit)}
            min={0}
          />
        </div>
      </div>

      <div className="options-section-title">Totals</div>
      <div className="options-grid">
        <div className="form-group form-group-inline">
          <label htmlFor="opt-total-uploaded" className="form-label">Total Uploaded</label>
          <input
            id="opt-total-uploaded"
            type="number"
            className="form-input"
            value={uploaded}
            onChange={numChange(setUploaded)}
            min={0}
          />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-total-downloaded" className="form-label">Total Downloaded</label>
          <input
            id="opt-total-downloaded"
            type="number"
            className="form-input"
            value={downloaded}
            onChange={numChange(setDownloaded)}
            min={0}
          />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-session-uploaded" className="form-label">Session Uploaded</label>
          <input
            id="opt-session-uploaded"
            type="number"
            className="form-input"
            value={sessionUploaded}
            onChange={numChange(setSessionUploaded)}
            min={0}
          />
        </div>
        <div className="form-group form-group-inline">
          <label htmlFor="opt-session-downloaded" className="form-label">Session Downloaded</label>
          <input
            id="opt-session-downloaded"
            type="number"
            className="form-input"
            value={sessionDownloaded}
            onChange={numChange(setSessionDownloaded)}
            min={0}
          />
        </div>
      </div>

      <div className="form-actions">
        <button
          className="btn btn-success btn-small"
          onClick={handleSave}
          disabled={!dirty || updateTorrent.isPending}
        >
          {updateTorrent.isPending ? "Saving..." : "Save"}
        </button>
      </div>
    </div>
  );
}
