using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Datastore.Events;
using NzbDrone.Core.DiskSpace;
using NzbDrone.Core.Exceptions;
using NzbDrone.Core.Hnr;
using NzbDrone.Core.MediaEnrichment;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Network.Vpn;

namespace NzbDrone.Core.Torrents;

public interface ITorrentService
{
    List<Torrent> GetAll();
    List<Torrent> GetByInfoHashes(IEnumerable<string> infoHashes);
    Torrent Get(int id);
    Torrent GetByInfoHash(string infoHash);
    Torrent FindByInfoHash(string infoHash);
    List<Torrent> GetByIds(IReadOnlyCollection<int> ids);
    bool ExistsByInfoHash(string infoHash);
    Torrent Add(Torrent torrent);
    Torrent Update(Torrent torrent);
    void UpdateMany(IEnumerable<Torrent> torrents);
    int UpdateRuntimeStats(IEnumerable<TorrentRuntimeWrite> writes);
    int TryTransitionStatuses(IEnumerable<TorrentStatusTransition> transitions);
    void ClearActivity(IEnumerable<int> torrentIds);
    void UpdateSwarmStats(int torrentId, int seeders, int leechers, double? availability);
    void UpdateExecutionStates(IEnumerable<TorrentExecutionWrite> writes);
    void UpdateSuperSeeding(int torrentId, bool superSeeding);
    Torrent UpdateUserFields(int id, Torrent updates);
    Torrent UpdateUserFields(Torrent torrent);
    void Delete(int id, bool deleteFiles = false, bool overrideHnr = false);
    void DeleteMany(List<int> torrentIds, bool deleteFiles = false, bool overrideHnr = false);
    Torrent Recheck(int id);
    void MoveQueue(int id, string position);
    void BatchMoveQueue(IEnumerable<int> ids, string position);
    Torrent Start(int id);
    Torrent Pause(int id, string reason = null, bool overrideHnr = false);
}

public class TorrentService : ITorrentService,
    IHandle<VpnKillSwitchTriggeredEvent>,
    IHandle<VpnInterfaceRestoredEvent>,
    IHandle<VpnRestoredEvent>,
    IHandle<DiskSpaceCriticalEvent>,
    IHandle<DiskSpaceRestoredEvent>
{
    public const string EmergencyDiskSpacePausePrefix = "Paused: Emergency low disk space on volume ";
    public const long EmergencyPauseFreeSpaceBufferBytes = 500L * 1024 * 1024; // 500 MB

    private readonly ITorrentRepository _repository;
    private readonly ITorrentFileService _torrentFileService;
    private readonly ITrackerEntryService _trackerEntryService;
    private readonly IEventAggregator _eventAggregator;
    private readonly Lazy<ITorrentRecheckService> _torrentRecheckService;
    private readonly ITorrentEventLogRepository _torrentEventLogRepository;
    private readonly ITorrentMediaMetadataRepository _torrentMediaMetadataRepository;
    private readonly ITorrentEventLogService _torrentEventLogService;
    private readonly Lazy<IFastResumeService> _fastResumeService;
    private readonly IHnrPolicyGate _hnrPolicyGate;
    private readonly IDownloadHistoryService _downloadHistoryService;
    private readonly IConfigService _configService;
    private readonly object _sortOrderLock = new();
    private readonly Logger _logger;

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte[]> _pieceHashesByHash = new(StringComparer.OrdinalIgnoreCase);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, byte[]> _pieceHashesById = new();

    internal static void ClearPieceHashCaches()
    {
        _pieceHashesByHash.Clear();
        _pieceHashesById.Clear();
    }

    internal static void PopulatePieceHashes(Torrent torrent)
    {
        if (torrent == null)
        {
            return;
        }

        if (torrent.PieceHashes != null && torrent.PieceHashes.Length > 0)
        {
            if (!string.IsNullOrWhiteSpace(torrent.InfoHash))
            {
                _pieceHashesByHash[torrent.InfoHash] = torrent.PieceHashes;
            }

            if (torrent.Id > 0)
            {
                _pieceHashesById[torrent.Id] = torrent.PieceHashes;
            }

            return;
        }

        if (!string.IsNullOrWhiteSpace(torrent.InfoHash) && _pieceHashesByHash.TryGetValue(torrent.InfoHash, out var hashes))
        {
            torrent.PieceHashes = hashes;
        }
        else if (torrent.Id > 0 && _pieceHashesById.TryGetValue(torrent.Id, out var idHashes))
        {
            torrent.PieceHashes = idHashes;
        }
    }

    public IDiskSpaceService DiskSpaceService { get; set; }
    public IDiskAllocationService DiskAllocationService { get; set; }
    public ITorrentEventLogRepository TorrentEventLogRepository { get; set; }
    public ITorrentMediaMetadataRepository TorrentMediaMetadataRepository { get; set; }
    public ITorrentEventLogService TorrentEventLogService { get; set; }

    /// <summary>
    /// Test hook. Production queues post-delete events and fastresume cleanup on the thread pool
    /// so bulk DELETE can return after the database rows are gone.
    /// </summary>
    internal Action<Action> PostDeleteContinuation { get; set; }

    public TorrentService(
        ITorrentRepository repository,
        ITorrentFileService torrentFileService,
        ITrackerEntryService trackerEntryService,
        IEventAggregator eventAggregator,
        IDiskSpaceService diskSpaceService = null,
        Lazy<ITorrentRecheckService> torrentRecheckService = null,
        IDiskAllocationService diskAllocationService = null,
        ITorrentEventLogRepository torrentEventLogRepository = null,
        ITorrentMediaMetadataRepository torrentMediaMetadataRepository = null,
        ITorrentEventLogService torrentEventLogService = null,
        Lazy<IFastResumeService> fastResumeService = null,
        IHnrPolicyGate hnrPolicyGate = null,
        IDownloadHistoryService downloadHistoryService = null,
        IConfigService configService = null)
    {
        _repository = repository;
        _torrentFileService = torrentFileService;
        _trackerEntryService = trackerEntryService;
        _eventAggregator = eventAggregator;
        DiskSpaceService = diskSpaceService;
        _torrentRecheckService = torrentRecheckService;
        DiskAllocationService = diskAllocationService;
        _torrentEventLogRepository = torrentEventLogRepository;
        _torrentMediaMetadataRepository = torrentMediaMetadataRepository;
        _torrentEventLogService = torrentEventLogService;
        _fastResumeService = fastResumeService;
        _hnrPolicyGate = hnrPolicyGate;
        _downloadHistoryService = downloadHistoryService;
        _configService = configService;
        _logger = LogManager.GetCurrentClassLogger();
    }

    public List<Torrent> GetAll()
    {
        var torrents = _repository.All().ToList();
        foreach (var t in torrents)
        {
            PopulatePieceHashes(t);
        }

        return torrents;
    }

    public List<Torrent> GetByInfoHashes(IEnumerable<string> infoHashes)
    {
        if (infoHashes == null)
        {
            return new List<Torrent>();
        }

        var results = _repository.GetByInfoHashes(infoHashes);
        foreach (var t in results)
        {
            PopulatePieceHashes(t);
        }

        return results;
    }

    public Torrent Get(int id)
    {
        var torrent = _repository.Get(id);
        PopulatePieceHashes(torrent);
        return torrent;
    }

    public Torrent GetByInfoHash(string infoHash)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return null;
        }

        var torrent = _repository.GetByInfoHash(infoHash.Trim().ToLowerInvariant());
        PopulatePieceHashes(torrent);
        return torrent;
    }

    public Torrent FindByInfoHash(string infoHash)
    {
        return GetByInfoHash(infoHash);
    }

    public List<Torrent> GetByIds(IReadOnlyCollection<int> ids)
    {
        if (ids == null || ids.Count == 0)
        {
            return new List<Torrent>();
        }

        var distinct = ids.Where(id => id > 0).Distinct().ToList();
        if (distinct.Count == 0)
        {
            return new List<Torrent>();
        }

        var torrents = _repository.GetByIds(distinct) ?? new List<Torrent>();
        foreach (var torrent in torrents)
        {
            PopulatePieceHashes(torrent);
        }

        return torrents;
    }

    public bool ExistsByInfoHash(string infoHash)
    {
        if (string.IsNullOrWhiteSpace(infoHash))
        {
            return false;
        }

        return _repository.ExistsByInfoHash(infoHash.Trim().ToLowerInvariant());
    }

    public Torrent Add(Torrent torrent)
    {
        ArgumentNullException.ThrowIfNull(torrent);

        if (torrent.Status == TorrentStatus.Downloading)
        {
            ValidateDiskSpaceForTorrent(torrent);
            DiskAllocationService?.PreallocateFiles(torrent, torrent.Files);
        }

        if (!string.IsNullOrWhiteSpace(torrent.InfoHash))
        {
            torrent.InfoHash = torrent.InfoHash.Trim().ToLowerInvariant();
        }

        PrivateSwarmClassifier.Promote(torrent);

        if (torrent.PieceHashes != null && torrent.PieceHashes.Length > 0)
        {
            if (!string.IsNullOrWhiteSpace(torrent.InfoHash))
            {
                _pieceHashesByHash[torrent.InfoHash] = torrent.PieceHashes;
            }
        }

        _logger.Info("Adding torrent: {0}", torrent.Name);

        if (!string.IsNullOrWhiteSpace(torrent.InfoHash) && _repository.ExistsByInfoHash(torrent.InfoHash))
        {
            throw new DuplicateTorrentException(torrent.InfoHash);
        }

        Torrent added;
        lock (_sortOrderLock)
        {
            if (!string.IsNullOrWhiteSpace(torrent.InfoHash) && _repository.ExistsByInfoHash(torrent.InfoHash))
            {
                throw new DuplicateTorrentException(torrent.InfoHash);
            }

            torrent.SortOrder = _repository.GetNextSortOrder();
            added = _repository.Insert(torrent);
        }

        if (torrent.PieceHashes != null && torrent.PieceHashes.Length > 0)
        {
            added.PieceHashes = torrent.PieceHashes;
            _pieceHashesById[added.Id] = torrent.PieceHashes;
        }
        else
        {
            PopulatePieceHashes(added);
        }

        _eventAggregator.PublishEvent(new TorrentAddedEvent(added));
        _eventAggregator.PublishEvent(new ModelEvent<Torrent>(added, ModelAction.Created));
        return added;
    }

    public Torrent Update(Torrent torrent)
    {
        ArgumentNullException.ThrowIfNull(torrent);

        if (!string.IsNullOrWhiteSpace(torrent.InfoHash))
        {
            torrent.InfoHash = torrent.InfoHash.Trim().ToLowerInvariant();
        }

        if (torrent.PieceHashes != null && torrent.PieceHashes.Length > 0)
        {
            if (!string.IsNullOrWhiteSpace(torrent.InfoHash))
            {
                _pieceHashesByHash[torrent.InfoHash] = torrent.PieceHashes;
            }

            if (torrent.Id > 0)
            {
                _pieceHashesById[torrent.Id] = torrent.PieceHashes;
            }
        }
        else
        {
            PopulatePieceHashes(torrent);
        }

        _logger.Debug("Updating torrent: {0}", torrent.Name);
        var updated = _repository.Update(torrent);
        PopulatePieceHashes(updated);
        _eventAggregator.PublishEvent(new ModelEvent<Torrent>(updated, ModelAction.Updated));
        _eventAggregator.PublishEvent(new TorrentUpdatedEvent(updated));
        return updated;
    }

    public void UpdateMany(IEnumerable<Torrent> torrents)
    {
        var list = torrents as IList<Torrent> ?? torrents?.ToList();
        if (list == null || list.Count == 0)
        {
            return;
        }

        _logger.Debug("Batch updating {0} torrents", list.Count);
        _repository.UpdateMany(list);
    }

    public int UpdateRuntimeStats(IEnumerable<TorrentRuntimeWrite> writes)
    {
        return _repository.UpdateRuntimeStats(writes);
    }

    public int TryTransitionStatuses(IEnumerable<TorrentStatusTransition> transitions)
    {
        return _repository.TryTransitionStatuses(transitions);
    }

    public void ClearActivity(IEnumerable<int> torrentIds)
    {
        _repository.ClearActivity(torrentIds);
    }

    public void UpdateSwarmStats(int torrentId, int seeders, int leechers, double? availability)
    {
        _repository.UpdateSwarmStats(torrentId, seeders, leechers, availability);
        var torrent = _repository.Get(torrentId);
        if (torrent != null)
        {
            PublishUpdated(torrent);
        }
    }

    public void UpdateExecutionStates(IEnumerable<TorrentExecutionWrite> writes)
    {
        var list = writes as IList<TorrentExecutionWrite> ?? writes?.ToList();
        if (list == null || list.Count == 0)
        {
            return;
        }

        _repository.UpdateExecutionStates(list);
    }

    public void UpdateSuperSeeding(int torrentId, bool superSeeding)
    {
        _repository.UpdateSuperSeeding(torrentId, superSeeding);
    }

    public Torrent UpdateUserFields(int id, Torrent updates)
    {
        var existing = _repository.Get(id);
        if (existing == null)
        {
            return null;
        }

        var originalStatus = existing.Status;
        existing.ApplyUserFields(updates);
        _repository.UpdateUserColumns(existing);
        if (existing.Status != originalStatus)
        {
            _repository.UpdateExecutionStates(new[]
            {
                new TorrentExecutionWrite
                {
                    Id = existing.Id,
                    Status = (int)existing.Status,
                    Active = existing.Active,
                    UploadSpeed = existing.UploadSpeed,
                    DownloadSpeed = existing.DownloadSpeed
                }
            });
        }

        PopulatePieceHashes(existing);
        PublishUpdated(existing);
        return existing;
    }

    public Torrent UpdateUserFields(Torrent torrent)
    {
        ArgumentNullException.ThrowIfNull(torrent);
        return UpdateUserFields(torrent.Id, torrent);
    }

    public void Delete(int id, bool deleteFiles = false, bool overrideHnr = false)
    {
        if (_hnrPolicyGate != null && !_hnrPolicyGate.CanDelete(id, overrideHnr))
        {
            _logger.Warn("Refusing to delete torrent {0}: locked by an HnR plugin", id);
            throw new InvalidOperationException("Torrent is locked by an HnR plugin until the tracker H&R list is cleared.");
        }

        _logger.Info("Deleting torrent {0}", id);
        if (deleteFiles)
        {
            _logger.Debug("Ignoring deleteFiles for torrent {0}: Seedarr is a simulator and does not remove payload from SavePath", id);
        }

        var torrent = _repository.Get(id);

        if (torrent != null && !string.IsNullOrWhiteSpace(torrent.InfoHash))
        {
            _fastResumeService?.Value?.DeleteFastResume(torrent.InfoHash);
            _pieceHashesByHash.TryRemove(torrent.InfoHash, out _);
        }

        _eventAggregator.PublishEvent(new TorrentDeletedEvent(id, torrent));
        _torrentFileService?.DeleteByTorrentId(id);
        _trackerEntryService?.DeleteByTorrentId(id);
        (_torrentEventLogService ?? TorrentEventLogService)?.DeleteByTorrentId(id);
        (_torrentEventLogRepository ?? TorrentEventLogRepository)?.DeleteByTorrentId(id);
        (_torrentMediaMetadataRepository ?? TorrentMediaMetadataRepository)?.DeleteByTorrentId(id);
        lock (_sortOrderLock)
        {
            _repository.Delete(id);
            CompactSortOrdersLocked();
        }
        _pieceHashesById.TryRemove(id, out _);

        if (torrent != null)
        {
            _eventAggregator.PublishEvent(new ModelEvent<Torrent>(torrent, ModelAction.Deleted));
        }
    }

    public void DeleteMany(List<int> torrentIds, bool deleteFiles = false, bool overrideHnr = false)
    {
        if (torrentIds == null || torrentIds.Count == 0)
        {
            return;
        }

        var ids = torrentIds.Distinct().ToList();
        if (_hnrPolicyGate != null && !overrideHnr)
        {
            ids = ids.Where(id => _hnrPolicyGate.CanDelete(id)).ToList();
        }

        if (ids.Count == 0)
        {
            return;
        }

        _logger.Info("Deleting {0} torrents", ids.Count);
        if (deleteFiles)
        {
            _logger.Debug("Ignoring deleteFiles for {0} torrents: Seedarr is a simulator and does not remove payload from SavePath", ids.Count);
        }

        var torrents = _repository.GetByIds(ids) ?? new List<Torrent>();
        var torrentMap = torrents.ToDictionary(t => t.Id);

        // Persist the removed state before deleting the active rows. Bulk side effects are
        // intentionally deferred because tracker cleanup can block. Automatic Arr and
        // download-client ingestion uses this state to avoid recreating these torrents while
        // the deferred TorrentDeletedEvent is still in flight.
        if (_downloadHistoryService != null)
        {
            foreach (var torrent in torrents)
            {
                _downloadHistoryService.RecordTorrentRemoved(torrent, "Deleted from active library");
            }
        }

        lock (_sortOrderLock)
        {
            _repository.DeleteMany(ids, deleteFiles);
            CompactSortOrdersLocked();
        }

        foreach (var id in ids)
        {
            torrentMap.TryGetValue(id, out var torrent);
            if (torrent != null && !string.IsNullOrWhiteSpace(torrent.InfoHash))
            {
                _pieceHashesByHash.TryRemove(torrent.InfoHash, out _);
            }

            _pieceHashesById.TryRemove(id, out _);
        }

        ContinueAfterDelete(() => PublishBulkDeletionSideEffects(ids, torrentMap, torrents));
    }

    private void CompactSortOrdersLocked()
    {
        var all = _repository.All()?
            .OrderBy(t => t.SortOrder)
            .ThenBy(t => t.Id)
            .ToList();

        if (all == null || all.Count == 0)
        {
            return;
        }

        var changed = new List<Torrent>();
        for (var i = 0; i < all.Count; i++)
        {
            if (all[i].SortOrder != i)
            {
                all[i].SortOrder = i;
                changed.Add(all[i]);
            }
        }

        if (changed.Count > 0)
        {
            _repository.UpdateSortOrders(changed);
        }
    }

    private void ContinueAfterDelete(Action work)
    {
        if (work == null)
        {
            return;
        }

        var continuation = PostDeleteContinuation;
        if (continuation != null)
        {
            continuation(work);
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                work();
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Post-delete cleanup failed");
            }
        });
    }

    private void PublishBulkDeletionSideEffects(List<int> ids, Dictionary<int, Torrent> torrentMap, List<Torrent> torrents)
    {
        foreach (var id in ids)
        {
            torrentMap.TryGetValue(id, out var torrent);
            if (torrent != null && !string.IsNullOrWhiteSpace(torrent.InfoHash))
            {
                try
                {
                    _fastResumeService?.Value?.DeleteFastResume(torrent.InfoHash);
                }
                catch (Exception ex)
                {
                    _logger.Warn(ex, "Failed to delete fastresume for torrent {0}", id);
                }
            }

            _eventAggregator.PublishEvent(new TorrentDeletedEvent(id, torrent));
        }

        foreach (var torrent in torrents)
        {
            _eventAggregator.PublishEvent(new ModelEvent<Torrent>(torrent, ModelAction.Deleted));
        }
    }

    public Torrent Recheck(int id)
    {
        var torrent = _repository.Get(id);
        if (torrent == null)
        {
            return null;
        }

        if (_torrentRecheckService?.Value != null)
        {
            return _torrentRecheckService.Value.QueueRecheck(id) ?? _torrentRecheckService.Value.Recheck(torrent);
        }

        _logger.Warn(
            "Torrent recheck requested for '{0}' but ITorrentRecheckService is not available; leaving progress unchanged",
            torrent.Name);

        return torrent;
    }

    public void MoveQueue(int id, string position)
    {
        lock (_sortOrderLock)
        {
            var all = _repository.All().OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
            var torrent = all.FirstOrDefault(t => t.Id == id);
            if (torrent == null)
            {
                return;
            }

            var currentIndex = all.IndexOf(torrent);

            _logger.Info("Moving torrent {0} queue position: {1}", torrent.Name, position);

            all.RemoveAt(currentIndex);

            switch (position.ToLowerInvariant())
            {
                case "top":
                    all.Insert(0, torrent);
                    break;
                case "up":
                    var upIndex = Math.Max(0, currentIndex - 1);
                    all.Insert(upIndex, torrent);
                    break;
                case "down":
                    var downIndex = Math.Min(all.Count, currentIndex + 1);
                    all.Insert(downIndex, torrent);
                    break;
                case "bottom":
                    all.Add(torrent);
                    break;
                default:
                    all.Insert(currentIndex, torrent);
                    return;
            }

            var toUpdate = new List<Torrent>();
            for (var i = 0; i < all.Count; i++)
            {
                if (all[i].SortOrder != i)
                {
                    all[i].SortOrder = i;
                    toUpdate.Add(all[i]);
                }
            }

            if (toUpdate.Count > 0)
            {
                _repository.UpdateSortOrders(toUpdate);
            }
        }
    }

    public void BatchMoveQueue(IEnumerable<int> ids, string position)
    {
        if (ids == null || string.IsNullOrWhiteSpace(position))
        {
            return;
        }

        var idSet = ids as ISet<int> ?? new HashSet<int>(ids);
        if (idSet.Count == 0)
        {
            return;
        }

        lock (_sortOrderLock)
        {
            var all = _repository.All().OrderBy(t => t.SortOrder).ThenBy(t => t.Id).ToList();
            if (all.Count == 0)
            {
                return;
            }

            var moving = all.Where(t => idSet.Contains(t.Id)).ToList();
            if (moving.Count == 0)
            {
                return;
            }

            _logger.Info("Batch moving {0} torrents queue position: {1}", moving.Count, position);

            List<Torrent> reordered;
            switch (position.ToLowerInvariant())
            {
                case "top":
                    var remainderTop = all.Where(t => !idSet.Contains(t.Id)).ToList();
                    reordered = new List<Torrent>(all.Count);
                    reordered.AddRange(moving);
                    reordered.AddRange(remainderTop);
                    break;

                case "bottom":
                    var remainderBottom = all.Where(t => !idSet.Contains(t.Id)).ToList();
                    reordered = new List<Torrent>(all.Count);
                    reordered.AddRange(remainderBottom);
                    reordered.AddRange(moving);
                    break;

                case "up":
                    reordered = ShiftQueueUp(all, idSet);
                    break;

                case "down":
                    reordered = ShiftQueueDown(all, idSet);
                    break;

                default:
                    return;
            }

            var changed = new List<Torrent>();
            for (var i = 0; i < reordered.Count; i++)
            {
                if (reordered[i].SortOrder != i)
                {
                    reordered[i].SortOrder = i;
                    changed.Add(reordered[i]);
                }
            }

            if (changed.Count > 0)
            {
                _repository.UpdateSortOrders(changed);
            }
        }
    }

    private static List<Torrent> ShiftQueueUp(List<Torrent> all, ISet<int> idSet)
    {
        var reordered = new List<Torrent>(all);
        for (var i = 0; i < reordered.Count; i++)
        {
            if (idSet.Contains(reordered[i].Id) && i > 0 && !idSet.Contains(reordered[i - 1].Id))
            {
                var temp = reordered[i];
                reordered[i] = reordered[i - 1];
                reordered[i - 1] = temp;
            }
        }

        return reordered;
    }

    private static List<Torrent> ShiftQueueDown(List<Torrent> all, ISet<int> idSet)
    {
        var reordered = new List<Torrent>(all);
        for (var i = reordered.Count - 1; i >= 0; i--)
        {
            if (idSet.Contains(reordered[i].Id) && i < reordered.Count - 1 && !idSet.Contains(reordered[i + 1].Id))
            {
                var temp = reordered[i];
                reordered[i] = reordered[i + 1];
                reordered[i + 1] = temp;
            }
        }

        return reordered;
    }

    public void Handle(VpnKillSwitchTriggeredEvent message)
    {
        var activeTorrents = _repository.All()
            .Where(t => (t.Status == TorrentStatus.Downloading || t.Status == TorrentStatus.Seeding) && !t.IsVpnPaused)
            .ToList();

        if (activeTorrents.Count == 0)
        {
            return;
        }

        var ifaceName = message?.InterfaceName ?? "unknown";
        _logger.Warn("[State Machine] VPN kill switch triggered on interface '{0}': halting {1} active torrents.", ifaceName, activeTorrents.Count);
        var halted = new List<(Torrent Torrent, TorrentStatus OldStatus, string Reason)>(activeTorrents.Count);
        foreach (var torrent in activeTorrents)
        {
            var oldStatus = torrent.Status;
            torrent.Pause();
            torrent.IsVpnPaused = true;
            var reason = $"VPN kill switch triggered on interface '{ifaceName}'";
            _logger.Warn("[State Machine] Torrent #{0} ('{1}') halted by VPN kill switch on interface '{2}'.", torrent.Id, torrent.Name, ifaceName);
            _torrentEventLogService?.Warn(torrent.Id, "State Machine", $"Torrent halted: {reason}");
            halted.Add((torrent, oldStatus, reason));
        }

        _repository.UpdateExecutionStates(activeTorrents.Select(t => ToExecutionWrite(t, setIsVpnPaused: true)));
        foreach (var (torrent, oldStatus, reason) in halted)
        {
            _eventAggregator.PublishEvent(new TorrentStatusChangedEvent(torrent, oldStatus, TorrentStatus.Paused, reason));
            _eventAggregator.PublishEvent(new TorrentPausedEvent(torrent));
            _eventAggregator.PublishEvent(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
            _eventAggregator.PublishEvent(new TorrentUpdatedEvent(torrent));
        }
    }

    public void Handle(VpnInterfaceRestoredEvent message)
    {
        ResumeVpnPausedTorrents();
    }

    public void Handle(VpnRestoredEvent message)
    {
        ResumeVpnPausedTorrents();
    }

    private void ResumeVpnPausedTorrents()
    {
        var pausedTorrents = _repository.All()
            .Where(t => t.IsVpnPaused)
            .ToList();

        if (pausedTorrents.Count == 0)
        {
            return;
        }

        _logger.Info("[State Machine] VPN restored: unpausing {0} VPN-paused torrents.", pausedTorrents.Count);
        var resumed = new List<(Torrent Torrent, TorrentStatus OldStatus)>(pausedTorrents.Count);
        foreach (var torrent in pausedTorrents)
        {
            var oldStatus = torrent.Status;
            torrent.IsVpnPaused = false;
            torrent.Resume();
            const string reason = "VPN interface restored";
            _logger.Info("[State Machine] Torrent #{0} ('{1}') resumed after VPN interface restored.", torrent.Id, torrent.Name);
            _torrentEventLogService?.Info(torrent.Id, "State Machine", $"Torrent resumed: {reason}");
            resumed.Add((torrent, oldStatus));
        }

        _repository.UpdateExecutionStates(pausedTorrents.Select(t => ToExecutionWrite(t, setIsVpnPaused: true)));
        foreach (var (torrent, oldStatus) in resumed)
        {
            _eventAggregator.PublishEvent(new TorrentStatusChangedEvent(torrent, oldStatus, torrent.Status, "VPN interface restored"));
            _eventAggregator.PublishEvent(new TorrentStartedEvent(torrent));
            _eventAggregator.PublishEvent(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
            _eventAggregator.PublishEvent(new TorrentUpdatedEvent(torrent));
        }
    }

    public Torrent Start(int id)
    {
        var torrent = _repository.Get(id);
        if (torrent == null)
        {
            return null;
        }

        var oldStatus = torrent.Status;
        ValidateDiskSpaceForTorrent(torrent);

        var files = _torrentFileService?.GetByTorrentId(torrent.Id) ?? torrent.Files;
        DiskAllocationService?.PreallocateFiles(torrent, files);

        torrent.Resume();
        if (torrent.ErrorMessage != null && torrent.ErrorMessage.StartsWith(EmergencyDiskSpacePausePrefix, StringComparison.OrdinalIgnoreCase))
        {
            torrent.ErrorMessage = null;
        }

        _repository.UpdateExecutionStates(new[] { ToExecutionWrite(torrent) });
        PublishUpdated(torrent);
        var updated = torrent;
        _logger.Info("[State Machine] Torrent #{0} ('{1}') started/resumed (Status: {2} -> {3}).",
            torrent.Id, torrent.Name, oldStatus, torrent.Status);
        _torrentEventLogService?.Info(torrent.Id, "State Machine", $"Torrent started/resumed (Status: {oldStatus} -> {torrent.Status})");
        _eventAggregator.PublishEvent(new TorrentStatusChangedEvent(torrent, oldStatus, torrent.Status, "Torrent started/resumed"));
        if (oldStatus != torrent.Status)
        {
            _eventAggregator.PublishEvent(new TorrentStartedEvent(torrent));
        }

        return updated;
    }

    public Torrent Pause(int id, string reason = null, bool overrideHnr = false)
    {
        var torrent = _repository.Get(id);
        if (torrent == null)
        {
            return null;
        }

        if (!overrideHnr && _hnrPolicyGate != null && !_hnrPolicyGate.CanPause(torrent))
        {
            _logger.Warn("Refusing to pause torrent {0}: locked by an HnR plugin", id);
            throw new InvalidOperationException("Torrent is locked by an HnR plugin until the tracker H&R list is cleared.");
        }

        var oldStatus = torrent.Status;
        _repository.UpdateExecutionStates(new[]
        {
            new TorrentExecutionWrite
            {
                Id = torrent.Id,
                Status = (int)TorrentStatus.Paused,
                Active = false,
                UploadSpeed = 0,
                DownloadSpeed = 0
            }
        });
        torrent.Pause();
        if (!string.IsNullOrEmpty(reason))
        {
            torrent.ErrorMessage = reason;
        }

        PublishUpdated(torrent);
        var updated = torrent;
        var effectiveReason = !string.IsNullOrEmpty(reason) ? reason : "User requested pause";
        _logger.Info("[State Machine] Torrent #{0} ('{1}') pause requested (Status: {2} -> Paused) [Reason: {3}].",
            torrent.Id, torrent.Name, oldStatus, effectiveReason);
        _torrentEventLogService?.Info(torrent.Id, "State Machine", $"Torrent paused: {effectiveReason}");
        _eventAggregator.PublishEvent(new TorrentStatusChangedEvent(torrent, oldStatus, TorrentStatus.Paused, effectiveReason));
        if (oldStatus != TorrentStatus.Paused)
        {
            _eventAggregator.PublishEvent(new TorrentPausedEvent(torrent));
        }

        return updated;
    }

    public void ValidateDiskSpaceForTorrent(Torrent torrent)
    {
        if (torrent == null || DiskSpaceService == null || _configService?.SimulationStorageMode == true)
        {
            return;
        }

        if (torrent.TotalSize <= 0)
        {
            return;
        }

        var remainingBytes = Math.Max(0L, torrent.TotalSize - torrent.Downloaded);
        if (remainingBytes <= 0)
        {
            return;
        }

        var diskInfo = DiskSpaceService.GetDiskSpaceForPath(torrent.SavePath);
        if (diskInfo == null)
        {
            return;
        }

        var requiredSpace = remainingBytes + EmergencyPauseFreeSpaceBufferBytes;
        if (diskInfo.FreeSpace < requiredSpace)
        {
            _logger.Warn(
                "Insufficient disk space on destination volume '{0}' for torrent '{1}'. Required: {2} bytes (including 500MB safety buffer), Available: {3} bytes",
                diskInfo.Path,
                torrent.Name,
                requiredSpace,
                diskInfo.FreeSpace);

            throw new InsufficientDiskSpaceException("Insufficient disk space on destination volume to complete torrent download");
        }
    }

    public void Handle(DiskSpaceCriticalEvent message)
    {
        if (message == null || string.IsNullOrWhiteSpace(message.DrivePath))
        {
            return;
        }

        var activeTorrents = _repository.All()
            .Where(t => t.Status == TorrentStatus.Downloading)
            .ToList();

        if (activeTorrents.Count == 0)
        {
            return;
        }

        var matchingTorrents = activeTorrents
            .Where(t => MatchesVolume(t.SavePath, message.DrivePath))
            .ToList();

        if (matchingTorrents.Count == 0)
        {
            return;
        }

        var reason = EmergencyDiskSpacePausePrefix + message.DrivePath;
        _logger.Warn("[State Machine] Emergency low disk space on volume {0}: pausing {1} active downloading torrents.", message.DrivePath, matchingTorrents.Count);
        var paused = new List<(Torrent Torrent, TorrentStatus OldStatus)>(matchingTorrents.Count);
        foreach (var torrent in matchingTorrents)
        {
            var oldStatus = torrent.Status;
            torrent.Pause();
            torrent.ErrorMessage = reason;
            _logger.Warn("[State Machine] Torrent #{0} ('{1}') auto-paused due to low disk space on volume '{2}'.", torrent.Id, torrent.Name, message.DrivePath);
            _torrentEventLogService?.Warn(torrent.Id, "State Machine", $"Torrent auto-paused: Low disk space on volume '{message.DrivePath}'");
            paused.Add((torrent, oldStatus));
        }

        _repository.UpdateExecutionStates(matchingTorrents.Select(t => ToExecutionWrite(t)));
        foreach (var (torrent, oldStatus) in paused)
        {
            _eventAggregator.PublishEvent(new TorrentStatusChangedEvent(torrent, oldStatus, TorrentStatus.Paused, reason));
            _eventAggregator.PublishEvent(new TorrentPausedEvent(torrent));
            _eventAggregator.PublishEvent(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
            _eventAggregator.PublishEvent(new TorrentUpdatedEvent(torrent));
        }
    }

    public void Handle(DiskSpaceRestoredEvent message)
    {
        if (message == null || string.IsNullOrWhiteSpace(message.DrivePath))
        {
            return;
        }

        var pausedTorrents = _repository.All()
            .Where(t => t.Status == TorrentStatus.Paused &&
                        !string.IsNullOrEmpty(t.ErrorMessage) &&
                        t.ErrorMessage.StartsWith(EmergencyDiskSpacePausePrefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (pausedTorrents.Count == 0)
        {
            return;
        }

        var matchingTorrents = pausedTorrents
            .Where(t => MatchesVolume(t.SavePath, message.DrivePath))
            .ToList();

        if (matchingTorrents.Count == 0)
        {
            return;
        }

        var torrentsToResume = new List<Torrent>();
        foreach (var torrent in matchingTorrents)
        {
            try
            {
                ValidateDiskSpaceForTorrent(torrent);
                torrentsToResume.Add(torrent);
            }
            catch (InsufficientDiskSpaceException)
            {
                _logger.Warn(
                    "[State Machine] Torrent #{0} ('{1}') remains paused after disk space restored on volume '{2}': insufficient free space to complete download.",
                    torrent.Id,
                    torrent.Name,
                    message.DrivePath);
            }
        }

        if (torrentsToResume.Count == 0)
        {
            return;
        }

        _logger.Info("[State Machine] Disk space restored on volume {0}: resuming {1} auto-paused torrents.", message.DrivePath, torrentsToResume.Count);
        foreach (var torrent in torrentsToResume)
        {
            torrent.ErrorMessage = null;
            torrent.Resume();
            _logger.Info("[State Machine] Torrent #{0} ('{1}') auto-resumed: disk space restored on volume '{2}'.", torrent.Id, torrent.Name, message.DrivePath);
            _torrentEventLogService?.Info(torrent.Id, "State Machine", $"Torrent auto-resumed: Disk space restored on volume '{message.DrivePath}'");
        }

        _repository.UpdateExecutionStates(torrentsToResume.Select(t => ToExecutionWrite(t)));
        foreach (var torrent in torrentsToResume)
        {
            _eventAggregator.PublishEvent(new TorrentStatusChangedEvent(torrent, TorrentStatus.Paused, torrent.Status, $"Disk space restored on volume '{message.DrivePath}'"));
            _eventAggregator.PublishEvent(new TorrentStartedEvent(torrent));
            _eventAggregator.PublishEvent(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
            _eventAggregator.PublishEvent(new TorrentUpdatedEvent(torrent));
        }
    }

    private void PublishUpdated(Torrent torrent)
    {
        if (torrent == null)
        {
            return;
        }

        _eventAggregator.PublishEvent(new ModelEvent<Torrent>(torrent, ModelAction.Updated));
        _eventAggregator.PublishEvent(new TorrentUpdatedEvent(torrent));
    }

    private static TorrentExecutionWrite ToExecutionWrite(Torrent torrent, bool setIsVpnPaused = false)
    {
        return new TorrentExecutionWrite
        {
            Id = torrent.Id,
            Status = (int)torrent.Status,
            Active = torrent.Active,
            UploadSpeed = torrent.UploadSpeed,
            DownloadSpeed = torrent.DownloadSpeed,
            SetIsVpnPaused = setIsVpnPaused ? 1 : 0,
            IsVpnPaused = torrent.IsVpnPaused
        };
    }

    private bool MatchesVolume(string savePath, string volumePath)
    {
        if (string.IsNullOrWhiteSpace(volumePath))
        {
            return false;
        }

        if (DiskSpaceService != null)
        {
            try
            {
                var diskInfo = DiskSpaceService.GetDiskSpaceForPath(savePath);
                if (diskInfo != null && !string.IsNullOrWhiteSpace(diskInfo.Path))
                {
                    if (string.Equals(diskInfo.Path, volumePath, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Trace(ex, "Failed to match volume via DiskSpaceService for path {0}", savePath);
            }
        }

        return IsPathPrefixOf(savePath, volumePath);
    }

    private static bool IsPathPrefixOf(string path, string volumePath)
    {
        if (string.IsNullOrWhiteSpace(volumePath))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(path))
        {
            return volumePath == "/" || volumePath.StartsWith("C:", StringComparison.OrdinalIgnoreCase);
        }

        string normPath;
        try
        {
            normPath = Path.GetFullPath(path).Replace('\\', '/');
        }
        catch
        {
            normPath = path.Replace('\\', '/');
        }

        string normVol;
        try
        {
            normVol = Path.GetFullPath(volumePath).Replace('\\', '/');
        }
        catch
        {
            normVol = volumePath.Replace('\\', '/');
        }

        if (!normPath.EndsWith('/'))
        {
            normPath += "/";
        }

        if (!normVol.EndsWith('/'))
        {
            normVol += "/";
        }

        return normPath.StartsWith(normVol, StringComparison.OrdinalIgnoreCase);
    }
}
