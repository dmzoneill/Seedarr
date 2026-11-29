using System;
using System.Collections.Generic;
using System.Linq;

namespace NzbDrone.Core.Hnr;

public interface IHnrPluginRegistry
{
    IReadOnlyList<IHnrPlugin> GetAll();
    IHnrPlugin Get(string pluginId);
    IHnrPlugin FindByHost(string announceHostOrUrl);
}

public class HnrPluginRegistry : IHnrPluginRegistry
{
    private readonly IReadOnlyList<IHnrPlugin> _plugins;

    public HnrPluginRegistry(IEnumerable<IHnrPlugin> plugins = null)
    {
        _plugins = plugins?.Where(p => p != null).ToList() ?? new List<IHnrPlugin>();
    }

    public IReadOnlyList<IHnrPlugin> GetAll()
    {
        return _plugins;
    }

    public IHnrPlugin Get(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId))
        {
            return null;
        }

        return _plugins.FirstOrDefault(p => p.Id.Equals(pluginId, StringComparison.OrdinalIgnoreCase));
    }

    public IHnrPlugin FindByHost(string announceHostOrUrl)
    {
        return _plugins.FirstOrDefault(p => p.MatchesHost(announceHostOrUrl));
    }
}
