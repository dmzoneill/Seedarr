import { useState, useEffect } from "react";
import { Torrent } from "../../api/types";
import { useUpdateTorrent } from "../../api/hooks";
import { trackTorrentOptionsSave } from "../../utils/analytics";

const priorityOptions = [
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
  const [label, setLabel] = useState(torrent.label ?? "");
  const [perpetualDownload, setPerpetualDownload] = useState(torrent.perpetualDownload ?? false);
  const [simulatedDownloadSpeed, setSimulatedDownloadSpeed] = useState(torrent.simulatedDownloadSpeed ?? 0);
  const [simulatedUploadSpeed, setSimulatedUploadSpeed] = useState<number | "">(
    torrent.simulatedUploadSpeed ?? "",
  );
  const [dirty, setDirty] = useState(false);

  useEffect(() => {
    if (dirty) return;
    setPriority(String(torrent.priority));
    setUploadLimit(torrent.uploadLimit);
    setDownloadLimit(torrent.downloadLimit);
    setSuperSeeding(torrent.superSeeding);
    setForceStart(torrent.forceStart);
    setLabel(torrent.label ?? "");
    setPerpetualDownload(torrent.perpetualDownload ?? false);
    setSimulatedDownloadSpeed(torrent.simulatedDownloadSpeed ?? 0);
    setSimulatedUploadSpeed(torrent.simulatedUploadSpeed ?? "");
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
        label: label || null,
        perpetualDownload,
        simulatedDownloadSpeed: simulatedDownloadSpeed > 0 ? simulatedDownloadSpeed : null,
        simulatedUploadSpeed: simulatedUploadSpeed === "" ? null : simulatedUploadSpeed,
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

  return (
    <div className="card">
      <h3>Options</h3>
      <div className="form-group">
        <label htmlFor="popt-simulated-upload-speed" className="form-label">
          Upload Speed Override
          <span className="form-hint">Bytes per second, 0 = stop simulated upload</span>
        </label>
        <input id="popt-simulated-upload-speed" type="number" className="form-input" value={simulatedUploadSpeed} onChange={(e) => { const value = e.target.value; mark(setSimulatedUploadSpeed)(value === "" ? "" : Number.parseInt(value, 10) || 0); }} min={0} />
      </div>
      <div className="form-group">
        <label htmlFor="popt-perpetual-download" className="form-label">
          Perpetual Download
          <span className="form-hint">Continue simulated downloading after completion</span>
        </label>
        <label htmlFor="popt-perpetual-download" className="toggle-switch" aria-label="Perpetual Download">
          <input id="popt-perpetual-download" type="checkbox" checked={perpetualDownload} onChange={(e) => { mark(setPerpetualDownload)(e.target.checked); }} />
          <span className="toggle-slider" />
        </label>
      </div>
      <div className="form-group">
        <label htmlFor="popt-simulated-download-speed" className="form-label">
          Simulated Download Override
          <span className="form-hint">Bytes per second, 0 = automatic</span>
        </label>
        <input id="popt-simulated-download-speed" type="number" className="form-input" value={simulatedDownloadSpeed} onChange={(e) => { mark(setSimulatedDownloadSpeed)(Number.parseInt(e.target.value, 10) || 0); }} min={0} />
      </div>
      <div className="form-group">
        <label htmlFor="popt-priority" className="form-label">
          Priority
          <span className="form-hint">Torrent priority level</span>
        </label>
        <select
          id="popt-priority"
          className="form-select"
          value={priority}
          onChange={(e) => { mark(setPriority)(e.target.value); }}
        >
          {priorityOptions.map((o) => (
            <option key={o.value} value={o.value}>
              {o.label}
            </option>
          ))}
        </select>
      </div>
      <div className="form-group">
        <label htmlFor="popt-upload-limit" className="form-label">
          Upload Speed Limit
          <span className="form-hint">KB/s, 0 = use global limit</span>
        </label>
        <input
          id="popt-upload-limit"
          type="number"
          className="form-input"
          value={uploadLimit}
          onChange={(e) => { mark(setUploadLimit)(Number.parseInt(e.target.value, 10) || 0); }
          }
          min={0}
        />
      </div>
      <div className="form-group">
        <label htmlFor="popt-download-limit" className="form-label">
          Download Speed Limit
          <span className="form-hint">KB/s, 0 = use global limit</span>
        </label>
        <input
          id="popt-download-limit"
          type="number"
          className="form-input"
          value={downloadLimit}
          onChange={(e) => { mark(setDownloadLimit)(Number.parseInt(e.target.value, 10) || 0); }
          }
          min={0}
        />
      </div>
      <div className="form-group">
        <label htmlFor="popt-super-seeding" className="form-label">
          Super Seeding
          <span className="form-hint">Enable super seeding mode</span>
        </label>
        <label htmlFor="popt-super-seeding" className="toggle-switch" aria-label="Super Seeding">
          <input
            id="popt-super-seeding"
            type="checkbox"
            checked={superSeeding}
            onChange={(e) => { mark(setSuperSeeding)(e.target.checked); }}
          />
          <span className="toggle-slider" />
        </label>
      </div>
      <div className="form-group">
        <label htmlFor="popt-force-start" className="form-label">
          Force Start
          <span className="form-hint">Bypass queue and start immediately</span>
        </label>
        <label htmlFor="popt-force-start" className="toggle-switch" aria-label="Force Start">
          <input
            id="popt-force-start"
            type="checkbox"
            checked={forceStart}
            onChange={(e) => { mark(setForceStart)(e.target.checked); }}
          />
          <span className="toggle-slider" />
        </label>
      </div>
      <div className="form-group">
        <label htmlFor="popt-label" className="form-label">
          Label
          <span className="form-hint">Optional label for organization</span>
        </label>
        <input
          id="popt-label"
          type="text"
          className="form-input"
          value={label}
          onChange={(e) => { mark(setLabel)(e.target.value); }}
          placeholder="e.g. movies, music"
        />
      </div>
      <div className="form-actions">
        <button
          className="btn btn-success"
          onClick={handleSave}
          disabled={!dirty || updateTorrent.isPending}
        >
          {updateTorrent.isPending ? "Saving..." : "Save"}
        </button>
        {updateTorrent.isError && (
          <span
            className="error"
            style={{ marginLeft: "0.75rem", fontSize: "0.85rem" }}
          >
            Failed to save: {updateTorrent.error?.message}
          </span>
        )}
        {updateTorrent.isSuccess && !dirty && (
          <span
            style={{
              marginLeft: "0.75rem",
              fontSize: "0.85rem",
              color: "var(--success)",
            }}
          >
            Saved
          </span>
        )}
      </div>
    </div>
  );
}
