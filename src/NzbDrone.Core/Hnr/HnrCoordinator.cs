using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NLog;
using NzbDrone.Core.Indexers;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.Trackers;

namespace NzbDrone.Core.Hnr;

public class HnrPollResult
{
    public string PluginId { get; set; }

    public bool Applied { get; set; }

    public HnrListResult List { get; set; }

    public HnrCleanupResult Cleanup { get; set; }

    public HnrDebugTrace Trace { get; set; }

    public List<HnrParsedRowResource> Rows { get; set; } = new();

    public List<HnrCleanupCandidateResource> CleanupCandidates { get; set; } = new();
}

public class HnrCompletedRemovalResult
{
    public int SuccessCount { get; set; }

    public int FailedCount { get; set; }

    public List<string> Errors { get; set; } = new();

    public Dictionary<string, string> FailedItems { get; set; } = new();
}

public class HnrParsedRowResource
{
    public HnrRow Row { get; set; }

    public string SeedarrState { get; set; }

    public int? TorrentId { get; set; }

    public string MatchReason { get; set; }
}

public interface IHnrCoordinator
{
    HnrPollResult Test(string pluginId);
    HnrPollResult Refresh(string pluginId);
    HnrPollResult Import(string pluginId, string html, bool apply = false);
    HnrPollResult Import(string pluginId, string pageType, string html, bool apply = false);
    HnrPollResult Import(string pluginId, HnrBrowserRelaySnapshot snapshot, bool apply = false);
    void PollAll();
    HnrDebugTrace GetLastTrace(string pluginId);
    HnrPollResult GetLastPoll(string pluginId);
    HnrObligation GetObligationForTorrent(int torrentId);
    HnrCompletedRemovalResult RemoveCompleted(string pluginId, IReadOnlyCollection<string> externalIds);
    bool IsIgnored(string pluginId, string externalId);
    List<HnrObligation> GetQueue();
    string GetPluginDisplayName(string pluginId);
}

public class HnrCoordinator : IHnrCoordinator
{
    private readonly IHnrPluginRegistry _registry;
    private readonly IHnrPluginInstanceRepository _instanceRepository;
    private readonly IHnrObligationRepository _obligationRepository;
    private readonly IHnrMatcher _matcher;
    private readonly ITorrentService _torrentService;
    private readonly IIndexerFactory _indexerFactory;
    private readonly IExecute<AddTorrentCommand> _addTorrent;
    private readonly IHnrPolicyGate _policyGate;
    private readonly ITrackerAnnounceService _trackerAnnounceService;
    private readonly ConcurrentDictionary<string, HnrDebugTrace> _traces = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, HnrPollResult> _polls = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, HnrBrowserRelaySnapshot> _relaySnapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Logger _logger;

    public HnrCoordinator(
        IHnrPluginRegistry registry,
        IHnrPluginInstanceRepository instanceRepository,
        IHnrObligationRepository obligationRepository,
        IHnrMatcher matcher,
        ITorrentService torrentService = null,
        IIndexerFactory indexerFactory = null,
        IExecute<AddTorrentCommand> addTorrent = null,
        IHnrPolicyGate policyGate = null,
        ITrackerAnnounceService trackerAnnounceService = null)
    {
        _registry = registry;
        _instanceRepository = instanceRepository;
        _obligationRepository = obligationRepository;
        _matcher = matcher ?? new HnrMatcher();
        _torrentService = torrentService;
        _indexerFactory = indexerFactory;
        _addTorrent = addTorrent;
        _policyGate = policyGate;
        _trackerAnnounceService = trackerAnnounceService;
        _logger = LogManager.GetCurrentClassLogger();
    }

    public HnrDebugTrace GetLastTrace(string pluginId)
    {
        return GetLastPoll(pluginId)?.Trace ?? (pluginId != null && _traces.TryGetValue(pluginId, out var trace) ? trace : null);
    }

    public HnrPollResult GetLastPoll(string pluginId)
    {
        return pluginId != null && _polls.TryGetValue(pluginId, out var poll) ? poll : null;
    }

    public HnrObligation GetObligationForTorrent(int torrentId)
    {
        return _obligationRepository?.GetByTorrentId(torrentId);
    }

    public bool IsIgnored(string pluginId, string externalId)
    {
        if (string.IsNullOrWhiteSpace(pluginId) || string.IsNullOrWhiteSpace(externalId))
        {
            return false;
        }

        return _obligationRepository?.GetByPluginAndExternalId(pluginId, externalId)?.Ignored == true;
    }

    public HnrCompletedRemovalResult RemoveCompleted(string pluginId, IReadOnlyCollection<string> externalIds)
    {
        var result = new HnrCompletedRemovalResult();
        var plugin = _registry.Get(pluginId);
        var poll = GetLastPoll(pluginId);
        if (plugin == null || poll?.Cleanup?.Rows == null)
        {
            result.FailedCount = externalIds?.Count ?? 0;
            result.Errors.Add("The latest HnR snapshot is not available.");
            return result;
        }

        var instance = _instanceRepository.GetByPluginId(pluginId) ?? new HnrPluginInstance { PluginId = pluginId };
        var existing = _obligationRepository.GetByPluginId(pluginId) ?? new List<HnrObligation>();
        var torrents = _torrentService?.GetAll() ?? new List<Torrent>();
        var distinctIds = (externalIds ?? Array.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var externalId in distinctIds)
        {
            var row = poll.Cleanup.Rows.FirstOrDefault(r =>
                string.Equals(r?.ExternalId, externalId, StringComparison.OrdinalIgnoreCase));
            if (row == null || !row.RequirementMet)
            {
                result.FailedCount++;
                result.FailedItems[externalId] = "The tracker requirement is not marked complete in the latest snapshot.";
                continue;
            }

            var obligation = existing.FirstOrDefault(o =>
                string.Equals(o.PluginId, pluginId, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(o.ExternalId, externalId, StringComparison.OrdinalIgnoreCase));
            var match = FindCleanupTorrent(plugin, instance, row, torrents, existing);
            var torrent = obligation?.TorrentId.HasValue == true
                ? torrents.FirstOrDefault(t => t.Id == obligation.TorrentId.Value)
                : null;
            torrent ??= match.Torrent;

            try
            {
                if (torrent != null)
                {
                    _torrentService.Delete(torrent.Id, deleteFiles: false, overrideHnr: true);
                }

                obligation ??= new HnrObligation
                {
                    PluginId = pluginId,
                    ExternalId = externalId,
                    Name = row.Name,
                    InfoHash = row.InfoHash
                };
                obligation.TorrentId = null;
                obligation.Name = row.Name ?? obligation.Name;
                obligation.InfoHash = row.InfoHash ?? obligation.InfoHash;
                obligation.Ignored = true;
                obligation.StateEnum = HnrObligationState.Released;
                obligation.RemainingSeedSeconds = 0;
                obligation.LastSyncedAt = DateTime.UtcNow;

                if (obligation.Id > 0)
                {
                    _obligationRepository.Update(obligation);
                }
                else
                {
                    _obligationRepository.Insert(obligation);
                }

                result.SuccessCount++;
            }
            catch (Exception ex)
            {
                result.FailedCount++;
                result.FailedItems[externalId] = ex.Message;
                result.Errors.Add($"{row.Name}: {ex.Message}");
            }
        }

        _policyGate?.InvalidateCache();
        return result;
    }

    public List<HnrObligation> GetQueue()
    {
        return _obligationRepository?.GetActive() ?? new List<HnrObligation>();
    }

    public string GetPluginDisplayName(string pluginId)
    {
        return _registry?.Get(pluginId)?.DisplayName;
    }

    public void PollAll()
    {
        foreach (var plugin in _registry.GetAll())
        {
            var instance = _instanceRepository.GetByPluginId(plugin.Id);
            if (instance == null || !instance.Enabled)
            {
                continue;
            }

            try
            {
                Refresh(plugin.Id);
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "HnR poll failed for plugin {0}", plugin.Id);
            }
        }
    }

    public HnrPollResult Test(string pluginId)
    {
        return Poll(pluginId, apply: false);
    }

    public HnrPollResult Refresh(string pluginId)
    {
        return Poll(pluginId, apply: true);
    }

    public HnrPollResult Import(string pluginId, string html, bool apply = false)
    {
        return Poll(pluginId, apply, (plugin, instance, trace) =>
        {
            trace.Session.Mode = "browser-relay";
            trace.Session.CookiePresent = false;
            trace.Line(apply
                ? "Imported rendered HnR page from the desktop browser relay."
                : "Imported rendered HnR page from the desktop browser relay (preview only).");
            return plugin.ParseHtml(html, instance, trace);
        });
    }

    public HnrPollResult Import(string pluginId, HnrBrowserRelaySnapshot snapshot, bool apply = false)
    {
        if (snapshot != null)
        {
            _relaySnapshots[pluginId] = snapshot;
        }

        return Poll(pluginId, apply, (plugin, instance, trace) =>
        {
            trace.Session.Mode = "browser-relay";
            trace.Session.CookiePresent = false;
            trace.Line(apply
                ? "Imported typed snapshot from the desktop browser relay."
                : "Imported typed snapshot from the desktop browser relay (preview only).");
            return plugin is IHnrRelaySnapshotPlugin relay
                ? relay.ImportRelaySnapshot(snapshot, instance, trace)
                : new HnrListResult { Success = false, Error = "This plugin does not support typed browser relay snapshots.", DefaultClearanceRule = plugin.DefaultClearanceRule };
        }, snapshot);
    }

    public HnrPollResult Import(string pluginId, string pageType, string html, bool apply = false)
    {
        HnrBrowserRelaySnapshot snapshot = null;
        return Poll(pluginId, apply, (plugin, instance, trace) =>
        {
            if (plugin is not IHnrRelaySnapshotPlugin relayPlugin)
            {
                return new HnrListResult
                {
                    Success = false,
                    Error = "This plugin does not support typed browser relay pages.",
                    DefaultClearanceRule = plugin.DefaultClearanceRule
                };
            }

            snapshot = MergeRelaySnapshot(
                pluginId,
                pageType,
                relayPlugin.ParseRelayPage(pageType, html, instance, trace));
            return relayPlugin.ImportRelaySnapshot(snapshot, instance, trace);
        }, relaySnapshotProvider: () => snapshot);
    }

    private HnrBrowserRelaySnapshot MergeRelaySnapshot(
        string pluginId,
        string pageType,
        HnrBrowserRelaySnapshot incoming)
    {
        if (incoming == null)
        {
            return null;
        }

        var previous = _relaySnapshots.TryGetValue(pluginId, out var existing) ? existing : null;
        var merged = new HnrBrowserRelaySnapshot
        {
            CapturedAt = incoming.CapturedAt ?? previous?.CapturedAt ?? DateTime.UtcNow,
            Rows = string.Equals(pageType, "hnr", StringComparison.OrdinalIgnoreCase)
                ? incoming.Rows ?? new List<HnrRow>()
                : previous?.Rows ?? new List<HnrRow>(),
            ActiveRows = string.Equals(pageType, "active", StringComparison.OrdinalIgnoreCase)
                ? incoming.ActiveRows ?? new List<HnrCleanupRow>()
                : previous?.ActiveRows ?? new List<HnrCleanupRow>(),
            CleanupRows = incoming.CleanupRows?.Count > 0
                ? incoming.CleanupRows
                : previous?.CleanupRows ?? new List<HnrCleanupRow>()
        };
        _relaySnapshots[pluginId] = merged;
        return merged;
    }

    private HnrPollResult Poll(string pluginId, bool apply)
    {
        return Poll(pluginId, apply, (plugin, instance, trace) => plugin.FetchList(instance, trace));
    }

    private HnrPollResult Poll(
        string pluginId,
        bool apply,
        Func<IHnrPlugin, HnrPluginInstance, HnrDebugTrace, HnrListResult> fetch,
        HnrBrowserRelaySnapshot relaySnapshot = null,
        Func<HnrBrowserRelaySnapshot> relaySnapshotProvider = null)
    {
        var plugin = _registry.Get(pluginId);
        if (plugin == null)
        {
            return new HnrPollResult
            {
                PluginId = pluginId,
                Trace = FailedTrace("Plugin not found")
            };
        }

        var instance = _instanceRepository.GetByPluginId(plugin.Id) ?? new HnrPluginInstance { PluginId = plugin.Id };
        var trace = new HnrDebugTrace();
        var list = fetch(plugin, instance, trace);
        var torrents = _torrentService?.GetAll() ?? new List<Torrent>();
        var existing = _obligationRepository.GetByPluginId(plugin.Id);
        var parsed = new List<HnrParsedRowResource>();
        var cleanupCandidates = new List<HnrCleanupCandidateResource>();

        if (!list.Success)
        {
            trace.Complete(false, list.Error);
            PersistHealth(instance, trace, list, success: false);
            var failed = new HnrPollResult
            {
                PluginId = plugin.Id,
                List = list,
                Cleanup = new HnrCleanupResult { Success = false, Error = "Cleanup list was not fetched because the HnR scrape failed" },
                Trace = trace,
                Rows = parsed,
                CleanupCandidates = cleanupCandidates
            };
            _traces[plugin.Id] = trace;
            _polls[plugin.Id] = failed;
            return failed;
        }

        var seenExternalIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in list.Rows)
        {
            var match = _matcher.Match(row, plugin.Id, torrents, existing);
            var ignored = existing.Any(o =>
                o.Ignored &&
                string.Equals(o.PluginId, plugin.Id, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(o.ExternalId, row.ExternalId, StringComparison.OrdinalIgnoreCase));
            var resource = new HnrParsedRowResource { Row = row, MatchReason = match.Reason, TorrentId = match.Torrent?.Id };
            var state = MapState(match);
            var nameMatchAccepted = match.Kind == HnrMatchKind.Name && CleanupMatchEnabled(instance, "matchByName", false);

            if (match.Kind == HnrMatchKind.Name)
            {
                if (nameMatchAccepted)
                {
                    state = DescribeTorrentState(match.Torrent);
                    trace.Match.Matched++;
                }
                else
                {
                    state = "needs review";
                    trace.Match.NeedsReview++;
                }
            }
            else if (match.Kind is HnrMatchKind.InfoHash or HnrMatchKind.ExternalId)
            {
                trace.Match.Matched++;
                state = DescribeTorrentState(match.Torrent);
            }
            else
            {
                trace.Match.Missing++;
                state = "missing";
            }

            trace.Match.Reasons.Add($"{row.Name}: {match.Reason}");

            if (apply)
            {
                if (match.Kind == HnrMatchKind.None && instance.AutoAddTorrent && !ignored)
                {
                    var added = TryAddTorrent(plugin, instance, row, trace);
                    if (added != null)
                    {
                        if (IsPayloadMissing(added) && !AllowPayloadDownload(instance, row, added))
                        {
                            if (_torrentService != null)
                            {
                                added = _torrentService.Pause(added.Id, "HnR add: payload download disabled", overrideHnr: true) ?? added;
                            }

                            state = "files missing";
                        }
                        else
                        {
                            state = DescribeTorrentState(added);
                        }

                        match = new HnrMatchResult { Kind = HnrMatchKind.InfoHash, Torrent = added, Reason = "auto-add" };
                        resource.TorrentId = added.Id;
                        resource.MatchReason = "auto-add";
                        torrents.Add(added);
                    }
                }

                if (ignored && match.Torrent == null)
                {
                    state = "ignored";
                }
                else if (match.Kind == HnrMatchKind.Name && !nameMatchAccepted)
                {
                    UpsertObligation(plugin, instance, row, match.Torrent, HnrObligationState.NeedsReview);
                }
                else if (match.Torrent != null)
                {
                    var obligatedState = IsPayloadMissing(match.Torrent) && !AllowPayloadDownload(instance, row, match.Torrent)
                        ? HnrObligationState.FilesMissing
                        : HnrObligationState.Obligated;
                    if (obligatedState == HnrObligationState.FilesMissing)
                    {
                        state = "files missing";
                    }

                    UpsertObligation(plugin, instance, row, match.Torrent, obligatedState);
                    ResumeIfNeeded(match.Torrent, instance, row, trace);
                }
                else
                {
                    UpsertObligation(plugin, instance, row, null, HnrObligationState.Missing);
                }
            }

            resource.SeedarrState = state;
            parsed.Add(resource);
            if (!string.IsNullOrWhiteSpace(row.ExternalId))
            {
                seenExternalIds.Add(row.ExternalId);
            }
        }

        if (apply)
        {
            ReleaseAbsent(_obligationRepository.GetByPluginId(plugin.Id), list.Rows, seenExternalIds, list.Success);
            _policyGate?.InvalidateCache();
        }

        var importedSnapshot = relaySnapshot ?? relaySnapshotProvider?.Invoke();
        var cleanup = importedSnapshot != null && plugin is IHnrRelaySnapshotPlugin relayPlugin
            ? relayPlugin.ImportRelayCleanup(importedSnapshot, instance, trace)
            : FetchCleanupList(plugin, instance, trace);
        if (cleanup?.Success == true)
        {
            EnrichCleanupRows(cleanup.Rows, list.Rows);
            var parserWarnings = trace.Parse.Warnings.Concat(trace.Parse.UnmappedColumns.Select(column => $"Unmapped column: {column}")).ToList();
            var snapshotComplete = list.Success && parserWarnings.Count == 0 &&
                (trace.Parse.RowsFound <= 0 || trace.Parse.RowsFound == trace.Parse.RowsEmitted);
            var snapshotAt = trace.FinishedAt ?? DateTime.UtcNow;
            cleanupCandidates = ApplyCleanup(
                plugin,
                instance,
                list.Rows,
                cleanup.Rows,
                torrents,
                existing,
                apply,
                trace,
                snapshotAt,
                snapshotComplete,
                parserWarnings);
        }

        if (apply)
        {
            ReleaseOrphanedCleanupObligations(_obligationRepository.GetByPluginId(plugin.Id), torrents);
            _policyGate?.InvalidateCache();
        }

        trace.Complete(true);
        PersistHealth(instance, trace, list, success: true);
        var result = new HnrPollResult
        {
            PluginId = plugin.Id,
            Applied = apply,
            List = list,
            Cleanup = cleanup,
            Trace = trace,
            Rows = parsed,
            CleanupCandidates = cleanupCandidates
        };
        _traces[plugin.Id] = trace;
        _polls[plugin.Id] = result;
        return result;
    }

    private static void EnrichCleanupRows(IReadOnlyList<HnrCleanupRow> cleanupRows, IReadOnlyList<HnrRow> snapshotRows)
    {
        foreach (var cleanupRow in cleanupRows ?? Array.Empty<HnrCleanupRow>())
        {
            var snapshot = snapshotRows?.FirstOrDefault(row =>
                (!string.IsNullOrWhiteSpace(cleanupRow.ExternalId) &&
                string.Equals(cleanupRow.ExternalId, row.ExternalId, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(cleanupRow.Name) &&
                string.Equals(HnrMatcher.NormalizeName(cleanupRow.Name), HnrMatcher.NormalizeName(row.Name), StringComparison.OrdinalIgnoreCase)));
            if (snapshot == null)
            {
                continue;
            }

            cleanupRow.CurrentSeedSeconds = snapshot.CurrentSeedSeconds;
            cleanupRow.RequiredSeedSeconds = snapshot.RequiredSeedSeconds;
            cleanupRow.RemainingSeedSeconds = snapshot.RemainingSeedSeconds;
            cleanupRow.RatioCurrent = snapshot.Ratio;
            cleanupRow.RatioTarget = snapshot.ClearanceRule?.RequiredRatio;
        }
    }

    private Torrent TryAddTorrent(IHnrPlugin plugin, HnrPluginInstance instance, HnrRow row, HnrDebugTrace trace)
    {
        var bytes = TryObtainTorrentBytes(plugin, instance, row, trace);
        if (bytes == null || bytes.Length == 0)
        {
            return null;
        }

        if (_addTorrent == null)
        {
            trace.Line("AddTorrentCommand executor is not available");
            return null;
        }

        var path = Path.Combine(Path.GetTempPath(), $"seedarr-hnr-{Guid.NewGuid():N}.torrent");
        try
        {
            File.WriteAllBytes(path, bytes);
            _addTorrent.Execute(new AddTorrentCommand
            {
                FilePath = path,
                AutoStart = AllowPayloadDownload(instance, row, null)
            });
            var added = !string.IsNullOrWhiteSpace(row.InfoHash)
                ? _torrentService?.GetByInfoHash(row.InfoHash)
                : _torrentService?.GetAll().OrderByDescending(t => t.Id).FirstOrDefault();
            if (added != null)
            {
                trace.Line($"Added torrent {added.Name} ({added.InfoHash})");
            }

            return added;
        }
        catch (Exception ex)
        {
            trace.Line("Add torrent failed: " + ex.Message);
            _logger.Warn(ex, "Failed to add HnR torrent for plugin {0}", plugin.Id);
            return null;
        }
        finally
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }
    }

    private byte[] TryObtainTorrentBytes(IHnrPlugin plugin, HnrPluginInstance instance, HnrRow row, HnrDebugTrace trace)
    {
        if (instance.LinkedIndexerId.HasValue && _indexerFactory != null && !string.IsNullOrWhiteSpace(row.InfoHash))
        {
            try
            {
                var definition = _indexerFactory.Get(instance.LinkedIndexerId.Value);
                if (definition != null)
                {
                    var indexer = _indexerFactory.GetAvailableProviders()
                        .FirstOrDefault(p => p.GetType().Name.Equals(definition.Implementation, StringComparison.OrdinalIgnoreCase));
                    var downloaded = indexer?.FetchTorrentByHash(definition, row.InfoHash);
                    if (downloaded is { Length: > 0 })
                    {
                        trace.Line("Downloaded .torrent via linked indexer");
                        return downloaded;
                    }
                }
            }
            catch (Exception ex)
            {
                trace.Line("Indexer download failed: " + ex.Message);
            }
        }

        var fromPage = plugin.DownloadTorrent(instance, row, trace);
        if (fromPage is { Length: > 0 })
        {
            trace.Line("Downloaded .torrent via HnR page link");
        }

        return fromPage;
    }

    private void UpsertObligation(IHnrPlugin plugin, HnrPluginInstance instance, HnrRow row, Torrent torrent, HnrObligationState state)
    {
        var existing = !string.IsNullOrWhiteSpace(row.ExternalId)
            ? _obligationRepository.GetByPluginAndExternalId(plugin.Id, row.ExternalId)
            : null;
        if (existing == null && torrent != null)
        {
            existing = _obligationRepository.GetByPluginAndTorrentId(plugin.Id, torrent.Id);
        }

        if (existing == null && !string.IsNullOrWhiteSpace(row.Name))
        {
            var normalizedName = HnrMatcher.NormalizeName(row.Name);
            existing = _obligationRepository.GetByPluginId(plugin.Id)
                .Where(o => !o.Ignored && o.StateEnum != HnrObligationState.Released)
                .Where(o => !string.IsNullOrWhiteSpace(o.Name) &&
                    string.Equals(HnrMatcher.NormalizeName(o.Name), normalizedName, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(o => o.LastSyncedAt)
                .ThenByDescending(o => o.Id)
                .FirstOrDefault();
        }

        var rule = row.ClearanceRule ?? plugin.DefaultClearanceRule;
        var remaining = row.RemainingSeedSeconds ?? 0;
        var required = row.RequiredSeedSeconds ?? rule?.RequiredSeedSeconds ?? 0;
        var current = row.CurrentSeedSeconds ?? Math.Max(0, required - remaining);

        var obligation = existing ?? new HnrObligation { PluginId = plugin.Id };
        obligation.TorrentId = torrent?.Id;
        obligation.PluginId = plugin.Id;
        obligation.TrackerHost = plugin.Hosts is { Count: > 0 } ? plugin.Hosts[0] : null;
        obligation.ExternalId = row.ExternalId;
        obligation.Name = row.Name;
        obligation.InfoHash = row.InfoHash ?? torrent?.InfoHash;
        obligation.DownloadUrl = row.DownloadUrl;
        obligation.RequiredSeedSeconds = required;
        obligation.RemainingSeedSeconds = remaining;
        obligation.CurrentSeedSeconds = current;
        obligation.RequiredRatio = rule?.RequiredRatio;
        obligation.Ratio = row.Ratio ?? torrent?.Ratio;
        obligation.SizeBytes = row.SizeBytes ?? torrent?.TotalSize;
        obligation.ClearanceModeEnum = rule?.Mode ?? HnrClearanceMode.Time;
        obligation.LastActionAt = row.LastActionAt;
        obligation.LastSyncedAt = DateTime.UtcNow;
        obligation.StateEnum = state;
        obligation.Ignored = false;

        if (existing == null)
        {
            _obligationRepository.Insert(obligation);
        }
        else
        {
            _obligationRepository.Update(obligation);
        }
    }

    private void ReleaseAbsent(
        List<HnrObligation> existing,
        IReadOnlyList<HnrRow> rows,
        HashSet<string> seenExternalIds,
        bool scrapeSucceeded)
    {
        if (!scrapeSucceeded)
        {
            return;
        }

        rows ??= Array.Empty<HnrRow>();
        var seenInfoHashes = new HashSet<string>(
            rows.Where(r => !string.IsNullOrWhiteSpace(r.InfoHash)).Select(r => r.InfoHash),
            StringComparer.OrdinalIgnoreCase);
        var seenNames = new HashSet<string>(
            rows.Where(r => !string.IsNullOrWhiteSpace(r.Name)).Select(r => HnrMatcher.NormalizeName(r.Name)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var obligation in existing)
        {
            if (obligation.Ignored || obligation.StateEnum is HnrObligationState.Released or HnrObligationState.CleanupPending)
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(obligation.ExternalId) && seenExternalIds.Contains(obligation.ExternalId))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(obligation.ExternalId))
            {
                if ((!string.IsNullOrWhiteSpace(obligation.InfoHash) && seenInfoHashes.Contains(obligation.InfoHash)) ||
                    (!string.IsNullOrWhiteSpace(obligation.Name) && seenNames.Contains(HnrMatcher.NormalizeName(obligation.Name))))
                {
                    continue;
                }
            }

            obligation.StateEnum = HnrObligationState.Released;
            obligation.RemainingSeedSeconds = 0;
            obligation.LastSyncedAt = DateTime.UtcNow;
            _obligationRepository.Update(obligation);
        }

        ReleaseDuplicateObligations(existing, rows);
    }

    private void ReleaseDuplicateObligations(IReadOnlyList<HnrObligation> existing, IReadOnlyList<HnrRow> rows)
    {
        var currentRowsByName = (rows ?? Array.Empty<HnrRow>())
            .Where(row => !string.IsNullOrWhiteSpace(row.Name) && !string.IsNullOrWhiteSpace(row.ExternalId))
            .GroupBy(row => HnrMatcher.NormalizeName(row.Name), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().ExternalId, StringComparer.OrdinalIgnoreCase);

        var active = existing
            .Where(obligation => !obligation.Ignored && obligation.StateEnum != HnrObligationState.Released)
            .ToList();

        foreach (var group in active.Where(obligation => !string.IsNullOrWhiteSpace(obligation.ExternalId))
                    .GroupBy(obligation => obligation.ExternalId, StringComparer.OrdinalIgnoreCase))
        {
            ReleaseOlderDuplicates(group);
        }

        foreach (var group in active.Where(obligation => string.IsNullOrWhiteSpace(obligation.ExternalId) &&
                    !string.IsNullOrWhiteSpace(obligation.Name) &&
                    currentRowsByName.ContainsKey(HnrMatcher.NormalizeName(obligation.Name)))
                    .GroupBy(obligation => HnrMatcher.NormalizeName(obligation.Name), StringComparer.OrdinalIgnoreCase))
        {
            foreach (var obligation in group)
            {
                obligation.StateEnum = HnrObligationState.Released;
                obligation.RemainingSeedSeconds = 0;
                obligation.LastSyncedAt = DateTime.UtcNow;
                _obligationRepository.Update(obligation);
            }
        }
    }

    private void ReleaseOlderDuplicates(IEnumerable<HnrObligation> obligations)
    {
        var ordered = obligations
            .OrderByDescending(obligation => obligation.LastSyncedAt)
            .ThenByDescending(obligation => obligation.Id)
            .ToList();

        foreach (var obligation in ordered.Skip(1))
        {
            obligation.StateEnum = HnrObligationState.Released;
            obligation.RemainingSeedSeconds = 0;
            obligation.LastSyncedAt = DateTime.UtcNow;
            _obligationRepository.Update(obligation);
        }
    }

    private void ReleaseOrphanedCleanupObligations(
        IReadOnlyList<HnrObligation> obligations,
        IReadOnlyList<Torrent> torrents)
    {
        var torrentIds = (torrents ?? Array.Empty<Torrent>())
            .Select(torrent => torrent.Id)
            .ToHashSet();

        foreach (var obligation in (obligations ?? Array.Empty<HnrObligation>())
                    .Where(obligation => obligation.StateEnum == HnrObligationState.CleanupPending &&
                        obligation.TorrentId.HasValue &&
                        !torrentIds.Contains(obligation.TorrentId.Value)))
        {
            obligation.StateEnum = HnrObligationState.Released;
            obligation.RemainingSeedSeconds = 0;
            obligation.LastSyncedAt = DateTime.UtcNow;
            _obligationRepository.Update(obligation);
        }
    }

    private static HnrCleanupResult FetchCleanupList(IHnrPlugin plugin, HnrPluginInstance instance, HnrDebugTrace trace)
    {
        if (plugin is not IHnrCleanupPlugin cleanupPlugin)
        {
            return null;
        }

        try
        {
            return cleanupPlugin.FetchCleanupList(instance, trace) ?? new HnrCleanupResult { Success = true };
        }
        catch (Exception ex)
        {
            trace.Line("Cleanup list fetch failed: " + ex.Message);
            return new HnrCleanupResult { Success = false, Error = ex.Message };
        }
    }

    private List<HnrCleanupCandidateResource> ApplyCleanup(
        IHnrPlugin plugin,
        HnrPluginInstance instance,
        IReadOnlyList<HnrRow> hnrRows,
        IReadOnlyList<HnrCleanupRow> cleanupRows,
        IReadOnlyList<Torrent> torrents,
        IReadOnlyList<HnrObligation> existing,
        bool apply,
        HnrDebugTrace trace,
        DateTime snapshotAt,
        bool snapshotComplete,
        IReadOnlyList<string> parserWarnings)
    {
        var candidates = new List<HnrCleanupCandidateResource>();
        if (cleanupRows == null)
        {
            return candidates;
        }

        foreach (var row in cleanupRows.Where(r => r?.RequirementMet == true))
        {
            var match = FindCleanupTorrent(plugin, instance, row, torrents, existing);
            var candidate = new HnrCleanupCandidateResource
            {
                Row = row,
                TorrentId = match.Torrent?.Id,
                MatchReason = match.Reason,
                SeedarrState = "ready to remove",
                SnapshotAt = snapshotAt,
                SnapshotComplete = snapshotComplete,
                ParserWarnings = parserWarnings?.ToList() ?? new List<string>()
            };

            if (match.Torrent == null)
            {
                candidate.SeedarrState = "missing";
                candidate.BlockedReason = "No local torrent matched the active tracker row";
                candidates.Add(candidate);
                continue;
            }

            if (match.Kind == HnrMatchKind.Name && !CleanupMatchEnabled(instance, "matchByName", false))
            {
                candidate.SeedarrState = "needs review";
                candidate.BlockedReason = "Only a title match was found. Refresh the HnR page first to establish the tracker id match.";
                candidates.Add(candidate);
                continue;
            }

            if (IsStillOnHnrList(row, hnrRows))
            {
                candidate.SeedarrState = "still obligated";
                candidate.BlockedReason = "The torrent is still present on the tracker HnR list";
                candidates.Add(candidate);
                continue;
            }

            if (!snapshotComplete)
            {
                candidate.SeedarrState = "needs review";
                candidate.BlockedReason = parserWarnings?.Count > 0
                    ? "Cleanup snapshot has parser warnings or unmapped columns"
                    : "Cleanup snapshot is incomplete";
                candidates.Add(candidate);
                continue;
            }

            candidate.Eligible = true;
            candidate.SafetyEligible = true;
            if (!apply)
            {
                candidates.Add(candidate);
                continue;
            }

            var obligation = UpsertCleanupObligation(plugin, row, match.Torrent, HnrObligationState.CleanupPending);
            candidate.SeedarrState = "cleanup pending";
            if (CleanupDeleteEnabled(instance))
            {
                if (_torrentService == null)
                {
                    candidate.BlockedReason = "Torrent service is not available";
                    candidates.Add(candidate);
                    continue;
                }

                try
                {
                    _torrentService.Delete(match.Torrent.Id, deleteFiles: false, overrideHnr: true);
                    MarkCleanupReleased(obligation);
                    candidate.Deleted = true;
                    candidate.SeedarrState = "deleted";
                    trace.Line($"Removed cleared IPTorrents torrent {match.Torrent.Name} (#{match.Torrent.Id})");
                }
                catch (Exception ex)
                {
                    candidate.BlockedReason = ex.Message;
                    trace.Line($"Could not remove cleared torrent {match.Torrent.Name}: {ex.Message}");
                }
            }

            candidates.Add(candidate);
        }

        return candidates;
    }

    private static HnrMatchResult FindCleanupTorrent(
        IHnrPlugin plugin,
        HnrPluginInstance instance,
        HnrCleanupRow row,
        IReadOnlyList<Torrent> torrents,
        IReadOnlyList<HnrObligation> existing)
    {
        if (CleanupMatchEnabled(instance, "matchByExternalId", true))
        {
            var obligation = existing?.FirstOrDefault(o =>
                string.Equals(o.PluginId, plugin.Id, StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(row.ExternalId) &&
                string.Equals(o.ExternalId, row.ExternalId, StringComparison.OrdinalIgnoreCase) &&
                o.TorrentId.HasValue);
            if (obligation?.TorrentId != null)
            {
                var byObligation = torrents?.FirstOrDefault(t => t.Id == obligation.TorrentId.Value);
                if (byObligation != null)
                {
                    return new HnrMatchResult { Kind = HnrMatchKind.ExternalId, Torrent = byObligation, ExistingObligation = obligation, Reason = "externalId" };
                }
            }
        }

        if (CleanupMatchEnabled(instance, "matchByInfoHash", true) && !string.IsNullOrWhiteSpace(row.InfoHash))
        {
            var byHash = torrents?.FirstOrDefault(t =>
                string.Equals(t.InfoHash, row.InfoHash, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(t.InfoHashV2, row.InfoHash, StringComparison.OrdinalIgnoreCase));
            if (byHash != null)
            {
                return new HnrMatchResult { Kind = HnrMatchKind.InfoHash, Torrent = byHash, Reason = "infohash" };
            }
        }

        var trackerNameMatches = torrents?.Where(t =>
                !string.IsNullOrWhiteSpace(t.Name) &&
                !string.IsNullOrWhiteSpace(row.Name) &&
                HnrMatcher.NormalizeName(t.Name) == HnrMatcher.NormalizeName(row.Name) &&
                plugin.MatchesHost(t.TrackerUrl))
            .ToList() ?? new List<Torrent>();
        if (trackerNameMatches.Count == 1)
        {
            return new HnrMatchResult { Kind = HnrMatchKind.Name, Torrent = trackerNameMatches[0], Reason = "tracker-name" };
        }

        if (trackerNameMatches.Count > 1)
        {
            return new HnrMatchResult { Kind = HnrMatchKind.None, Reason = "tracker-name-ambiguous" };
        }

        // Torrent clients may expose a proxy or VPN tracker URL rather than the
        // tracker host configured by the plugin. An exact, unique release name
        // is still useful for active-queue display and can be promoted to a
        // deletion match only when the user enables name matching.
        var nameMatches = torrents?.Where(t =>
                !string.IsNullOrWhiteSpace(t.Name) &&
                !string.IsNullOrWhiteSpace(row.Name) &&
                HnrMatcher.NormalizeName(t.Name) == HnrMatcher.NormalizeName(row.Name))
            .ToList() ?? new List<Torrent>();
        return nameMatches.Count == 1
            ? new HnrMatchResult { Kind = HnrMatchKind.Name, Torrent = nameMatches[0], Reason = "name-only" }
            : new HnrMatchResult { Kind = HnrMatchKind.None, Reason = nameMatches.Count > 1 ? "name-ambiguous" : "no match" };
    }

    private static bool IsStillOnHnrList(HnrCleanupRow cleanupRow, IReadOnlyList<HnrRow> hnrRows)
    {
        return hnrRows?.Any(row =>
            (!string.IsNullOrWhiteSpace(cleanupRow.ExternalId) && string.Equals(row.ExternalId, cleanupRow.ExternalId, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(cleanupRow.InfoHash) && string.Equals(row.InfoHash, cleanupRow.InfoHash, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrWhiteSpace(cleanupRow.Name) && string.Equals(HnrMatcher.NormalizeName(row.Name), HnrMatcher.NormalizeName(cleanupRow.Name), StringComparison.OrdinalIgnoreCase))) == true;
    }

    private HnrObligation UpsertCleanupObligation(IHnrPlugin plugin, HnrCleanupRow row, Torrent torrent, HnrObligationState state)
    {
        var obligation = _obligationRepository.GetByPluginAndExternalId(plugin.Id, row.ExternalId) ??
            _obligationRepository.GetByPluginAndTorrentId(plugin.Id, torrent.Id) ??
            new HnrObligation { PluginId = plugin.Id };
        obligation.PluginId = plugin.Id;
        obligation.TorrentId = torrent.Id;
        obligation.TrackerHost = plugin.Hosts is { Count: > 0 } ? plugin.Hosts[0] : null;
        obligation.ExternalId = row.ExternalId;
        obligation.Name = row.Name ?? torrent.Name;
        obligation.InfoHash = row.InfoHash ?? torrent.InfoHash;
        obligation.LastSyncedAt = DateTime.UtcNow;
        obligation.StateEnum = state;
        if (obligation.Id > 0)
        {
            _obligationRepository.Update(obligation);
        }
        else
        {
            _obligationRepository.Insert(obligation);
        }

        return obligation;
    }

    private void MarkCleanupReleased(HnrObligation obligation)
    {
        if (obligation == null)
        {
            return;
        }

        obligation.StateEnum = HnrObligationState.Released;
        obligation.RemainingSeedSeconds = 0;
        obligation.LastSyncedAt = DateTime.UtcNow;
        _obligationRepository.Update(obligation);
        _policyGate?.InvalidateCache();
    }

    private static bool CleanupDeleteEnabled(HnrPluginInstance instance)
    {
        return bool.TryParse(HnrExtraSettings.Get(instance, "deleteClearedTorrents"), out var enabled) && enabled;
    }

    private static bool CleanupMatchEnabled(HnrPluginInstance instance, string key, bool defaultValue)
    {
        var value = HnrExtraSettings.Get(instance, key);
        return string.IsNullOrWhiteSpace(value)
            ? defaultValue
            : bool.TryParse(value, out var enabled) && enabled;
    }

    private void ResumeIfNeeded(Torrent torrent, HnrPluginInstance instance, HnrRow row, HnrDebugTrace trace)
    {
        if (torrent == null || _torrentService == null)
        {
            return;
        }

        if (IsPayloadMissing(torrent) && !AllowPayloadDownload(instance, row, torrent))
        {
            if (torrent.Status is TorrentStatus.Paused or TorrentStatus.Stopped)
            {
                trace.Line($"Left {torrent.Name} paused: payload download is disabled or over the size cap");
            }

            return;
        }

        if (torrent.Status is TorrentStatus.Paused or TorrentStatus.Stopped)
        {
            _torrentService.Start(torrent.Id);
            torrent.Status = TorrentStatus.Seeding;
            trace.Line($"Resumed obligated torrent {torrent.Name}");
        }

        EnsureTrackerAnnounce(torrent, trace);
    }

    private void EnsureTrackerAnnounce(Torrent torrent, HnrDebugTrace trace)
    {
        if (torrent == null || _trackerAnnounceService == null)
        {
            return;
        }

        try
        {
            var results = _trackerAnnounceService.AnnounceTorrent(torrent, force: true);
            var succeeded = results.Count(r => r.Success);
            trace.Line($"Forced tracker announce for {torrent.Name}: {succeeded}/{results.Count} succeeded");
            foreach (var result in results.Where(r => !r.Success && !string.IsNullOrWhiteSpace(r.FailureReason)))
            {
                trace.Line($"Announce failed: {result.FailureReason}");
            }
        }
        catch (Exception ex)
        {
            trace.Line("Forced tracker announce failed: " + ex.Message);
            _logger.Warn(ex, "Failed to force-announce HnR torrent {0}", torrent.Name);
        }
    }

    private static bool IsPayloadMissing(Torrent torrent)
    {
        if (torrent == null)
        {
            return true;
        }

        if (torrent.ForceCompleted || torrent.Progress >= 1.0 || torrent.Status == TorrentStatus.Seeding)
        {
            return false;
        }

        return true;
    }

    private static bool AllowPayloadDownload(HnrPluginInstance instance, HnrRow row, Torrent torrent)
    {
        if (instance == null || !instance.AutoDownloadPayload)
        {
            return false;
        }

        var size = row?.SizeBytes ?? torrent?.TotalSize ?? 0;
        return instance.SizeCapBytes <= 0 || size <= instance.SizeCapBytes;
    }

    private void PersistHealth(HnrPluginInstance instance, HnrDebugTrace trace, HnrListResult list, bool success)
    {
        if (instance.Id <= 0 && string.IsNullOrWhiteSpace(instance.PluginId))
        {
            return;
        }

        if (success)
        {
            instance.LastScrapedAt = DateTime.UtcNow;
        }

        instance.LastHealth = success ? "ok" : "error";
        instance.LastError = success ? null : list?.Error ?? trace.Error;
        instance.LastHttpStatus = trace.Http.LastOrDefault()?.Status;
        instance.LastRowCount = list?.Rows?.Count ?? 0;
        if (instance.Id > 0)
        {
            _instanceRepository.Update(instance);
        }
    }

    private static string MapState(HnrMatchResult match)
    {
        return match.Kind switch
        {
            HnrMatchKind.InfoHash or HnrMatchKind.ExternalId => "seeding",
            HnrMatchKind.Name => "needs review",
            _ => "missing"
        };
    }

    private static string DescribeTorrentState(Torrent torrent)
    {
        if (torrent == null)
        {
            return "missing";
        }

        if (torrent.Status == TorrentStatus.Paused || torrent.Status == TorrentStatus.Stopped)
        {
            return "paused";
        }

        return "seeding";
    }

    private static HnrDebugTrace FailedTrace(string error)
    {
        var trace = new HnrDebugTrace();
        trace.Line(error);
        trace.Complete(false, error);
        return trace;
    }
}
