import {
  useNetworkConfig,
  useSaveNetworkConfig,
  useBitTorrentConfig,
  useSaveBitTorrentConfig,
  useNetworkStatus,
} from "../../api/hooks";
import { ownValue } from "../../utils/ownValue";

export function NetworkSwarmCard() {
  const { data: networkConfig, isLoading: isNetworkLoading } =
    useNetworkConfig();
  const saveNetworkConfig = useSaveNetworkConfig();

  const { data: bitTorrentConfig, isLoading: isBtLoading } =
    useBitTorrentConfig();
  const saveBitTorrentConfig = useSaveBitTorrentConfig();

  const { data: networkStatus } = useNetworkStatus();

  const isKillSwitchActive =
    networkStatus?.isVpnKillSwitchActive ??
    networkConfig?.enableVpnKillSwitch ??
    false;

  const handleToggleKillSwitch = () => {
    if (!networkConfig) return;
    saveNetworkConfig.mutate({
      ...networkConfig,
      enableVpnKillSwitch: !networkConfig.enableVpnKillSwitch,
    });
  };

  const handleGlobalConnChange = (val: number) => {
    if (!networkConfig) return;
    saveNetworkConfig.mutate({
      ...networkConfig,
      maxGlobalConnections: val,
    });
  };

  const handlePerTorrentConnChange = (val: number) => {
    if (!networkConfig) return;
    saveNetworkConfig.mutate({
      ...networkConfig,
      maxPerTorrentConnections: val,
    });
  };

  const handleToggleBtFlag = (
    flag: "enableDht" | "enablePex" | "enableLpd",
  ) => {
    if (!bitTorrentConfig) return;
    saveBitTorrentConfig.mutate({
      ...bitTorrentConfig,
      [flag]: !ownValue({ ...bitTorrentConfig }, flag),
    });
  };

  if (isNetworkLoading || isBtLoading) {
    return (
      <div className="quick-settings-card">
        <div className="quick-settings-card-header">
          <span className="quick-settings-card-title">Network & Swarms</span>
        </div>
        <div className="quick-settings-loading">
          Loading network settings...
        </div>
      </div>
    );
  }

  const globalConns = networkConfig?.maxGlobalConnections ?? 200;
  const perTorrentConns = networkConfig?.maxPerTorrentConnections ?? 50;
  const dht = bitTorrentConfig?.enableDht ?? true;
  const pex = bitTorrentConfig?.enablePex ?? true;
  const lpd = bitTorrentConfig?.enableLpd ?? true;

  return (
    <div className="quick-settings-card">
      <div className="quick-settings-card-header">
        <div className="quick-settings-card-title-group">
          <span className="quick-settings-card-icon">🌐</span>
          <span className="quick-settings-card-title">Network & Swarms</span>
        </div>
        <div
          className={`quick-settings-vpn-badge ${
            isKillSwitchActive ? "vpn-active" : "vpn-inactive"
          }`}
          role="button"
          tabIndex={0}
          title={
            isKillSwitchActive
              ? `Kill Switch Active: Swarm bound to ${networkStatus?.boundInterface || "VPN"} (${networkStatus?.boundIp || "Protected"})`
              : "Kill Switch Disabled: Direct connections permitted"
          }
          onClick={handleToggleKillSwitch}
          onKeyDown={(e) => {
            if (e.key === "Enter" || e.key === " ") {
              e.preventDefault();
              handleToggleKillSwitch();
            }
          }}
          style={{ cursor: "pointer" }}
        >
          {isKillSwitchActive ? "🛡️ Kill Switch ON" : "⚠️ Direct Route"}
        </div>
      </div>

      <div className="quick-settings-card-body">
        {/* Connection Limits Dropdowns */}
        <div className="quick-settings-grid-row">
          <div className="quick-settings-select-group">
            <span className="quick-settings-label">Global Conns</span>
            <select
              className="quick-settings-select"
              value={globalConns}
              onChange={(e) => { handleGlobalConnChange(Number(e.target.value)); }}
            >
              <option value={50}>50</option>
              <option value={100}>100</option>
              <option value={200}>200</option>
              <option value={500}>500</option>
              <option value={1000}>1000</option>
              <option value={2000}>2000</option>
            </select>
          </div>

          <div className="quick-settings-select-group">
            <span className="quick-settings-label">Per-Torrent</span>
            <select
              className="quick-settings-select"
              value={perTorrentConns}
              onChange={(e) => { handlePerTorrentConnChange(Number(e.target.value)); }
              }
            >
              <option value={20}>20</option>
              <option value={50}>50</option>
              <option value={100}>100</option>
              <option value={200}>200</option>
              <option value={500}>500</option>
            </select>
          </div>
        </div>

        {/* Swarm Protocol Chips (DHT, PEX, LPD) */}
        <div className="quick-settings-protocols-section">
          <span className="quick-settings-sublabel">
            Swarm Discovery Protocols:
          </span>
          <div className="quick-settings-protocol-chips">
            <button
              type="button"
              className={`quick-settings-protocol-chip ${dht ? "active" : ""}`}
              onClick={() => { handleToggleBtFlag("enableDht"); }}
              title="Toggle Mainline Distributed Hash Table"
            >
              <span className="quick-settings-chip-dot" />
              DHT {dht ? "ON" : "OFF"}
            </button>
            <button
              type="button"
              className={`quick-settings-protocol-chip ${pex ? "active" : ""}`}
              onClick={() => { handleToggleBtFlag("enablePex"); }}
              title="Toggle Peer Exchange protocol (BEP 11)"
            >
              <span className="quick-settings-chip-dot" />
              PEX {pex ? "ON" : "OFF"}
            </button>
            <button
              type="button"
              className={`quick-settings-protocol-chip ${lpd ? "active" : ""}`}
              onClick={() => { handleToggleBtFlag("enableLpd"); }}
              title="Toggle Local Peer Discovery (LSD/LPD)"
            >
              <span className="quick-settings-chip-dot" />
              LPD {lpd ? "ON" : "OFF"}
            </button>
          </div>
        </div>

        {/* Status info */}
        <div
          className="quick-settings-network-info"
          style={{
            display: "flex",
            flexDirection: "column",
            gap: "0.25rem",
            fontSize: "0.78rem",
          }}
        >
          <div
            style={{
              display: "flex",
              justifyContent: "space-between",
              alignItems: "center",
              flexWrap: "wrap",
              gap: "0.5rem",
            }}
          >
            <span>
              Swarm IP:{" "}
              <strong>
                {networkStatus?.boundIp ||
                  networkStatus?.localIp ||
                  "127.0.0.1"}
              </strong>
              {networkStatus?.boundInterface &&
                networkStatus.boundInterface !== "Any" && (
                  <span
                    style={{
                      marginLeft: "0.35rem",
                      fontSize: "0.72rem",
                      padding: "0.1rem 0.35rem",
                      borderRadius: "4px",
                      backgroundColor: isKillSwitchActive
                        ? "rgba(40, 167, 69, 0.2)"
                        : "rgba(200, 168, 78, 0.2)",
                      color: isKillSwitchActive
                        ? "var(--success, #28a745)"
                        : "var(--accent, #c8a84e)",
                      border: `1px solid ${
                        isKillSwitchActive
                          ? "var(--success, #28a745)"
                          : "var(--accent, #c8a84e)"
                      }`,
                    }}
                  >
                    {isKillSwitchActive ? "🛡️ " : ""}
                    {networkStatus.boundInterface}
                  </span>
                )}
            </span>
            {networkStatus?.physicalIp && (
              <span
                title="Primary host physical LAN IP"
                style={{ color: "var(--text-secondary)" }}
              >
                Host: <span>{networkStatus.physicalIp}</span>
              </span>
            )}
          </div>
          <div
            style={{
              display: "flex",
              justifyContent: "space-between",
              alignItems: "center",
            }}
          >
            <span>
              Public IP: {networkStatus?.externalIp || "Not Detected"}
            </span>
            <span>
              UPnP: {networkConfig?.upnpEnabled ? "Active" : "Disabled"}
            </span>
          </div>
        </div>
      </div>
    </div>
  );
}

export default NetworkSwarmCard;
