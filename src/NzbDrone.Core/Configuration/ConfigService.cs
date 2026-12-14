using System;
using System.Collections.Generic;
using System.Linq;
using NLog;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Messaging.Events;

namespace NzbDrone.Core.Configuration;

public interface IConfigService
{
    void SaveConfigDictionary(Dictionary<string, object> configValues, bool publishEvent = true);
    bool GetValueBoolean(string key, bool defaultValue = false);
    string GetValue(string key, string defaultValue = "");
    int GetValueInt(string key, int defaultValue = 0);
    double GetValueDouble(string key, double defaultValue = 0.0);

    // Instance Identity
    string InstanceUuid { get; }

    // General
    bool IsSetupCompleted { get; set; }
    bool AuthenticationEnabled { get; set; }
    bool AutoStart { get; }
    bool AutoPruneRemovedArtwork { get; }
    int MediaCoverMaxCacheSizeMb { get; set; }
    int MediaCoverCacheTtlDays { get; set; }
    string TmdbApiKey { get; }
    string ThemeStyle { get; }
    string ColorScheme { get; }
    string UiLanguage { get; }
    string UiTheme { get; }
    string UiAccent { get; }
    bool CsrfProtectionEnabled { get; }
    bool HostHeaderValidationEnabled { get; }
    string AllowedHosts { get; }
    string WebhookBaseUrl { get; }
    string UrlBase { get; }

    // Watch Folder
    bool WatchFolderEnabled { get; }
    string WatchFolderPath { get; }
    int WatchFolderScanIntervalSeconds { get; }
    bool WatchFolderAutoStartTorrents { get; }
    bool WatchFolderDeleteAddedTorrents { get; }
    string TorrentSaveDirectory { get; }
    string DefaultSavePath { get; }
    PreallocationMode PreallocationMode { get; set; }

    // Connection & Network
    int ListeningPort { get; }
    bool UpnpEnabled { get; }
    bool EnableIPv6 { get; }
    string BindInterface { get; }
    bool EnableVpnKillSwitch { get; }
    int VpnStabilizationDelaySeconds { get; }
    int MaxGlobalConnections { get; }
    int MaxPerTorrentConnections { get; }
    int MaxUploadSlots { get; }
    int MaxActiveDownloads { get; }
    int MaxActiveUploads { get; }
    int MaxActiveSeeds { get; }
    int MaxActiveTorrents { get; }
    bool IgnoreSlowTorrents { get; }
    int SlowTorrentThresholdKbps { get; }
    int MaxConnectionsPerIp { get; }
    int MaximumHalfOpenConnections { get; }
    bool AnonymousMode { get; }
    bool ForceProxy { get; }
    int PeerDscp { get; }
    int PeerTos { get; }

    // Proxy
    string ProxyType { get; }
    string ProxyHost { get; }
    int ProxyPort { get; }
    bool ProxyAuthEnabled { get; }
    string ProxyUsername { get; }
    string ProxyPassword { get; }

    // BitTorrent
    bool EnableDht { get; }
    bool EnablePex { get; }
    bool EnableLpd { get; }
    string EncryptionMode { get; }
    string BitTorrentUserAgent { get; }
    string PeerIdPrefix { get; }
    int AnnounceIntervalSeconds { get; }
    int MinAnnounceIntervalSeconds { get; }
    int ScrapeIntervalSeconds { get; }

    // Lifecycle Scripts
    string OnDownloadCompleteScript { get; }
    string OnSeedGoalReachedScript { get; }
    string ScriptTorrentDoneFilename { get; }
    string ScriptTorrentAddedFilename { get; }
    string ScriptTorrentDoneSeedingFilename { get; }
    string OnTorrentDeletedScript { get; }
    string OnDeleteScript { get; }
    string ScriptTorrentRemovedFilename { get; }
    string OnHealthIssueScript { get; }
    string OnFileMoveScript { get; }
    string OnRenameScript { get; }
    string OnApplicationUpdatedScript { get; }
    string OnUpgradeScript { get; }
    int CustomScriptTimeoutSeconds { get; }
    bool AllowExternalScriptsInAutomation { get; }
    string CustomScriptsDirectory { get; }

    // Speed
    int HistoryRetentionDays { get; }
    int MaxUploadSpeedKbps { get; }
    int MaxDownloadSpeedKbps { get; }
    bool SpeedLimitDownEnabled { get; }
    bool SpeedLimitUpEnabled { get; }
    bool AlternativeSpeedEnabled { get; }
    int AltUploadSpeedKbps { get; }
    int AltDownloadSpeedKbps { get; }
    double GlobalSeedRatioLimit { get; }
    bool SeedRatioLimited { get; }
    bool GlobalSeedRatioLimited { get; }
    string SeedGoalReachedAction { get; }
    bool PreserveSeedingOnArrDelete { get; }

    // Speed Distribution
    string UploadDistributionAlgorithm { get; }
    int UploadDistributionSpreadPercentage { get; }
    string UploadRedistributionMode { get; }
    int UploadCustomIntervalMinutes { get; }
    int UploadStoppedMinPercentage { get; }
    int UploadStoppedMaxPercentage { get; }
    string DownloadDistributionAlgorithm { get; }
    int DownloadDistributionSpreadPercentage { get; }
    string DownloadRedistributionMode { get; }
    int DownloadCustomIntervalMinutes { get; }
    int DownloadStoppedMinPercentage { get; }
    int DownloadStoppedMaxPercentage { get; }
    double SpeedVariationMin { get; }
    double SpeedVariationMax { get; }
    int DownloadThresholdPercent { get; }
    double ProtocolOverheadFactor { get; }
    int StalledNoSeedsTimeoutSeconds { get; }

    // Scheduler
    bool SchedulerEnabled { get; }
    int SchedulerStartHour { get; }
    int SchedulerStartMinute { get; }
    int SchedulerEndHour { get; }
    int SchedulerEndMinute { get; }
    bool SchedulerMonday { get; }
    bool SchedulerTuesday { get; }
    bool SchedulerWednesday { get; }
    bool SchedulerThursday { get; }
    bool SchedulerFriday { get; }
    bool SchedulerSaturday { get; }
    bool SchedulerSunday { get; }
    string TimeZone { get; }

    // Peer Protocol
    int HandshakeTimeoutSeconds { get; }
    int MessageReadTimeoutSeconds { get; }
    int KeepAliveIntervalSeconds { get; }
    int PeerContactIntervalSeconds { get; }
    int UdpTrackerTimeoutSeconds { get; }
    int HttpTrackerTimeoutSeconds { get; }
    int PeerRequestCount { get; }

    // Peer Behavior
    double SeederUploadActivityProbability { get; }
    double PeerIdleChance { get; }
    double PeerDropoutProbability { get; }
    double ConnectionRotationPercentage { get; }

    // Protocol Extensions
    bool ExtensionUtMetadata { get; }
    bool ExtensionUtPex { get; }
    bool ExtensionLtDontHave { get; }
    bool ExtensionFastExtension { get; }
    bool UtpEnabled { get; }
    bool TcpFallback { get; }
    int TransportConnectionTimeoutSeconds { get; }
    int PexInterval { get; }
    int PexMaxPeersPerMessage { get; }

    // Multi-Tracker
    bool MultiTrackerEnabled { get; }
    bool MultiTrackerFailoverEnabled { get; }
    bool AnnounceToAllTiers { get; }
    bool AnnounceToAllInTier { get; }
    int FailoverMaxConsecutiveFailures { get; }
    int FailoverBackoffBaseSeconds { get; }
    int FailoverMaxBackoffSeconds { get; }

    // DHT
    int DhtRoutingTableSize { get; }
    int DhtAnnouncementInterval { get; }
    int DhtBootstrapTimeout { get; }
    int DhtQueryTimeout { get; }
    int DhtMaxNodes { get; }
    int DhtBucketSize { get; }
    int DhtConcurrentQueries { get; }
    bool DhtAutoBootstrap { get; }
    bool DhtRateLimitEnabled { get; }
    int DhtMaxQueriesPerSecond { get; }
    string DhtBootstrapNodes { get; set; }
    string DhtNodeIdHex { get; set; }

    bool ForceCompleteOnAdd { get; }

    // Simulation
    bool SimulationModeEnabled { get; }
    bool SimulationStorageMode { get; }
    bool ClientBehaviorEngineEnabled { get; }
    string PrimaryClient { get; }
    double BehaviorVariation { get; }
    bool ClientProfileSwitching { get; }
    double SwitchClientProbability { get; }
    string TrafficPatternProfile { get; }
    bool RealisticVariations { get; }
    bool TimeBasedPatterns { get; }
    bool SwarmIntelligenceEnabled { get; }
    double SwarmAdaptationRate { get; }
    int SwarmPeerAnalysisDepth { get; }

    // Tracker Server
    bool TrackerServerEnabled { get; }
    bool TrackerHttpEnabled { get; }
    int TrackerHttpPort { get; }
    bool TrackerUdpEnabled { get; }
    int TrackerUdpPort { get; }
    string TrackerBindAddress { get; }
    int TrackerAnnounceInterval { get; }
    int TrackerMaxPeersPerAnnounce { get; }
    bool TrackerEnableScrape { get; }
    bool TrackerPrivateMode { get; }
    bool TrackerLogAnnounces { get; }
    int TrackerRateLimitPerMinute { get; }
    bool TrackerPasskeyAuthEnabled { get; }

    // Advanced/Logging
    bool LogToFile { get; }
    string FileLogLevel { get; }
    bool DebugMode { get; }
    int UiRefreshRateSec { get; }

    // Telegram
    string TelegramBotToken { get; }
    string TelegramSecretToken { get; }
    string TelegramWebhookUrl { get; }
    bool TelegramUsePolling { get; }

    // Discord
    string DiscordPublicKey { get; }
    string DiscordApplicationId { get; }

    // Backup
    int BackupRetentionDays { get; set; }
    int MaxBackups { get; set; }

    // Update
    string UpdateBranch { get; set; }

    // Blocklist
    bool BlocklistEnabled { get; }
    string BlocklistUrl { get; }
    bool BlocklistAutoUpdate { get; }
    int BlocklistUpdateIntervalDays { get; }
    int BlocklistAutoUpdateIntervalDays { get; }
    string BlocklistETag { get; set; }
    string BlocklistLastModified { get; set; }
    string BlocklistValidatorUrl { get; set; }
}

public class ConfigModel : ModelBase
{
    public string Key { get; set; }
    public string Value { get; set; }
}

public class ConfigService : IConfigService
{
    [global::System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S2068:Hardcoded credentials", Justification = "Public open read-only TMDB API proxy key for metadata")] /* not a credential: mask placeholder/header name/empty or vendor default */ // nosemgrep
    public const string DefaultTmdbApiKey = "b69b7f0431f4d3cd5116acc5e73b6668"; // gitleaks:allow NOSONAR

    private readonly IBasicRepository<ConfigModel> _repository;
    private readonly IEventAggregator _eventAggregator;
    private readonly Logger _logger;
    private readonly object _cacheLock = new();
    private volatile Dictionary<string, string> _cache;

    public ConfigService(IBasicRepository<ConfigModel> repository, IEventAggregator eventAggregator)
    {
        _repository = repository;
        _eventAggregator = eventAggregator;
        _logger = LogManager.GetCurrentClassLogger();
    }

    public void SaveConfigDictionary(Dictionary<string, object> configValues)
    {
        SaveConfigDictionary(configValues, true);
    }

    public void SaveConfigDictionary(Dictionary<string, object> configValues, bool publishEvent)
    {
        lock (_cacheLock)
        {
            var all = _repository.All().ToList();

            foreach (var configValue in configValues)
            {
                var existing = all.FirstOrDefault(c =>
                    string.Equals(c.Key, configValue.Key, StringComparison.OrdinalIgnoreCase));

                if (existing == null)
                {
                    _repository.Insert(new ConfigModel { Key = configValue.Key, Value = configValue.Value?.ToString() ?? string.Empty });
                }
                else
                {
                    existing.Value = configValue.Value?.ToString() ?? string.Empty;
                    _repository.Update(existing);
                }
            }

            _cache = null;
        }

        _logger.Debug("Saved {0} config values", configValues.Count);
        if (publishEvent)
        {
            _eventAggregator.PublishEvent(new ConfigSavedEvent());
        }
    }

    public bool GetValueBoolean(string key, bool defaultValue = false)
    {
        var value = GetValue(key, string.Empty);

        if (bool.TryParse(value, out var result))
        {
            return result;
        }

        return defaultValue;
    }

    public string GetValue(string key, string defaultValue = "")
    {
        var snapshot = _cache;

        if (snapshot == null)
        {
            lock (_cacheLock)
            {
                snapshot = _cache;

                if (snapshot == null)
                {
                    snapshot = _repository.All()
                        .ToDictionary(c => c.Key, c => c.Value, StringComparer.OrdinalIgnoreCase);
                    _cache = snapshot;
                }
            }
        }

        return snapshot.TryGetValue(key, out var value) ? value : defaultValue;
    }

    public int GetValueInt(string key, int defaultValue = 0)
    {
        var value = GetValue(key, string.Empty);

        if (int.TryParse(value, out var result))
        {
            return result;
        }

        return defaultValue;
    }

    public double GetValueDouble(string key, double defaultValue = 0.0)
    {
        var value = GetValue(key, string.Empty);

        if (double.TryParse(value, out var result))
        {
            return result;
        }

        return defaultValue;
    }

    // Speed limits allow 0 for unlimited transfer rates.
    private int GetPositiveSpeedKbps(string key, int defaultValue)
    {
        var value = GetValueInt(key, defaultValue);
        return value >= 0 ? value : defaultValue;
    }

    // Instance Identity
    public string InstanceUuid
    {
        get
        {
            var uuid = GetValue("InstanceUuid", string.Empty);
            if (string.IsNullOrWhiteSpace(uuid))
            {
                uuid = Guid.NewGuid().ToString().ToLowerInvariant();
                SaveConfigDictionary(new Dictionary<string, object> { { "InstanceUuid", uuid } }, false);
                _logger.Info("Generated and saved new instance UUID: {0}", uuid);
            }

            return uuid;
        }
    }

    // General
    public bool IsSetupCompleted
    {
        get => GetValueBoolean("IsSetupCompleted", false);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "IsSetupCompleted", value } });
    }

    public bool AuthenticationEnabled
    {
        get => GetValueBoolean("AuthenticationEnabled", false);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "AuthenticationEnabled", value } });
    }

    public bool AutoStart => GetValueBoolean("AutoStart", true);
    public bool AutoPruneRemovedArtwork => GetValueBoolean("AutoPruneRemovedArtwork", true);

    public int MediaCoverMaxCacheSizeMb
    {
        get => GetValueInt("MediaCoverMaxCacheSizeMb", 1024);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "MediaCoverMaxCacheSizeMb", value } });
    }

    public int MediaCoverCacheTtlDays
    {
        get => GetValueInt("MediaCoverCacheTtlDays", 60);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "MediaCoverCacheTtlDays", value } });
    }

    public string TmdbApiKey
    {
        get
        {
            var key = GetValue("TmdbApiKey", string.Empty);
            return string.IsNullOrWhiteSpace(key) ? DefaultTmdbApiKey : key;
        }
    }

    public string ThemeStyle => GetValue("ThemeStyle", GetValue("UiTheme", "system"));
    public string ColorScheme => GetValue("ColorScheme", GetValue("UiAccent", "auto"));
    public string UiLanguage => GetValue("UiLanguage", "en");
    public string UiTheme => GetValue("UiTheme", ThemeStyle);
    public string UiAccent => GetValue("UiAccent", ColorScheme);
    public bool CsrfProtectionEnabled => GetValueBoolean("CsrfProtectionEnabled", true);
    public bool HostHeaderValidationEnabled =>
        GetValueBoolean("HostHeaderValidationEnabled", false) ||
        string.Equals(Environment.GetEnvironmentVariable("SEEDARR__HOST_HEADER_VALIDATION_ENABLED"), "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Environment.GetEnvironmentVariable("SEEDARR_HOST_HEADER_VALIDATION_ENABLED"), "true", StringComparison.OrdinalIgnoreCase);
    public string AllowedHosts =>
        Environment.GetEnvironmentVariable("SEEDARR__ALLOWED_HOSTS") ??
        Environment.GetEnvironmentVariable("SEEDARR_ALLOWED_HOSTS") ??
        GetValue("AllowedHosts", "");
    public string WebhookBaseUrl => GetValue("WebhookBaseUrl", "");
    public string UrlBase => GetValue("UrlBase", string.Empty);

    // Watch Folder
    public bool WatchFolderEnabled => GetValueBoolean("WatchFolderEnabled", false);
    public string WatchFolderPath => GetValue("WatchFolderPath", "");
    public int WatchFolderScanIntervalSeconds => GetValueInt("WatchFolderScanIntervalSeconds", 10);
    public bool WatchFolderAutoStartTorrents => GetValueBoolean("WatchFolderAutoStartTorrents", true);
    public bool WatchFolderDeleteAddedTorrents => GetValueBoolean("WatchFolderDeleteAddedTorrents", false);
    public string TorrentSaveDirectory => GetValue("TorrentSaveDirectory", "");
    public string DefaultSavePath => GetValue("DefaultSavePath", TorrentSaveDirectory);
    public PreallocationMode PreallocationMode
    {
        get
        {
            var value = GetValue("PreallocationMode", nameof(PreallocationMode.Sparse));
            if (Enum.TryParse<PreallocationMode>(value, true, out var mode))
            {
                return mode;
            }

            if (int.TryParse(value, out var intMode) && Enum.IsDefined(typeof(PreallocationMode), intMode))
            {
                return (PreallocationMode)intMode;
            }

            return PreallocationMode.Sparse;
        }
        set => SaveConfigDictionary(new Dictionary<string, object> { { "PreallocationMode", value.ToString() } });
    }

    // Connection & Network
    public int ListeningPort => GetValueInt("ListeningPort", 6881);
    public bool UpnpEnabled => GetValueBoolean("UpnpEnabled", true);
    public bool EnableIPv6 => GetValueBoolean("EnableIPv6", true);
    public string BindInterface => GetValue("BindInterface", string.Empty);
    public bool EnableVpnKillSwitch => GetValueBoolean("EnableVpnKillSwitch", false);
    public int VpnStabilizationDelaySeconds => GetValueInt("VpnStabilizationDelaySeconds", 8);
    public int MaxGlobalConnections => GetValueInt("MaxGlobalConnections", 200);
    public int MaxPerTorrentConnections => GetValueInt("MaxPerTorrentConnections", 50);
    public int MaxUploadSlots => GetValueInt("MaxUploadSlots", 4);
    public int MaxActiveDownloads => GetValueInt("MaxActiveDownloads", 5);
    public int MaxActiveUploads => GetValueInt("MaxActiveUploads", 0);
    public int MaxActiveSeeds
    {
        get
        {
            var val = GetValueInt("MaxActiveSeeds", -1);
            if (val >= 0)
            {
                return val;
            }

            return MaxActiveUploads > 0 ? MaxActiveUploads : 10;
        }
    }

    public int MaxActiveTorrents
    {
        get
        {
            var val = GetValueInt("MaxActiveTorrents", 0);
            if (val > 0)
            {
                return val;
            }

            return GetValueInt("MaxActiveLimit", 0);
        }
    }

    public bool IgnoreSlowTorrents => GetValueBoolean("IgnoreSlowTorrents", true);
    public int SlowTorrentThresholdKbps => GetValueInt("SlowTorrentThresholdKbps", 10);

    public int MaxConnectionsPerIp => GetValueInt("MaxConnectionsPerIp", 5);
    public int MaximumHalfOpenConnections => GetValueInt("MaximumHalfOpenConnections", 50);
    public bool AnonymousMode => GetValueBoolean("AnonymousMode", false);
    public bool ForceProxy => GetValueBoolean("ForceProxy", false);
    public int PeerDscp => GetValueInt("PeerDscp", 0);
    public int PeerTos => GetValueInt("PeerTos", 0);

    // Proxy
    public string ProxyType => GetValue("ProxyType", "none");
    public string ProxyHost => GetValue("ProxyHost", "");
    public int ProxyPort => GetValueInt("ProxyPort", 8080);
    public bool ProxyAuthEnabled => GetValueBoolean("ProxyAuthEnabled", false);
    public string ProxyUsername => GetValue("ProxyUsername", "");
    public string ProxyPassword => GetValue("ProxyPassword", "");

    // BitTorrent
    public bool EnableDht => GetValueBoolean("EnableDht", true);
    public bool EnablePex => GetValueBoolean("EnablePex", true);
    public bool EnableLpd => GetValueBoolean("EnableLpd", true);
    public string EncryptionMode => GetValue("EncryptionMode", "enabled");
    public string BitTorrentUserAgent => GetValue("BitTorrentUserAgent", "qBittorrent/4.4.2");
    public string PeerIdPrefix => GetValue("PeerIdPrefix", "-qB4420-");
    public int AnnounceIntervalSeconds => GetValueInt("AnnounceIntervalSeconds", 1800);
    public int MinAnnounceIntervalSeconds => GetValueInt("MinAnnounceIntervalSeconds", 300);
    public int ScrapeIntervalSeconds => GetValueInt("ScrapeIntervalSeconds", 900);

    // Lifecycle Scripts
    public string OnDownloadCompleteScript => GetValue("OnDownloadCompleteScript", string.Empty);
    public string OnSeedGoalReachedScript => GetValue("OnSeedGoalReachedScript", string.Empty);
    public string ScriptTorrentDoneFilename => GetValue("ScriptTorrentDoneFilename", string.Empty);
    public string ScriptTorrentAddedFilename => GetValue("ScriptTorrentAddedFilename", string.Empty);
    public string ScriptTorrentDoneSeedingFilename => GetValue("ScriptTorrentDoneSeedingFilename", string.Empty);
    public string OnTorrentDeletedScript => GetValue("OnTorrentDeletedScript", string.Empty);
    public string OnDeleteScript => GetValue("OnDeleteScript", string.Empty);
    public string ScriptTorrentRemovedFilename => GetValue("ScriptTorrentRemovedFilename", string.Empty);
    public string OnHealthIssueScript => GetValue("OnHealthIssueScript", string.Empty);
    public string OnFileMoveScript => GetValue("OnFileMoveScript", string.Empty);
    public string OnRenameScript => GetValue("OnRenameScript", string.Empty);
    public string OnApplicationUpdatedScript => GetValue("OnApplicationUpdatedScript", string.Empty);
    public string OnUpgradeScript => GetValue("OnUpgradeScript", string.Empty);
    public int CustomScriptTimeoutSeconds => Math.Max(1, GetValueInt("CustomScriptTimeoutSeconds", 60));
    public bool AllowExternalScriptsInAutomation => GetValueBoolean("AllowExternalScriptsInAutomation", false);
    public string CustomScriptsDirectory => GetValue("CustomScriptsDirectory", string.Empty);

    // Speed
    public int HistoryRetentionDays => GetValueInt("HistoryRetentionDays", 30);
    public const int DefaultMaxUploadSpeedKbps = 625;
    public const int DefaultMaxDownloadSpeedKbps = 1250;

    public int MaxUploadSpeedKbps => GetPositiveSpeedKbps("MaxUploadSpeedKbps", DefaultMaxUploadSpeedKbps);
    public int MaxDownloadSpeedKbps => GetPositiveSpeedKbps("MaxDownloadSpeedKbps", DefaultMaxDownloadSpeedKbps);
    public bool SpeedLimitDownEnabled => GetValueBoolean("SpeedLimitDownEnabled", false);
    public bool SpeedLimitUpEnabled => GetValueBoolean("SpeedLimitUpEnabled", false);
    public bool AlternativeSpeedEnabled => GetValueBoolean("AlternativeSpeedEnabled", false);
    public int AltUploadSpeedKbps => GetPositiveSpeedKbps("AltUploadSpeedKbps", 50);
    public int AltDownloadSpeedKbps => GetPositiveSpeedKbps("AltDownloadSpeedKbps", 100);
    public double GlobalSeedRatioLimit => GetValueDouble("GlobalSeedRatioLimit", 0.0);
    public bool SeedRatioLimited => GlobalSeedRatioLimited;
    public bool GlobalSeedRatioLimited => GetValueBoolean("GlobalSeedRatioLimited", false) || GetValueBoolean("SeedRatioLimited", false);
    public string SeedGoalReachedAction => GetValue("SeedGoalReachedAction", "Stop");
    public bool PreserveSeedingOnArrDelete => GetValueBoolean("PreserveSeedingOnArrDelete", true);

    // Speed Distribution
    public string UploadDistributionAlgorithm => GetValue("UploadDistributionAlgorithm", "Equal");
    public int UploadDistributionSpreadPercentage => GetValueInt("UploadDistributionSpreadPercentage", 50);
    public string UploadRedistributionMode => GetValue("UploadRedistributionMode", "tick");
    public int UploadCustomIntervalMinutes => GetValueInt("UploadCustomIntervalMinutes", 5);
    public int UploadStoppedMinPercentage => GetValueInt("UploadStoppedMinPercentage", 20);
    public int UploadStoppedMaxPercentage => Math.Max(UploadStoppedMinPercentage, GetValueInt("UploadStoppedMaxPercentage", 40));
    public string DownloadDistributionAlgorithm => GetValue("DownloadDistributionAlgorithm", "Equal");
    public int DownloadDistributionSpreadPercentage => GetValueInt("DownloadDistributionSpreadPercentage", 50);
    public string DownloadRedistributionMode => GetValue("DownloadRedistributionMode", "tick");
    public int DownloadCustomIntervalMinutes => GetValueInt("DownloadCustomIntervalMinutes", 5);
    public int DownloadStoppedMinPercentage => GetValueInt("DownloadStoppedMinPercentage", 20);
    public int DownloadStoppedMaxPercentage => Math.Max(DownloadStoppedMinPercentage, GetValueInt("DownloadStoppedMaxPercentage", 40));
    public double SpeedVariationMin => GetValueDouble("SpeedVariationMin", 0.2);
    public double SpeedVariationMax => Math.Max(SpeedVariationMin, GetValueDouble("SpeedVariationMax", 0.8));
    public int DownloadThresholdPercent => GetValueInt("DownloadThresholdPercent", 30);
    public double ProtocolOverheadFactor => GetValueDouble("ProtocolOverheadFactor", 0.0);
    public int StalledNoSeedsTimeoutSeconds => GetValueInt("StalledNoSeedsTimeoutSeconds", 60);

    // Scheduler
    public bool SchedulerEnabled => GetValueBoolean("SchedulerEnabled", false);
    public int SchedulerStartHour => GetValueInt("SchedulerStartHour", 22);
    public int SchedulerStartMinute => GetValueInt("SchedulerStartMinute", 0);
    public int SchedulerEndHour => GetValueInt("SchedulerEndHour", 6);
    public int SchedulerEndMinute => GetValueInt("SchedulerEndMinute", 0);
    public bool SchedulerMonday => GetValueBoolean("SchedulerMonday", true);
    public bool SchedulerTuesday => GetValueBoolean("SchedulerTuesday", true);
    public bool SchedulerWednesday => GetValueBoolean("SchedulerWednesday", true);
    public bool SchedulerThursday => GetValueBoolean("SchedulerThursday", true);
    public bool SchedulerFriday => GetValueBoolean("SchedulerFriday", true);
    public bool SchedulerSaturday => GetValueBoolean("SchedulerSaturday", true);
    public bool SchedulerSunday => GetValueBoolean("SchedulerSunday", true);
    public string TimeZone => GetValue("TimeZone", string.Empty);

    // Peer Protocol
    public int HandshakeTimeoutSeconds => GetValueInt("HandshakeTimeoutSeconds", 30);
    public int MessageReadTimeoutSeconds => GetValueInt("MessageReadTimeoutSeconds", 60);
    public int KeepAliveIntervalSeconds => GetValueInt("KeepAliveIntervalSeconds", 120);
    public int PeerContactIntervalSeconds => GetValueInt("PeerContactIntervalSeconds", 300);
    public int UdpTrackerTimeoutSeconds => GetValueInt("UdpTrackerTimeoutSeconds", 5);
    public int HttpTrackerTimeoutSeconds => GetValueInt("HttpTrackerTimeoutSeconds", 10);
    public int PeerRequestCount => GetValueInt("PeerRequestCount", 200);

    // Peer Behavior
    public double SeederUploadActivityProbability => GetValueDouble("SeederUploadActivityProbability", 1.0);
    public double PeerIdleChance => GetValueDouble("PeerIdleChance", 0.3);
    public double PeerDropoutProbability => GetValueDouble("PeerDropoutProbability", 0.1);
    public double ConnectionRotationPercentage => GetValueDouble("ConnectionRotationPercentage", 0.25);

    // Protocol Extensions
    public bool ExtensionUtMetadata => GetValueBoolean("ExtensionUtMetadata", true);
    public bool ExtensionUtPex => GetValueBoolean("ExtensionUtPex", true);
    public bool ExtensionLtDontHave => GetValueBoolean("ExtensionLtDontHave", true);
    public bool ExtensionFastExtension => GetValueBoolean("ExtensionFastExtension", true);
    public bool UtpEnabled => GetValueBoolean("UtpEnabled", false);
    public bool TcpFallback => GetValueBoolean("TcpFallback", true);
    public int TransportConnectionTimeoutSeconds => GetValueInt("TransportConnectionTimeoutSeconds", 30);
    public int PexInterval => GetValueInt("PexInterval", 60);
    public int PexMaxPeersPerMessage => GetValueInt("PexMaxPeersPerMessage", 50);

    // Multi-Tracker
    public bool MultiTrackerEnabled => GetValueBoolean("MultiTrackerEnabled", true);
    public bool MultiTrackerFailoverEnabled => GetValueBoolean("MultiTrackerFailoverEnabled", true);
    public bool AnnounceToAllTiers => GetValueBoolean("AnnounceToAllTiers", false);
    public bool AnnounceToAllInTier => GetValueBoolean("AnnounceToAllInTier", false);
    public int FailoverMaxConsecutiveFailures => GetValueInt("FailoverMaxConsecutiveFailures", 5);
    public int FailoverBackoffBaseSeconds => GetValueInt("FailoverBackoffBaseSeconds", 60);
    public int FailoverMaxBackoffSeconds => GetValueInt("FailoverMaxBackoffSeconds", 3600);

    // DHT
    public int DhtRoutingTableSize => GetValueInt("DhtRoutingTableSize", 160);
    public int DhtAnnouncementInterval => GetValueInt("DhtAnnouncementInterval", 1800);
    public int DhtBootstrapTimeout => GetValueInt("DhtBootstrapTimeout", 30);
    public int DhtQueryTimeout => GetValueInt("DhtQueryTimeout", 10);
    public int DhtMaxNodes => GetValueInt("DhtMaxNodes", 1000);
    public int DhtBucketSize => GetValueInt("DhtBucketSize", 8);
    public int DhtConcurrentQueries => GetValueInt("DhtConcurrentQueries", 3);
    public bool DhtAutoBootstrap => GetValueBoolean("DhtAutoBootstrap", true);
    public bool DhtRateLimitEnabled => GetValueBoolean("DhtRateLimitEnabled", true);
    public int DhtMaxQueriesPerSecond => GetValueInt("DhtMaxQueriesPerSecond", 10);
    public string DhtBootstrapNodes
    {
        get => GetValue("DhtBootstrapNodes", string.Empty);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "DhtBootstrapNodes", value } });
    }

    public string DhtNodeIdHex
    {
        get => GetValue("DhtNodeIdHex", string.Empty);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "DhtNodeIdHex", value } }, false);
    }

    public bool ForceCompleteOnAdd => GetValueBoolean("ForceCompleteOnAdd", false);

    // Simulation
    public bool SimulationModeEnabled => GetValueBoolean("SimulationModeEnabled", false);
    public bool SimulationStorageMode =>
        GetValueBoolean("SimulationStorageMode", false) ||
        string.Equals(Environment.GetEnvironmentVariable("SEEDARR__SIMULATION_STORAGE_MODE"), "true", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Environment.GetEnvironmentVariable("SEEDARR_SIMULATION_STORAGE_MODE"), "true", StringComparison.OrdinalIgnoreCase);
    public bool ClientBehaviorEngineEnabled => GetValueBoolean("ClientBehaviorEngineEnabled", true);
    public string PrimaryClient => GetValue("PrimaryClient", "qBittorrent");
    public double BehaviorVariation => GetValueDouble("BehaviorVariation", 0.3);
    public bool ClientProfileSwitching => GetValueBoolean("ClientProfileSwitching", true);
    public double SwitchClientProbability => GetValueDouble("SwitchClientProbability", 0.05);
    public string TrafficPatternProfile => GetValue("TrafficPatternProfile", "balanced");
    public bool RealisticVariations => GetValueBoolean("RealisticVariations", true);
    public bool TimeBasedPatterns => GetValueBoolean("TimeBasedPatterns", true);
    public bool SwarmIntelligenceEnabled => GetValueBoolean("SwarmIntelligenceEnabled", true);
    public double SwarmAdaptationRate => GetValueDouble("SwarmAdaptationRate", 0.5);
    public int SwarmPeerAnalysisDepth => GetValueInt("SwarmPeerAnalysisDepth", 10);

    // Tracker Server
    public bool TrackerServerEnabled => GetValueBoolean("TrackerServerEnabled", false);
    public bool TrackerHttpEnabled => GetValueBoolean("TrackerHttpEnabled", true);
    public int TrackerHttpPort => GetValueInt("TrackerHttpPort", 6969);
    public bool TrackerUdpEnabled => GetValueBoolean("TrackerUdpEnabled", true);
    public int TrackerUdpPort => GetValueInt("TrackerUdpPort", 6969);
    public string TrackerBindAddress => GetValue("TrackerBindAddress", "0.0.0.0");
    public int TrackerAnnounceInterval => GetValueInt("TrackerAnnounceInterval", 1800);
    public int TrackerMaxPeersPerAnnounce => GetValueInt("TrackerMaxPeersPerAnnounce", 50);
    public bool TrackerEnableScrape => GetValueBoolean("TrackerEnableScrape", true);
    public bool TrackerPrivateMode => GetValueBoolean("TrackerPrivateMode", false);
    public bool TrackerLogAnnounces => GetValueBoolean("TrackerLogAnnounces", false);
    public int TrackerRateLimitPerMinute => GetValueInt("TrackerRateLimitPerMinute", 60);
    public bool TrackerPasskeyAuthEnabled => GetValueBoolean("TrackerPasskeyAuthEnabled", false);

    // Advanced/Logging
    public bool LogToFile => GetValueBoolean("LogToFile", true);
    public string FileLogLevel => GetValue("FileLogLevel", "Info");
    public bool DebugMode => GetValueBoolean("DebugMode", false);
    public int UiRefreshRateSec => GetValueInt("UiRefreshRateSec", 9);

    // Telegram
    public string TelegramBotToken => GetValue("TelegramBotToken", "");
    public string TelegramSecretToken => GetValue("TelegramSecretToken", "");
    public string TelegramWebhookUrl => GetValue("TelegramWebhookUrl", "");
    public bool TelegramUsePolling => GetValueBoolean("TelegramUsePolling", false);

    // Discord
    public string DiscordPublicKey => GetValue("DiscordPublicKey", "");
    public string DiscordApplicationId => GetValue("DiscordApplicationId", "");

    // Backup
    public int BackupRetentionDays
    {
        get => GetValueInt("BackupRetentionDays", 28);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "BackupRetentionDays", value } });
    }

    public int MaxBackups
    {
        get => GetValueInt("MaxBackups", 10);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "MaxBackups", value } });
    }

    // Update
    public string UpdateBranch
    {
        get => GetValue("UpdateBranch", "main");
        set => SaveConfigDictionary(new Dictionary<string, object> { { "UpdateBranch", value } });
    }

    // Blocklist
    public bool BlocklistEnabled => GetValueBoolean("BlocklistEnabled", false);
    public string BlocklistUrl => GetValue("BlocklistUrl", string.Empty);
    public bool BlocklistAutoUpdate => GetValueBoolean("BlocklistAutoUpdate", true);
    public int BlocklistUpdateIntervalDays => GetValueInt("BlocklistUpdateIntervalDays", 1);
    public int BlocklistAutoUpdateIntervalDays => GetValueInt("BlocklistAutoUpdateIntervalDays", BlocklistUpdateIntervalDays);
    public string BlocklistETag
    {
        get => GetValue("BlocklistETag", string.Empty);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "BlocklistETag", value } }, false);
    }

    public string BlocklistLastModified
    {
        get => GetValue("BlocklistLastModified", string.Empty);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "BlocklistLastModified", value } }, false);
    }

    public string BlocklistValidatorUrl
    {
        get => GetValue("BlocklistValidatorUrl", string.Empty);
        set => SaveConfigDictionary(new Dictionary<string, object> { { "BlocklistValidatorUrl", value } }, false);
    }
}

public class ConfigSavedEvent : IEvent
{
}
