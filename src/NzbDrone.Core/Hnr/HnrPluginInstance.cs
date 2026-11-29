using System;
using NzbDrone.Core.Datastore;

namespace NzbDrone.Core.Hnr;

public class HnrPluginInstance : ModelBase
{
    public string PluginId { get; set; }

    public bool Enabled { get; set; }

    public string Cookie { get; set; }

    public string Username { get; set; }

    public string Password { get; set; }

    public int? LinkedIndexerId { get; set; }

    public int PollIntervalMinutes { get; set; } = 45;

    public bool AutoAddTorrent { get; set; } = true;

    public bool AutoDownloadPayload { get; set; }

    public long SizeCapBytes { get; set; } = 20L * 1024 * 1024 * 1024;

    public string ExtraSettingsJson { get; set; }

    public DateTime? LastScrapedAt { get; set; }

    public string LastHealth { get; set; }

    public string LastError { get; set; }

    public int? LastHttpStatus { get; set; }

    public int LastRowCount { get; set; }

    public bool IncludeHtmlInDebug { get; set; }
}
