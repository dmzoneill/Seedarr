using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Core.Authentication;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.MediaEnrichment;
using NzbDrone.Core.Torrents;
using Seedarr.Http;

namespace Seedarr.Api.V1.Hnr;

[V1ApiController("hnr")]
public class HnrPluginController : ControllerBase
{
    private readonly IHnrPluginRegistry _registry;
    private readonly IHnrPluginInstanceRepository _instances;
    private readonly IHnrCoordinator _coordinator;
    private readonly IHnrFaviconService _favicons;
    private readonly ITorrentService _torrents;
    private readonly IMediaEnrichmentService _media;
    private readonly IConfigService _config;
    private readonly IHnrPolicyGate _hnrPolicyGate;
    private readonly IHnrBrowserRelayService _browserRelay;
    private readonly ITrackerEntryService _trackerEntries;

    public HnrPluginController(
        IHnrPluginRegistry registry,
        IHnrPluginInstanceRepository instances,
        IHnrCoordinator coordinator,
        IHnrFaviconService favicons = null,
        ITorrentService torrents = null,
        ITrackerEntryService trackerEntries = null,
        IMediaEnrichmentService media = null,
        IConfigService config = null,
        IHnrPolicyGate hnrPolicyGate = null,
        IHnrBrowserRelayService browserRelay = null)
    {
        _registry = registry;
        _instances = instances;
        _coordinator = coordinator;
        _favicons = favicons;
        _torrents = torrents;
        _trackerEntries = trackerEntries;
        _media = media;
        _config = config;
        _hnrPolicyGate = hnrPolicyGate;
        _browserRelay = browserRelay;
    }

    [HttpGet("plugins")]
    [Authorize(Policy = Policies.Reader)]
    public ActionResult<List<HnrPluginCatalogResource>> GetAll()
    {
        var stored = _instances.All().ToDictionary(i => i.PluginId, StringComparer.OrdinalIgnoreCase);
        var queue = _coordinator.GetQueue() ?? new List<HnrObligation>();
        var resources = _registry.GetAll().Select(plugin =>
        {
            stored.TryGetValue(plugin.Id, out var instance);
            return ToCatalog(plugin, instance, queue);
        }).ToList();
        return Ok(resources);
    }

    [HttpGet("plugins/{id}/favicon")]
    [AllowAnonymous]
    public IActionResult Favicon(string id)
    {
        if (_registry.Get(id) == null)
        {
            return NotFound();
        }

        var result = _favicons?.GetOrFetch(id);
        if (result?.Bytes == null || result.Bytes.Length == 0)
        {
            return NotFound();
        }

        if (Response != null)
        {
            Response.Headers["Cache-Control"] = "public, max-age=86400";
            Response.Headers["X-Content-Type-Options"] = "nosniff";
        }

        return File(result.Bytes, result.ContentType ?? "image/x-icon");
    }

    [HttpGet("plugins/{id}")]
    [Authorize(Policy = Policies.Reader)]
    public ActionResult<HnrPluginDetailResource> Get(string id)
    {
        var plugin = _registry.Get(id);
        if (plugin == null)
        {
            return NotFound();
        }

        var instance = _instances.GetByPluginId(plugin.Id);
        return Ok(ToDetail(plugin, instance, _coordinator.GetLastPoll(plugin.Id)));
    }

    [HttpPut("plugins/{id}")]
    [Authorize(Policy = Policies.AdminOnly)]
    public ActionResult<HnrPluginDetailResource> Save(string id, [FromBody] HnrPluginSettingsResource body)
    {
        var plugin = _registry.Get(id);
        if (plugin == null)
        {
            return NotFound();
        }

        if (body == null)
        {
            return BadRequest("Request body cannot be null");
        }

        var instance = _instances.GetByPluginId(plugin.Id) ?? new HnrPluginInstance { PluginId = plugin.Id };
        instance.Enabled = body.Enabled;
        instance.Username = body.Username;
        instance.LinkedIndexerId = body.LinkedIndexerId;
        instance.PollIntervalMinutes = body.PollIntervalMinutes > 0 ? body.PollIntervalMinutes : 45;
        instance.AutoAddTorrent = body.AutoAddTorrent;
        instance.AutoDownloadPayload = body.AutoDownloadPayload;
        instance.SizeCapBytes = body.SizeCapBytes > 0 ? body.SizeCapBytes : instance.SizeCapBytes;
        instance.IncludeHtmlInDebug = body.IncludeHtmlInDebug;
        instance.ExtraSettingsJson = HnrExtraSettings.Serialize(body.Extra ?? new Dictionary<string, string>());

        if (!HnrSecretMasker.IsMasked(body.Cookie))
        {
            instance.Cookie = string.IsNullOrWhiteSpace(body.Cookie) ? instance.Cookie : body.Cookie;
            if (body.Cookie == string.Empty)
            {
                instance.Cookie = null;
            }
        }

        if (!HnrSecretMasker.IsMasked(body.Password))
        {
            instance.Password = string.IsNullOrWhiteSpace(body.Password) ? instance.Password : body.Password;
            if (body.Password == string.Empty)
            {
                instance.Password = null;
            }
        }

        if (instance.Id == 0)
        {
            instance = _instances.Insert(instance);
        }
        else
        {
            instance = _instances.Update(instance);
        }

        HnrPollResult poll = null;
        if (CanScrape(instance))
        {
            try
            {
                poll = _coordinator.Refresh(plugin.Id);
            }
            catch (Exception)
            {
                poll = _coordinator.GetLastPoll(plugin.Id);
            }

            instance = _instances.GetByPluginId(plugin.Id) ?? instance;
        }

        return Ok(ToDetail(plugin, instance, poll ?? _coordinator.GetLastPoll(plugin.Id)));
    }

    private static bool CanScrape(HnrPluginInstance instance)
    {
        if (instance == null || !instance.Enabled)
        {
            return false;
        }

        return !string.IsNullOrWhiteSpace(instance.Cookie) ||
            (!string.IsNullOrWhiteSpace(instance.Username) && !string.IsNullOrWhiteSpace(instance.Password));
    }

    [HttpPost("plugins/{id}/test")]
    [Authorize(Policy = Policies.AdminOnly)]
    public ActionResult<HnrPollResponse> Test(string id)
    {
        if (_registry.Get(id) == null)
        {
            return NotFound();
        }

        return Ok(ToPoll(_coordinator.Test(id)));
    }

    [HttpPost("plugins/{id}/refresh")]
    [Authorize(Policy = Policies.AdminOnly)]
    public ActionResult<HnrPollResponse> Refresh(string id)
    {
        if (_registry.Get(id) == null)
        {
            return NotFound();
        }

        return Ok(ToPoll(_coordinator.Refresh(id)));
    }

    [HttpGet("plugins/{id}/debug")]
    [Authorize(Policy = Policies.AdminOnly)]
    public ActionResult<HnrDebugTrace> Debug(string id)
    {
        if (_registry.Get(id) == null)
        {
            return NotFound();
        }

        return Ok(_coordinator.GetLastTrace(id) ?? new HnrDebugTrace());
    }

    [HttpPost("relay/pair")]
    [Authorize(Policy = Policies.AdminOnly)]
    public ActionResult<HnrBrowserRelayPairResource> CreateBrowserRelayPair([FromBody] HnrBrowserRelayPairRequest request)
    {
        if (_browserRelay == null)
        {
            return StatusCode(503, "Browser relay is unavailable.");
        }

        if (request == null || string.IsNullOrWhiteSpace(request.PluginId))
        {
            return BadRequest("PluginId is required.");
        }

        var pair = _browserRelay.CreatePair(request.PluginId, request.AllowApply);
        if (pair == null)
        {
            return NotFound();
        }

        return Ok(new HnrBrowserRelayPairResource
        {
            PairingCode = pair.PairingCode,
            ExpiresAt = pair.ExpiresAt,
            PluginId = pair.PluginId,
            AllowApply = pair.AllowApply
        });
    }

    [HttpPost("relay/claim")]
    [AllowAnonymous]
    public ActionResult<HnrBrowserRelayCapabilityResource> ClaimBrowserRelay([FromBody] HnrBrowserRelayClaimRequest request)
    {
        if (_browserRelay == null)
        {
            return StatusCode(503, "Browser relay is unavailable.");
        }

        if (request == null || string.IsNullOrWhiteSpace(request.ClientId))
        {
            return BadRequest("ClientId is required.");
        }

        if (!_browserRelay.TryClaimOpen(request.ClientId, request.Hosts, out var capability))
        {
            return Unauthorized("No relay plugin is available for the requested hosts.");
        }

        return Ok(new HnrBrowserRelayCapabilityResource
        {
            Token = capability.Token,
            ExpiresAt = capability.ExpiresAt,
            PluginId = capability.PluginId,
            AllowApply = capability.AllowApply,
            Hosts = capability.Hosts
        });
    }

    [HttpPost("relay/import")]
    [AllowAnonymous]
    public ActionResult<HnrPollResponse> ImportBrowserPage([FromBody] HnrBrowserRelayImportResource request)
    {
        if (_browserRelay == null)
        {
            return StatusCode(503, "Browser relay is unavailable.");
        }

        if (request == null || string.IsNullOrWhiteSpace(request.PluginId) ||
            string.IsNullOrWhiteSpace(request.PageUrl) ||
            (request.Snapshot == null && string.IsNullOrWhiteSpace(request.Html)))
        {
            return BadRequest("PluginId, PageUrl, and Html are required.");
        }

        if (request.Snapshot == null && request.Html.Length > 4 * 1024 * 1024)
        {
            return BadRequest("Rendered page exceeds the 4 MiB relay limit.");
        }

        if (!Uri.TryCreate(request.PageUrl, UriKind.Absolute, out var pageUri))
        {
            return BadRequest("PageUrl must be an absolute HTTPS URL.");
        }

        var token = Request.Headers["X-Seedarr-Relay-Token"].FirstOrDefault();
        var clientId = Request.Headers["X-Seedarr-Relay-Client"].FirstOrDefault();
        if (!_browserRelay.TryValidate(token, clientId, request.PluginId, pageUri, request.Apply, out var validationError))
        {
            return Unauthorized(validationError);
        }

        if (request.Snapshot != null)
        {
            return Ok(ToPoll(_coordinator.Import(request.PluginId, request.Snapshot, request.Apply)));
        }

        return Ok(ToPoll(string.IsNullOrWhiteSpace(request.PageType)
            ? _coordinator.Import(request.PluginId, request.Html, request.Apply)
            : _coordinator.Import(request.PluginId, request.PageType, request.Html, request.Apply)));
    }

    [HttpGet("queue")]
    [Authorize(Policy = Policies.Reader)]
    public ActionResult<List<HnrQueueItemResource>> Queue()
    {
        var items = (_coordinator.GetQueue() ?? new List<HnrObligation>())
            .Select(ToQueueItem)
            .ToList();
        return Ok(items);
    }

    [HttpGet("queue/active")]
    [Authorize(Policy = Policies.Reader)]
    public ActionResult<List<HnrActiveQueueItemResource>> ActiveQueue()
    {
        var obligations = _coordinator.GetQueue() ?? new List<HnrObligation>();
        var torrents = _torrents?.GetAll() ?? new List<Torrent>();
        var torrentsById = torrents
            .GroupBy(t => t.Id)
            .ToDictionary(group => group.Key, group => group.First());
        var items = new List<HnrActiveQueueItemResource>();
        foreach (var plugin in _registry.GetAll())
        {
            var poll = _coordinator.GetLastPoll(plugin.Id);
            if (poll?.Cleanup?.Success != true || poll.Cleanup.Rows == null)
            {
                continue;
            }

            var pluginObligations = obligations
                .Where(o => string.Equals(o.PluginId, plugin.Id, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var nameMatchAccepted = bool.TryParse(
                HnrExtraSettings.Get(_instances.GetByPluginId(plugin.Id), "matchByName"),
                out var configuredNameMatch) && configuredNameMatch;
            foreach (var row in poll.Cleanup.Rows)
            {
                if (row == null || string.IsNullOrWhiteSpace(row.ExternalId))
                {
                    continue;
                }

                if (_coordinator.IsIgnored(plugin.Id, row.ExternalId))
                {
                    continue;
                }

                var candidate = poll.CleanupCandidates?.FirstOrDefault(c =>
                    string.Equals(c?.Row?.ExternalId, row.ExternalId, StringComparison.OrdinalIgnoreCase));
                var obligation = pluginObligations.FirstOrDefault(o =>
                    string.Equals(o.ExternalId, row.ExternalId, StringComparison.OrdinalIgnoreCase));
                var parsed = poll.Rows?.FirstOrDefault(p => MatchesActiveRow(row, p?.Row));
                var activeMatch = MatchActiveRow(plugin.Id, row, torrents, pluginObligations);
                items.Add(ToActiveQueueItem(plugin, poll, row, candidate, obligation, parsed, activeMatch, nameMatchAccepted, torrentsById));
            }
        }

        return Ok(items);
    }

    [HttpPost("queue/remove-completed")]
    [Authorize(Policy = Policies.Operator)]
    public ActionResult<HnrCompletedRemovalResponse> RemoveCompleted([FromBody] HnrCompletedRemovalResource resource)
    {
        if (resource == null || string.IsNullOrWhiteSpace(resource.PluginId))
        {
            return BadRequest(new { message = "PluginId is required." });
        }

        if (_registry.Get(resource.PluginId) == null)
        {
            return NotFound();
        }

        var result = _coordinator.RemoveCompleted(resource.PluginId, resource.ExternalIds ?? new List<string>());
        return Ok(new HnrCompletedRemovalResponse
        {
            SuccessCount = result.SuccessCount,
            FailedCount = result.FailedCount,
            Errors = result.Errors,
            FailedItems = result.FailedItems
        });
    }

    private HnrPluginCatalogResource ToCatalog(IHnrPlugin plugin, HnrPluginInstance instance, IReadOnlyList<HnrObligation> queue = null)
    {
        var cookiePresent = !string.IsNullOrWhiteSpace(instance?.Cookie);
        var pluginQueue = (queue ?? _coordinator.GetQueue() ?? new List<HnrObligation>())
            .Where(o => string.Equals(o.PluginId, plugin.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var poll = _coordinator.GetLastPoll(plugin.Id);
        var trackerTorrentCount = CountTrackerTorrents(plugin);
        var urlBase = _config?.UrlBase;
        return new HnrPluginCatalogResource
        {
            Id = plugin.Id,
            DisplayName = plugin.DisplayName,
            Hosts = plugin.Hosts,
            DefaultHnrUrl = plugin.DefaultHnrUrl,
            Enabled = instance?.Enabled ?? false,
            LastHealth = instance?.LastHealth,
            LastScrapedAt = instance?.LastScrapedAt,
            LastRowCount = instance?.LastRowCount ?? 0,
            LastError = instance?.LastError,
            CookiePresent = cookiePresent,
            HasPassword = !string.IsNullOrWhiteSpace(instance?.Password),
            SiteUrl = HnrSiteUrl.Resolve(plugin),
            FaviconUrl = HnrSiteUrl.FaviconApiPath(plugin.Id, urlBase),
            PollIntervalMinutes = instance?.PollIntervalMinutes ?? 45,
            Stats = new HnrPluginStatsResource
            {
                LastRowCount = instance?.LastRowCount ?? 0,
                TrackerTorrentCount = trackerTorrentCount,
                ObligatedCount = pluginQueue.Count(o => o.TorrentId.HasValue && o.IsLocked),
                MissingCount = pluginQueue.Count(o => o.StateEnum == HnrObligationState.Missing),
                FilesMissingCount = pluginQueue.Count(o => o.StateEnum == HnrObligationState.FilesMissing),
                NeedsReviewCount = pluginQueue.Count(o => o.StateEnum == HnrObligationState.NeedsReview),
                CleanupPendingCount = pluginQueue.Count(o => o.StateEnum == HnrObligationState.CleanupPending),
                QueueCount = trackerTorrentCount,
                LastScrapedAt = instance?.LastScrapedAt,
                LastHealth = instance?.LastHealth,
                LastError = instance?.LastError,
                LastHttpStatus = instance?.LastHttpStatus ?? poll?.Trace?.Http?.LastOrDefault()?.Status,
                LastDurationMs = poll?.Trace?.DurationMs,
                PollIntervalMinutes = instance?.PollIntervalMinutes ?? 45,
                AutoAddTorrent = instance?.AutoAddTorrent ?? true,
                AutoDownloadPayload = instance?.AutoDownloadPayload ?? false,
                CookiePresent = cookiePresent,
                ClearanceMode = plugin.DefaultClearanceRule?.Mode.ToString(),
                RequiredSeedSeconds = plugin.DefaultClearanceRule?.RequiredSeedSeconds,
                RequiredRatio = plugin.DefaultClearanceRule?.RequiredRatio
            }
        };
    }

    private int CountTrackerTorrents(IHnrPlugin plugin)
    {
        if (plugin == null || _torrents == null)
        {
            return 0;
        }

        var torrents = _torrents.GetAll() ?? new List<Torrent>();
        if (torrents.Count == 0)
        {
            return 0;
        }

        var trackerTorrentIds = (_trackerEntries?.All() ?? new List<TrackerEntry>())
            .Where(entry => entry != null && plugin.MatchesHost(entry.Url))
            .Select(entry => entry.TorrentId)
            .ToHashSet();

        return torrents.Count(torrent =>
            plugin.MatchesHost(torrent.TrackerUrl) || trackerTorrentIds.Contains(torrent.Id));
    }

    private HnrQueueItemResource ToQueueItem(HnrObligation obligation)
    {
        Torrent torrent = null;
        if (obligation.TorrentId.HasValue)
        {
            try
            {
                torrent = _torrents?.Get(obligation.TorrentId.Value);
            }
            catch
            {
                torrent = null;
            }
        }

        var media = obligation.TorrentId.HasValue ? _media?.GetMetadata(obligation.TorrentId.Value) : null;
        var mapped = media == null ? null : Seedarr.Api.V1.MediaCover.MediaMetadataResourceMapper.ToResource(media, _config?.UrlBase);
        if (mapped != null &&
            !TorrentMediaTitle.Matches(torrent?.Name ?? obligation.Name, mapped.Title))
        {
            mapped = null;
        }
        var required = obligation.RequiredSeedSeconds;
        var remaining = obligation.RemainingSeedSeconds;
        double? seedProgress = required > 0
            ? Math.Max(0, Math.Min(1, (required - remaining) / (double)required))
            : null;

        return new HnrQueueItemResource
        {
            Id = obligation.Id,
            PluginId = obligation.PluginId,
            Name = obligation.Name,
            TorrentId = obligation.TorrentId,
            State = obligation.StateEnum.ToString(),
            RemainingSeedSeconds = remaining,
            RemainingLabel = HnrDurationParser.FormatRemaining(remaining),
            RequiredSeedSeconds = required,
            Ratio = torrent?.Ratio ?? obligation.Ratio,
            LastActionAt = obligation.LastActionAt,
            LastSyncedAt = obligation.LastSyncedAt,
            PluginDisplayName = _coordinator.GetPluginDisplayName(obligation.PluginId) ?? obligation.PluginId,
            PluginFaviconUrl = HnrSiteUrl.FaviconApiPath(obligation.PluginId, _config?.UrlBase),
            TrackerHost = obligation.TrackerHost,
            ExternalId = obligation.ExternalId,
            InfoHash = torrent?.InfoHash ?? obligation.InfoHash,
            TorrentStatus = torrent?.Status.ToString(),
            Category = torrent?.Category ?? torrent?.Label,
            SizeBytes = torrent?.TotalSize > 0 ? torrent.TotalSize : obligation.SizeBytes,
            Uploaded = torrent?.Uploaded,
            Downloaded = torrent?.Downloaded,
            TorrentRatio = torrent?.Ratio,
            SeedingTime = torrent?.SeedingTime,
            Progress = seedProgress,
            PosterUrl = mapped?.PosterUrl,
            FanartUrl = mapped?.BackdropUrl,
            MediaTitle = TorrentMediaTitle.DisplayTitle(torrent?.Name ?? obligation.Name, mapped?.Title),
            Year = mapped?.Year > 0 ? mapped.Year : null,
            Overview = mapped?.Overview,
            Rating = mapped?.Rating > 0 ? mapped.Rating : null,
            Genres = mapped?.Genres,
            Source = mapped?.ArrType
        };
    }

    private HnrActiveQueueItemResource ToActiveQueueItem(
        IHnrPlugin plugin,
        HnrPollResult poll,
        HnrCleanupRow row,
        HnrCleanupCandidateResource candidate,
        HnrObligation obligation,
        HnrParsedRowResource parsed,
        HnrMatchResult activeMatch,
        bool nameMatchAccepted,
        IReadOnlyDictionary<int, Torrent> torrentsById)
    {
        var persistedTorrentId = candidate?.TorrentId ?? obligation?.TorrentId;
        var torrentId = persistedTorrentId ?? parsed?.TorrentId ?? activeMatch?.Torrent?.Id;
        Torrent torrent = null;
        if (torrentId.HasValue)
        {
            if (torrentsById != null)
            {
                torrentsById.TryGetValue(torrentId.Value, out torrent);
            }
        }

        var localTorrentMissing = torrentId.HasValue && torrent == null;
        if (localTorrentMissing)
        {
            // The poll can outlive a local torrent that was removed by another
            // workflow. Do not expose its persisted ID as a deletion target.
            torrentId = null;
        }

        var media = torrentId.HasValue ? _media?.GetMetadata(torrentId.Value) : null;
        var mapped = media == null ? null : Seedarr.Api.V1.MediaCover.MediaMetadataResourceMapper.ToResource(media, _config?.UrlBase);
        if (mapped != null && !TorrentMediaTitle.Matches(torrent?.Name ?? row.Name, mapped.Title))
        {
            mapped = null;
        }

        var requirementLabel = string.IsNullOrWhiteSpace(row.RequirementLabel)
            ? (row.RequirementMet ? "Requirement met" : "Unknown")
            : row.RequirementLabel;
        var localState = candidate?.SeedarrState;
        if (string.IsNullOrWhiteSpace(localState) && obligation != null)
        {
            localState = obligation.StateEnum.ToString();
        }

        if (string.IsNullOrWhiteSpace(localState) && parsed != null)
        {
            localState = parsed.SeedarrState;
        }

        if (string.IsNullOrWhiteSpace(localState) && activeMatch?.Torrent != null)
        {
            localState = activeMatch.Kind == HnrMatchKind.Name && !nameMatchAccepted
                ? "needs review"
                : activeMatch.Torrent.Status is TorrentStatus.Paused or TorrentStatus.Stopped
                    ? "paused"
                : "seeding";
        }

        if (localTorrentMissing)
        {
            localState = "missing";
        }

        var policyAllowsDelete = torrent != null && (_hnrPolicyGate?.CanDelete(torrent.Id) ?? true);
        var cleanupEligible = candidate?.Eligible == true && torrent != null && policyAllowsDelete;
        var safetyEligible = candidate?.SafetyEligible == true && torrent != null && policyAllowsDelete;
        var blockedReason = candidate?.BlockedReason;
        if (localTorrentMissing)
        {
            blockedReason = "The local torrent is no longer present";
        }
        else if (torrent != null && !policyAllowsDelete)
        {
            blockedReason = "The local torrent is still locked by an HnR obligation";
        }

        return new HnrActiveQueueItemResource
        {
            Id = obligation?.Id ?? 0,
            QueueKey = $"{plugin.Id}:{row.ExternalId}",
            IsActive = true,
            PluginId = plugin.Id,
            Name = row.Name,
            TorrentId = torrentId,
            State = row.RequirementMet ? "RequirementMet" : "RequirementRemaining",
            RemainingLabel = requirementLabel,
            CurrentSeedSeconds = row.CurrentSeedSeconds,
            RequiredSeedSeconds = row.RequiredSeedSeconds ?? plugin.DefaultClearanceRule?.RequiredSeedSeconds ?? 0,
            RemainingSeedSeconds = row.RemainingSeedSeconds ?? 0,
            Ratio = row.RatioCurrent ?? torrent?.Ratio,
            RatioCurrent = row.RatioCurrent ?? torrent?.Ratio,
            RatioTarget = row.RatioTarget ?? plugin.DefaultClearanceRule?.RequiredRatio,
            LastActionAt = obligation?.LastActionAt,
            LastSyncedAt = poll.Trace?.FinishedAt ?? DateTime.UtcNow,
            PluginDisplayName = plugin.DisplayName,
            PluginFaviconUrl = HnrSiteUrl.FaviconApiPath(plugin.Id, _config?.UrlBase),
            TrackerHost = plugin.Hosts is { Count: > 0 } ? plugin.Hosts[0] : null,
            ExternalId = row.ExternalId,
            InfoHash = torrent?.InfoHash ?? row.InfoHash ?? obligation?.InfoHash,
            TorrentStatus = torrent?.Status.ToString(),
            Category = torrent?.Category ?? torrent?.Label,
            SizeBytes = torrent?.TotalSize,
            Uploaded = torrent?.Uploaded,
            Downloaded = torrent?.Downloaded,
            TorrentRatio = row.RatioCurrent ?? torrent?.Ratio,
            SeedingTime = torrent?.SeedingTime,
            Progress = null,
            PosterUrl = mapped?.PosterUrl,
            FanartUrl = mapped?.BackdropUrl,
            MediaTitle = TorrentMediaTitle.DisplayTitle(torrent?.Name ?? row.Name, mapped?.Title),
            Year = mapped?.Year > 0 ? mapped.Year : null,
            Overview = mapped?.Overview,
            Rating = mapped?.Rating > 0 ? mapped.Rating : null,
            Genres = mapped?.Genres,
            Source = mapped?.ArrType,
            TrackerStatus = row.Status,
            RequirementLabel = requirementLabel,
            RequirementMet = row.RequirementMet,
            LocalState = localState ?? "Unmatched",
            MatchReason = candidate?.MatchReason ?? parsed?.MatchReason ?? activeMatch?.Reason,
            SnapshotAt = candidate?.SnapshotAt,
            SnapshotComplete = candidate?.SnapshotComplete == true,
            ParserWarnings = candidate?.ParserWarnings ?? new List<string>(),
            SafetyEligible = safetyEligible,
            CleanupEligible = cleanupEligible,
            BlockedReason = blockedReason
        };
    }

    private static bool MatchesActiveRow(HnrCleanupRow cleanupRow, HnrRow hnrRow)
    {
        if (cleanupRow == null || hnrRow == null)
        {
            return false;
        }

        return (!string.IsNullOrWhiteSpace(cleanupRow.ExternalId) &&
                string.Equals(cleanupRow.ExternalId, hnrRow.ExternalId, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(cleanupRow.InfoHash) &&
                string.Equals(cleanupRow.InfoHash, hnrRow.InfoHash, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(cleanupRow.Name) &&
                string.Equals(HnrMatcher.NormalizeName(cleanupRow.Name), HnrMatcher.NormalizeName(hnrRow.Name), StringComparison.OrdinalIgnoreCase));
    }

    private static HnrMatchResult MatchActiveRow(
        string pluginId,
        HnrCleanupRow row,
        IReadOnlyList<Torrent> torrents,
        IReadOnlyList<HnrObligation> obligations)
    {
        return new HnrMatcher().Match(new HnrRow
        {
            ExternalId = row?.ExternalId,
            Name = row?.Name,
            InfoHash = row?.InfoHash
        }, pluginId, torrents, obligations);
    }

    private HnrPluginDetailResource ToDetail(IHnrPlugin plugin, HnrPluginInstance instance, HnrPollResult poll = null)
    {
        var catalog = ToCatalog(plugin, instance);
        return new HnrPluginDetailResource
        {
            Id = catalog.Id,
            DisplayName = catalog.DisplayName,
            Hosts = catalog.Hosts,
            DefaultHnrUrl = catalog.DefaultHnrUrl,
            Enabled = catalog.Enabled,
            LastHealth = catalog.LastHealth,
            LastScrapedAt = catalog.LastScrapedAt,
            LastRowCount = catalog.LastRowCount,
            LastError = catalog.LastError,
            CookiePresent = catalog.CookiePresent,
            HasPassword = catalog.HasPassword,
            SiteUrl = catalog.SiteUrl,
            FaviconUrl = catalog.FaviconUrl,
            PollIntervalMinutes = catalog.PollIntervalMinutes,
            Stats = catalog.Stats,
            ExtraSettingsSchema = plugin.ExtraSettingsSchema,
            ListColumns = plugin.ListColumns,
            ClearanceMode = plugin.DefaultClearanceRule?.Mode.ToString(),
            RequiredSeedSeconds = plugin.DefaultClearanceRule?.RequiredSeedSeconds,
            RequiredRatio = plugin.DefaultClearanceRule?.RequiredRatio,
            Settings = new HnrPluginSettingsResource
            {
                Enabled = instance?.Enabled ?? false,
                Cookie = HnrSecretMasker.Mask(instance?.Cookie),
                Username = instance?.Username,
                Password = HnrSecretMasker.Mask(instance?.Password),
                LinkedIndexerId = instance?.LinkedIndexerId,
                PollIntervalMinutes = instance?.PollIntervalMinutes ?? 45,
                AutoAddTorrent = instance?.AutoAddTorrent ?? true,
                AutoDownloadPayload = instance?.AutoDownloadPayload ?? false,
                SizeCapBytes = instance?.SizeCapBytes ?? 20L * 1024 * 1024 * 1024,
                IncludeHtmlInDebug = instance?.IncludeHtmlInDebug ?? false,
                Extra = HnrExtraSettings.Parse(instance)
            },
            LastPoll = poll == null ? null : ToPoll(poll)
        };
    }

    private static HnrPollResponse ToPoll(HnrPollResult result)
    {
        result ??= new HnrPollResult();
        return new HnrPollResponse
        {
            PluginId = result.PluginId,
            Applied = result.Applied,
            Success = result.Trace?.Ok == true && result.List?.Success != false,
            Error = result.Trace?.Error ?? result.List?.Error,
            Trace = result.Trace,
            Rows = (result.Rows ?? new List<HnrParsedRowResource>()).Select(r => new HnrParsedRowDto
            {
                ExternalId = r.Row?.ExternalId,
                Name = r.Row?.Name,
                InfoHash = r.Row?.InfoHash,
                DownloadUrl = r.Row?.DownloadUrl,
                CurrentSeedSeconds = r.Row?.CurrentSeedSeconds,
                RequiredSeedSeconds = r.Row?.RequiredSeedSeconds,
                RemainingSeedSeconds = r.Row?.RemainingSeedSeconds,
                RemainingLabel = HnrDurationParser.FormatRemaining(r.Row?.RemainingSeedSeconds ?? 0),
                Ratio = r.Row?.Ratio,
                LastActionAt = r.Row?.LastActionAt,
                SeedarrState = r.SeedarrState,
                TorrentId = r.TorrentId,
                MatchReason = r.MatchReason
            }).ToList(),
            Cleanup = result.Cleanup == null ? null : new HnrCleanupResponse
            {
                Success = result.Cleanup.Success,
                Error = result.Cleanup.Error,
                RowCount = result.Cleanup.Rows?.Count ?? 0
            },
            CleanupCandidates = (result.CleanupCandidates ?? new List<HnrCleanupCandidateResource>())
                .Select(c => new HnrCleanupCandidateDto
                {
                    ExternalId = c.Row?.ExternalId,
                    Name = c.Row?.Name,
                    InfoHash = c.Row?.InfoHash,
                    DetailsUrl = c.Row?.DetailsUrl,
                    Status = c.Row?.Status,
                    RequirementLabel = c.Row?.RequirementLabel,
                    RequirementMet = c.Row?.RequirementMet == true,
                    TorrentId = c.TorrentId,
                    SeedarrState = c.SeedarrState,
                    MatchReason = c.MatchReason,
                    SnapshotAt = c.SnapshotAt,
                    SnapshotComplete = c.SnapshotComplete,
                    ParserWarnings = c.ParserWarnings,
                    SafetyEligible = c.SafetyEligible,
                    Eligible = c.Eligible,
                    Deleted = c.Deleted,
                    BlockedReason = c.BlockedReason
                })
                .ToList()
        };
    }
}
