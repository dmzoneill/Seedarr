using System;
using System.Linq;
using Dapper;
using NzbDrone.Core.Datastore;

namespace NzbDrone.Core.Hnr;

public interface IHnrPluginInstanceRepository : IBasicRepository<HnrPluginInstance>
{
    HnrPluginInstance GetByPluginId(string pluginId);
}

public class HnrPluginInstanceRepository : BasicRepository<HnrPluginInstance>, IHnrPluginInstanceRepository
{
    public HnrPluginInstanceRepository(IDatabase database)
        : base(database)
    {
    }

    public HnrPluginInstance GetByPluginId(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return null;
        }

        return QueryWithRetry(connection =>
            connection.Query<HnrPluginInstance>(
                    $"SELECT * FROM \"{_table}\" WHERE \"PluginId\" = @PluginId LIMIT 1",
                    new { PluginId = pluginId })
                .FirstOrDefault());
    }
}
