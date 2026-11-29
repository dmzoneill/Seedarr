using System;
using System.Collections.Generic;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.Hnr;

public interface IHnrPolicyGate
{
    bool IsObligated(int torrentId);
    bool IsObligated(Torrent torrent);
    HashSet<int> GetLockedTorrentIds();
    bool CanStop(Torrent torrent);
    bool CanPause(Torrent torrent);
    bool CanDelete(int torrentId, bool overrideHnr = false);
    void InvalidateCache();
}

public class HnrPolicyGate : IHnrPolicyGate
{
    private readonly IHnrObligationRepository _obligationRepository;
    private readonly object _cacheLock = new();
    private HashSet<int> _lockedIds;
    private DateTime _cacheUntil = DateTime.MinValue;

    public HnrPolicyGate(IHnrObligationRepository obligationRepository = null)
    {
        _obligationRepository = obligationRepository;
    }

    public bool IsObligated(int torrentId)
    {
        return torrentId > 0 && GetLockedTorrentIds().Contains(torrentId);
    }

    public bool IsObligated(Torrent torrent)
    {
        return torrent != null && IsObligated(torrent.Id);
    }

    public HashSet<int> GetLockedTorrentIds()
    {
        if (_obligationRepository == null)
        {
            return new HashSet<int>();
        }

        lock (_cacheLock)
        {
            if (_lockedIds != null && DateTime.UtcNow < _cacheUntil)
            {
                return _lockedIds;
            }

            try
            {
                _lockedIds = new HashSet<int>(_obligationRepository.GetLockedTorrentIds());
            }
            catch
            {
                _lockedIds ??= new HashSet<int>();
            }

            _cacheUntil = DateTime.UtcNow.AddSeconds(15);
            return _lockedIds;
        }
    }

    public void InvalidateCache()
    {
        lock (_cacheLock)
        {
            _cacheUntil = DateTime.MinValue;
        }
    }

    public bool CanStop(Torrent torrent)
    {
        return !IsObligated(torrent);
    }

    public bool CanPause(Torrent torrent)
    {
        return !IsObligated(torrent);
    }

    public bool CanDelete(int torrentId, bool overrideHnr = false)
    {
        return overrideHnr || !IsObligated(torrentId);
    }
}
