using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NzbDrone.Core.Authentication;
using NzbDrone.Core.Hnr;
using Seedarr.Http;

namespace Seedarr.Api.V1.Hnr;

[V1ApiController("hnr")]
public class HnrPluginController : ControllerBase
{
    private readonly IHnrPluginRegistry _registry;
    private readonly IHnrPluginInstanceRepository _instances;
    private readonly IHnrCoordinator _coordinator;

    public HnrPluginController(
        IHnrPluginRegistry registry,
        IHnrPluginInstanceRepository instances,
        IHnrCoordinator coordinator)
    {
        _registry = registry;
        _instances = instances;
        _coordinator = coordinator;
    }

    [HttpGet("plugins")]
    [Authorize(Policy = Policies.Reader)]
    public ActionResult<List<HnrPluginCatalogResource>> GetAll()
    {
        var stored = _instances.All().ToDictionary(i => i.PluginId, StringComparer.OrdinalIgnoreCase);
        var resources = _registry.GetAll().Select(plugin =>
        {
            stored.TryGetValue(plugin.Id, out var instance);
            return ToCatalog(plugin, instance);
        }).ToList();
        return Ok(resources);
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

    [HttpGet("queue")]
    [Authorize(Policy = Policies.Reader)]
    public ActionResult<List<HnrQueueItemResource>> Queue()
    {
        var items = _coordinator.GetQueue().Select(o => new HnrQueueItemResource
        {
            Id = o.Id,
            PluginId = o.PluginId,
            Name = o.Name,
            TorrentId = o.TorrentId,
            State = o.StateEnum.ToString(),
            RemainingSeedSeconds = o.RemainingSeedSeconds,
            RemainingLabel = HnrDurationParser.FormatRemaining(o.RemainingSeedSeconds),
            RequiredSeedSeconds = o.RequiredSeedSeconds,
            Ratio = o.Ratio,
            LastActionAt = o.LastActionAt
        }).ToList();
        return Ok(items);
    }

    private static HnrPluginCatalogResource ToCatalog(IHnrPlugin plugin, HnrPluginInstance instance)
    {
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
            CookiePresent = !string.IsNullOrWhiteSpace(instance?.Cookie),
            HasPassword = !string.IsNullOrWhiteSpace(instance?.Password)
        };
    }

    private static HnrPluginDetailResource ToDetail(IHnrPlugin plugin, HnrPluginInstance instance, HnrPollResult poll = null)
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
            }).ToList()
        };
    }
}
