using System.Collections.Generic;
using System.Linq;
using Dapper;
using NzbDrone.Core.Datastore;

namespace NzbDrone.Core.Hnr;

public interface IHnrObligationRepository : IBasicRepository<HnrObligation>
{
    List<HnrObligation> GetActive();
    List<HnrObligation> GetByPluginId(string pluginId);
    HnrObligation GetByPluginAndTorrentId(string pluginId, int torrentId);
    HnrObligation GetByTorrentId(int torrentId);
    HnrObligation GetByPluginAndExternalId(string pluginId, string externalId);
    List<int> GetLockedTorrentIds();
}

public class HnrObligationRepository : BasicRepository<HnrObligation>, IHnrObligationRepository
{
    public HnrObligationRepository(IDatabase database)
        : base(database)
    {
    }

    public List<HnrObligation> GetActive()
    {
        return QueryWithRetry(connection =>
            connection.Query<HnrObligation>(
                $"SELECT * FROM \"{_table}\" WHERE \"Ignored\" = @Ignored AND \"State\" <> @Released",
                new { Ignored = false, Released = (int)HnrObligationState.Released }).ToList());
    }

    public List<HnrObligation> GetByPluginId(string pluginId)
    {
        return QueryWithRetry(connection =>
            connection.Query<HnrObligation>(
                $"SELECT * FROM \"{_table}\" WHERE \"PluginId\" = @PluginId",
                new { PluginId = pluginId }).ToList());
    }

    public HnrObligation GetByTorrentId(int torrentId)
    {
        return QueryWithRetry(connection =>
            connection.Query<HnrObligation>(
                    $"SELECT * FROM \"{_table}\" WHERE \"TorrentId\" = @TorrentId AND \"Ignored\" = @Ignored AND \"State\" <> @Released LIMIT 1",
                    new { TorrentId = torrentId, Ignored = false, Released = (int)HnrObligationState.Released })
                .FirstOrDefault());
    }

    public HnrObligation GetByPluginAndTorrentId(string pluginId, int torrentId)
    {
        return QueryWithRetry(connection =>
            connection.Query<HnrObligation>(
                    $"SELECT * FROM \"{_table}\" WHERE \"PluginId\" = @PluginId AND \"TorrentId\" = @TorrentId AND \"Ignored\" = @Ignored AND \"State\" <> @Released LIMIT 1",
                    new { PluginId = pluginId, TorrentId = torrentId, Ignored = false, Released = (int)HnrObligationState.Released })
                .FirstOrDefault());
    }

    public HnrObligation GetByPluginAndExternalId(string pluginId, string externalId)
    {
        if (string.IsNullOrWhiteSpace(pluginId) || string.IsNullOrWhiteSpace(externalId))
        {
            return null;
        }

        return QueryWithRetry(connection =>
            connection.Query<HnrObligation>(
                    $"SELECT * FROM \"{_table}\" WHERE \"PluginId\" = @PluginId AND \"ExternalId\" = @ExternalId LIMIT 1",
                    new { PluginId = pluginId, ExternalId = externalId })
                .FirstOrDefault());
    }

    public List<int> GetLockedTorrentIds()
    {
        return QueryWithRetry(connection =>
            connection.Query<int>(
                $"SELECT \"TorrentId\" FROM \"{_table}\" WHERE \"TorrentId\" IS NOT NULL AND \"Ignored\" = @Ignored AND \"State\" IN @States",
                new
                {
                    Ignored = false,
                    States = new[] { (int)HnrObligationState.Obligated, (int)HnrObligationState.FilesMissing }
                }).ToList());
    }
}
