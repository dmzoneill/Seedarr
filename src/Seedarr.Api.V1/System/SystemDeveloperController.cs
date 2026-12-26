using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using NLog;
using NzbDrone.Common.EnvironmentInfo;
using NzbDrone.Core.Authentication;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Datastore;
using NzbDrone.Core.Developer;
using NzbDrone.Core.Developer.GitHub;
using NzbDrone.Core.Developer.Quality;
using NzbDrone.Core.Developer.Uml;
using NzbDrone.Core.Mcp;
using NzbDrone.Core.Messaging.Commands;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Simulation.ClientBehavior;
using NzbDrone.Core.Telemetry;
using Seedarr.Http;

namespace Seedarr.Api.V1.System;

[V1ApiController("system/developer")]
[Authorize(Policy = Policies.AdminOnly)]
public class SystemDeveloperController : Controller
{
    private const int MinRecentLimit = 1;
    private const int MaxRecentLimit = 5000;

    private static readonly JsonSerializerOptions IndentedJsonOptions = new() { WriteIndented = true };

    private static readonly HashSet<string> BaseCommandProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "Id", "Name", "Message", "Body", "Priority", "Status", "QueuedAt", "StartedAt", "EndedAt",
        "Duration", "Trigger", "SuppressMessages", "SendUpdatesToClient", "CompletionMessage",
        "RequiresDiskAccess", "IsLongRunning", "LastExecutionTime",
    };

    private static readonly HashSet<string> SensitiveKeySubstrings = new(StringComparer.OrdinalIgnoreCase)
    {
        "key", "password", "secret", "token", "credential", "auth", "hash",
    };

    private readonly IDeveloperEventStore _eventStore;
    private readonly IDeveloperHttpTrafficStore _httpTrafficStore;
    private readonly IDeveloperWebhookStore _webhookStore;
    private readonly IManageCommandQueue _commandQueue;
    private readonly ICommandRepository _commandRepository;
    private readonly IConfigService _configService;
    private readonly IConfigFileProvider _configFileProvider;
    private readonly IMainDatabase _mainDatabase;
    private readonly IEventAggregator _eventAggregator;
    private readonly IMcpService _mcpService;
    private readonly IDeveloperUmlService _umlService;
    private readonly IDeveloperGitHubService _gitHubService;
    private readonly IDeveloperQualityService _qualityService;
    private readonly ISystemResourceService _resourceService;
    private readonly IClientProfileFactory _clientProfileFactory;
    private readonly Logger _logger;

    public SystemDeveloperController(
        IDeveloperEventStore eventStore = null,
        IDeveloperHttpTrafficStore httpTrafficStore = null,
        IDeveloperWebhookStore webhookStore = null,
        IManageCommandQueue commandQueue = null,
        ICommandRepository commandRepository = null,
        IConfigService configService = null,
        IConfigFileProvider configFileProvider = null,
        IMainDatabase mainDatabase = null,
        IEventAggregator eventAggregator = null,
        IMcpService mcpService = null,
        IDeveloperUmlService umlService = null,
        IDeveloperGitHubService gitHubService = null,
        IDeveloperQualityService qualityService = null,
        ISystemResourceService resourceService = null,
        IClientProfileFactory clientProfileFactory = null)
    {
        _eventStore = eventStore;
        _httpTrafficStore = httpTrafficStore;
        _webhookStore = webhookStore;
        _commandQueue = commandQueue;
        _commandRepository = commandRepository;
        _configService = configService;
        _configFileProvider = configFileProvider;
        _mainDatabase = mainDatabase;
        _eventAggregator = eventAggregator;
        _mcpService = mcpService;
        _umlService = umlService;
        _gitHubService = gitHubService;
        _qualityService = qualityService;
        _resourceService = resourceService;
        _clientProfileFactory = clientProfileFactory;
        _logger = LogManager.GetCurrentClassLogger();
    }

    // ==========================================
    // 1. EVENT BUS WIRETAP
    // ==========================================

    [HttpGet("events")]
    public ActionResult<DeveloperEventsResponse> GetEvents([FromQuery] int limit = 100, [FromQuery] string search = null)
    {
        if (_eventStore == null)
        {
            return new DeveloperEventsResponse();
        }

        limit = NormalizeRecentLimit(limit);
        var list = _eventStore.GetRecentEvents(limit, search);
        return new DeveloperEventsResponse
        {
            Events = list.Select(e => new DeveloperEventItem
            {
                Id = e.Id,
                TimestampUtc = e.TimestampUtc,
                EventName = e.EventName,
                EventType = e.EventType,
                SourceNamespace = e.SourceNamespace,
                PayloadJson = e.PayloadJson,
            }).ToList(),
            TotalRecorded = list.Count,
        };
    }

    [HttpPost("events/publish")]
    public ActionResult<DeveloperEventItem> PublishSyntheticEvent([FromBody] DeveloperPublishEventRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.EventName))
        {
            return BadRequest("EventName cannot be empty.");
        }

        var payloadJson = string.IsNullOrWhiteSpace(request.PayloadJson) ? "{}" : request.PayloadJson;

        if (!DeveloperSyntheticEventPublisher.TryCreateEvent(request.EventName, payloadJson, out var domainEvent, out var error))
        {
            return BadRequest(error);
        }

        if (_eventAggregator != null)
        {
            _eventAggregator.PublishEvent(domainEvent);
        }
        else
        {
            _eventStore?.RecordEvent(domainEvent);
        }

        var eventType = domainEvent.GetType();
        return Ok(new DeveloperEventItem
        {
            Id = Guid.NewGuid().ToString("N"),
            TimestampUtc = DateTime.UtcNow,
            EventName = eventType.Name,
            EventType = eventType.FullName ?? eventType.Name,
            SourceNamespace = eventType.Namespace ?? string.Empty,
            PayloadJson = payloadJson,
        });
    }

    [HttpDelete("events")]
    public IActionResult ClearEvents()
    {
        _eventStore?.Clear();
        return Ok(new { message = "Developer event store cleared." });
    }

    // ==========================================
    // 2. COMMAND CONSOLE & BACKGROUND TASKS
    // ==========================================

    [HttpGet("commands")]
    public ActionResult<DeveloperCommandsResponse> GetCommands()
    {
        var commandTypes = new List<Type>();
        try
        {
            var assemblies = AppDomain.CurrentDomain.GetAssemblies()
                .Where(a => !a.IsDynamic && (a.FullName?.Contains("Seedarr") == true || a.FullName?.Contains("NzbDrone") == true));

            foreach (var asm in assemblies)
            {
                try
                {
                    var types = asm.GetTypes()
                        .Where(t => typeof(Command).IsAssignableFrom(t) && !t.IsAbstract && t.IsClass);
                    commandTypes.AddRange(types);
                }
                catch
                {
                    // Ignore non-matching modules
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warn(ex, "Error scanning assemblies for commands");
        }

        var descriptors = commandTypes
            .DistinctBy(t => t.Name)
            .OrderBy(t => t.Name)
            .Select(t =>
            {
                var props = t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                    .Where(p => !BaseCommandProperties.Contains(p.Name) && p.CanWrite)
                    .Select(p => new DeveloperCommandProperty
                    {
                        Name = p.Name,
                        Type = Nullable.GetUnderlyingType(p.PropertyType)?.Name ?? p.PropertyType.Name,
                        IsNullable = Nullable.GetUnderlyingType(p.PropertyType) != null || !p.PropertyType.IsValueType,
                        DefaultValue = null,
                    }).ToList();

                return new DeveloperCommandDescriptor
                {
                    Name = t.Name,
                    FullName = t.FullName,
                    Description = FormatCommandDescription(t.Name),
                    Properties = props,
                };
            }).ToList();

        var recentHistory = new List<DeveloperCommandHistoryItem>();
        if (_commandRepository != null)
        {
            try
            {
                var recentModels = _commandRepository.All().OrderByDescending(c => c.Id).Take(50);
                recentHistory = recentModels.Select(m =>
                {
                    var dur = (m.EndedAt ?? DateTime.UtcNow) - (m.StartedAt ?? m.QueuedAt);
                    return new DeveloperCommandHistoryItem
                    {
                        Id = m.Id,
                        Name = m.Name,
                        Status = m.Status.ToString(),
                        QueuedAt = m.QueuedAt,
                        StartedAt = m.StartedAt,
                        EndedAt = m.EndedAt,
                        DurationMs = Math.Round(dur.TotalMilliseconds, 1),
                        Message = m.Message,
                        Trigger = (int)m.Trigger,
                    };
                }).ToList();
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Failed to load recent command history");
            }
        }

        return new DeveloperCommandsResponse
        {
            Commands = descriptors,
            RecentHistory = recentHistory,
        };
    }

    [HttpPost("commands/execute")]
    public ActionResult<DeveloperCommandHistoryItem> ExecuteCommand([FromBody] DeveloperCommandExecuteRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.CommandName))
        {
            return BadRequest("CommandName must be provided.");
        }

        if (_commandQueue == null)
        {
            return StatusCode(503, "Command queue manager is not available.");
        }

        try
        {
            var bodyJson = request.Parameters != null && request.Parameters.Count > 0
                ? JsonSerializer.Serialize(request.Parameters)
                : "{}";

            var model = _commandQueue.PushRaw(request.CommandName, bodyJson, CommandTrigger.Manual);

            return Ok(new DeveloperCommandHistoryItem
            {
                Id = model.Id,
                Name = model.Name,
                Status = model.Status.ToString(),
                QueuedAt = model.QueuedAt,
                StartedAt = model.StartedAt,
                EndedAt = model.EndedAt,
                DurationMs = 0,
                Message = model.Message,
                Trigger = (int)model.Trigger,
            });
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to dispatch command {0}", request.CommandName);
            return BadRequest($"Failed to dispatch command: {ex.Message}");
        }
    }

    // ==========================================
    // 3. HTTP / OUTGOING NETWORK WIRETAP
    // ==========================================

    [HttpGet("network")]
    public ActionResult<DeveloperHttpTrafficResponse> GetHttpTraffic([FromQuery] int limit = 100, [FromQuery] string search = null)
    {
        if (_httpTrafficStore == null)
        {
            return new DeveloperHttpTrafficResponse();
        }

        limit = NormalizeRecentLimit(limit);
        var items = _httpTrafficStore.GetRecent(limit, search);
        return new DeveloperHttpTrafficResponse
        {
            Items = items.Select(t => new DeveloperHttpTrafficItem
            {
                Id = t.Id,
                TimestampUtc = t.TimestampUtc,
                Method = t.Method,
                Url = t.Url,
                Host = t.Host,
                StatusCode = t.StatusCode,
                DurationMs = t.DurationMs,
                IsSuccess = t.IsSuccess,
                TransportEngine = t.TransportEngine,
                RequestHeaders = t.RequestHeaders,
                ResponseHeaders = t.ResponseHeaders,
                ResponseBodyPreview = t.ResponseBodyPreview,
                ErrorMessage = t.ErrorMessage,
            }).ToList(),
            TotalRecorded = items.Count,
        };
    }

    [HttpDelete("network")]
    public IActionResult ClearHttpTraffic()
    {
        _httpTrafficStore?.Clear();
        return Ok(new { message = "Developer HTTP traffic buffer cleared." });
    }

    // ==========================================
    // 4. ARR WEBHOOK SANDBOX & SIMULATOR
    // ==========================================

    [HttpGet("webhooks/templates")]
    [global::System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "ASP.NET Core MVC controller actions cannot be static")]
    public ActionResult<List<DeveloperWebhookTemplate>> GetWebhookTemplates()
    {
        return new List<DeveloperWebhookTemplate>
        {
            new()
            {
                Id = "sonarr-grab",
                Name = "Sonarr Episode Grab",
                Source = "Sonarr",
                EventType = "Grab",
                Description = "Dispatched when Sonarr sends a release to the download client.",
                PayloadJson = JsonSerializer.Serialize(new
                {
                    eventType = "Grab",
                    series = new { id = 42, title = "Breaking Bad", tvdbId = 81189, imdbId = "tt0903747", path = "/series/Breaking Bad" },
                    episodes = new[] { new { id = 101, episodeNumber = 1, seasonNumber = 1, title = "Pilot" } },
                    release = new { releaseTitle = "Breaking.Bad.S01E01.1080p.BluRay.x264-ROVERS", indexer = "Prowlarr", size = 1532918272 },
                    downloadClient = "Seedarr",
                    downloadId = "7a8b9c0d1e2f3a4b5c6d7e8f9a0b1c2d3e4f5a6b",
                }, IndentedJsonOptions),
            },
            new()
            {
                Id = "radarr-grab",
                Name = "Radarr Movie Grab",
                Source = "Radarr",
                EventType = "Grab",
                Description = "Dispatched when Radarr grabs a movie torrent.",
                PayloadJson = JsonSerializer.Serialize(new
                {
                    eventType = "Grab",
                    movie = new { id = 77, title = "Inception", year = 2010, tmdbId = 27205, imdbId = "tt1375666" },
                    release = new { releaseTitle = "Inception.2010.1080p.BluRay.x264.DTS-WiKi", indexer = "Prowlarr", size = 12884901888L },
                    downloadClient = "Seedarr",
                    downloadId = "8b9c0d1e2f3a4b5c6d7e8f9a0b1c2d3e4f5a6b7c",
                }, IndentedJsonOptions),
            },
        };
    }

    [HttpGet("webhooks/history")]
    public ActionResult<List<DeveloperWebhookHistoryItem>> GetWebhookHistory([FromQuery] int limit = 50)
    {
        if (_webhookStore == null)
        {
            return new List<DeveloperWebhookHistoryItem>();
        }

        limit = NormalizeRecentLimit(limit);
        var items = _webhookStore.GetRecent(limit);
        return items.Select(w => new DeveloperWebhookHistoryItem
        {
            Id = w.Id,
            TimestampUtc = w.TimestampUtc,
            Source = w.Source,
            EventType = w.EventType,
            SourceIp = w.SourceIp,
            UserAgent = w.UserAgent,
            StatusCode = w.StatusCode,
            RawPayload = w.RawPayload,
            ResultMessage = w.ResultMessage,
            Success = w.Success,
        }).ToList();
    }

    [HttpPost("webhooks/simulate")]
    public ActionResult<DeveloperWebhookSimulateResponse> SimulateWebhook([FromBody] DeveloperWebhookSimulateRequest request)
    {
        if (request == null || string.IsNullOrWhiteSpace(request.PayloadJson))
        {
            return BadRequest("PayloadJson cannot be empty.");
        }

        var sw = Stopwatch.StartNew();
        var logs = new List<string>();

        try
        {
            logs.Add($"[Simulator] Parsing inbound payload for EventType='{request.EventType}'...");
            using var doc = JsonDocument.Parse(request.PayloadJson);
            var root = doc.RootElement;

            var detectedEvent = request.EventType;
            if (root.TryGetProperty("eventType", out var evProp))
            {
                detectedEvent = evProp.GetString() ?? detectedEvent;
            }

            logs.Add($"[Simulator] Detected EventType: {detectedEvent}");

            sw.Stop();
            logs.Add($"[Simulator] Simulated execution completed successfully in {sw.Elapsed.TotalMilliseconds:F2}ms.");

            _webhookStore?.Record(
                "Simulator",
                detectedEvent,
                "127.0.0.1",
                "Seedarr-Developer-Sandbox/1.0",
                200,
                request.PayloadJson,
                $"Successfully processed {detectedEvent} simulation",
                true);

            return Ok(new DeveloperWebhookSimulateResponse
            {
                Success = true,
                StatusCode = 200,
                Message = $"Webhook '{detectedEvent}' simulation parsed and verified successfully.",
                ExecutionTimeMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                TraceLogs = logs,
            });
        }
        catch (JsonException jex)
        {
            sw.Stop();
            logs.Add($"[Simulator] JSON Syntax Error: {jex.Message}");
            return BadRequest(new DeveloperWebhookSimulateResponse
            {
                Success = false,
                StatusCode = 400,
                Message = $"Invalid JSON payload: {jex.Message}",
                ExecutionTimeMs = Math.Round(sw.Elapsed.TotalMilliseconds, 2),
                TraceLogs = logs,
            });
        }
    }

    // ==========================================
    // 5. CONFIGURATION & ENVIRONMENT MATRIX
    // ==========================================

    [HttpGet("config")]
    public ActionResult<DeveloperConfigResponse> GetConfiguration([FromQuery] bool unmask = false)
    {
        var entries = new List<DeveloperConfigEntry>();

        if (_mainDatabase != null)
        {
            try
            {
                using var conn = _mainDatabase.OpenConnection();
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT Key, Value FROM Config ORDER BY Key;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var k = reader.GetString(0);
                    var v = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                    var isSecret = IsSensitiveKey(k);
                    entries.Add(new DeveloperConfigEntry
                    {
                        Key = k,
                        Value = isSecret && !unmask ? MaskSecret(v) : v,
                        Source = "Database",
                        IsSecret = isSecret,
                    });
                }
            }
            catch (Exception ex)
            {
                _logger.Warn(ex, "Failed to read Config table for developer view");
            }
        }

        var envVars = new Dictionary<string, string>();
        foreach (DictionaryEntry de in Environment.GetEnvironmentVariables())
        {
            var k = de.Key?.ToString() ?? string.Empty;
            var v = de.Value?.ToString() ?? string.Empty;
            if (k.StartsWith("SEEDARR", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("LEECHARR", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("DOTNET", StringComparison.OrdinalIgnoreCase) ||
                k.StartsWith("ASPNETCORE", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("PUID", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("PGID", StringComparison.OrdinalIgnoreCase) ||
                k.Equals("TZ", StringComparison.OrdinalIgnoreCase))
            {
                var isSecret = IsSensitiveKey(k);
                envVars[k] = isSecret && !unmask ? MaskSecret(v) : v;
            }
        }

        var appData = Environment.GetEnvironmentVariable("SEEDARR__APP_DATA") ?? "/config";
        var tempDirectory = Path.Combine(appData, "temp");
        if (!Directory.Exists(tempDirectory))
        {
            try
            {
                Directory.CreateDirectory(tempDirectory);
            }
            catch (Exception ex)
            {
                _logger.Debug(ex, "Could not pre-create developer temp directory: {0}", tempDirectory);
            }
        }

        var proc = Process.GetCurrentProcess();
        var hostEnv = new DeveloperHostEnvironment
        {
            OperatingSystem = global::System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            OsArchitecture = global::System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
            ProcessArchitecture = global::System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            FrameworkDescription = global::System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            HostName = Environment.MachineName,
            ProcessId = proc.Id,
            ProcessStartTimeUtc = proc.StartTime.ToUniversalTime(),
            ProcessUptimeSeconds = Math.Round((DateTime.UtcNow - proc.StartTime.ToUniversalTime()).TotalSeconds, 1),
            WorkingSetBytes = proc.WorkingSet64,
            AppDataDirectory = appData,
            TempDirectory = tempDirectory,
            CurrentDirectory = Directory.GetCurrentDirectory(),
            EnvironmentVariables = envVars,
        };

        return new DeveloperConfigResponse
        {
            Entries = entries.OrderBy(e => e.Key).ToList(),
            Environment = hostEnv,
        };
    }

    // ==========================================
    // 6. SEEDARR SIMULATION LAB
    // ==========================================

    [HttpGet("simulation")]
    public ActionResult<DeveloperSimulationResponse> GetSimulation()
    {
        var profiles = _clientProfileFactory?.All()
            .Select(p => p.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList() ?? new List<string>();

        var mcpTools = _mcpService != null
            ? McpService.GetRegisteredToolNames().ToList()
            : new List<string>();

        if (_resourceService == null)
        {
            return new DeveloperSimulationResponse
            {
                IsRunning = false,
                ActiveAlgorithm = _configService?.UploadDistributionAlgorithm?.ToString() ?? "Equal",
                ClientProfiles = profiles,
                McpEnabled = _mcpService != null,
                McpTools = mcpTools,
            };
        }

        var engine = _resourceService.GetTorrentEngineMetrics();
        return new DeveloperSimulationResponse
        {
            IsRunning = engine.IsRunning,
            ActiveAlgorithm = _configService?.UploadDistributionAlgorithm?.ToString() ?? "Equal",
            ActiveSimulatedTorrents = engine.ActiveTorrents,
            TotalUploadedBytes = engine.TotalDataUploaded,
            TotalDownloadedBytes = engine.TotalDataDownloaded,
            CurrentUploadRateBytesPerSec = engine.TotalUploadSpeed,
            CurrentDownloadRateBytesPerSec = engine.TotalDownloadSpeed,
            ClientProfiles = profiles,
            McpEnabled = _mcpService != null,
            McpTools = mcpTools,
        };
    }

    private static int NormalizeRecentLimit(int limit)
    {
        if (limit < MinRecentLimit)
        {
            return MinRecentLimit;
        }

        if (limit > MaxRecentLimit)
        {
            return MaxRecentLimit;
        }

        return limit;
    }

    private static string FormatCommandDescription(string name)
    {
        if (name.EndsWith("Command", StringComparison.OrdinalIgnoreCase))
        {
            name = name.Substring(0, name.Length - 7);
        }

        return global::System.Text.RegularExpressions.Regex.Replace(name, "([a-z])([A-Z])", "$1 $2", global::System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));
    }

    private static bool IsSensitiveKey(string key)
    {
        return SensitiveKeySubstrings.Any(s => key.Contains(s, StringComparison.OrdinalIgnoreCase));
    }

    private static string MaskSecret(string val)
    {
        if (string.IsNullOrEmpty(val))
        {
            return string.Empty;
        }

        if (val.Length <= 4)
        {
            return "****";
        }

        return string.Concat(val.AsSpan(0, 2), "****", val.AsSpan(val.Length - 2));
    }

    [HttpGet("uml")]
    public ActionResult<DeveloperUmlDiagramResult> GetUmlDiagram(
        [FromQuery] string diagramType = "class",
        [FromQuery] string subsystem = "all",
        [FromQuery] bool includeInterfaces = true,
        [FromQuery] bool includeMethods = true)
    {
        var options = new DeveloperUmlOptions
        {
            DiagramType = diagramType,
            Subsystem = subsystem,
            IncludeInterfaces = includeInterfaces,
            IncludeMethods = includeMethods
        };
        var result = (_umlService ?? new DeveloperUmlService()).GenerateDiagram(options);
        return Ok(result);
    }

    [HttpGet("uml/subsystems")]
    public ActionResult<List<string>> GetUmlSubsystems()
    {
        return Ok((_umlService ?? new DeveloperUmlService()).GetAvailableSubsystems());
    }

    [HttpGet("uml/diagram-types")]
    public ActionResult<List<string>> GetUmlDiagramTypes()
    {
        return Ok((_umlService ?? new DeveloperUmlService()).GetAvailableDiagramTypes());
    }

    [HttpGet("github/pulls")]
    public async Task<ActionResult<DeveloperGitHubListResult<DeveloperPullRequestItem>>> GetPullRequests(
        [FromQuery] string state = "all",
        CancellationToken cancellationToken = default)
    {
        var service = _gitHubService ?? new DeveloperGitHubService();
        var result = await service.GetPullRequestsAsync(state, cancellationToken);
        return Ok(result);
    }

    [HttpGet("github/issues")]
    public async Task<ActionResult<DeveloperGitHubListResult<DeveloperIssueItem>>> GetIssues(
        [FromQuery] string state = "all",
        CancellationToken cancellationToken = default)
    {
        var service = _gitHubService ?? new DeveloperGitHubService();
        var result = await service.GetIssuesAsync(state, cancellationToken);
        return Ok(result);
    }

    [HttpGet("quality")]
    public async Task<ActionResult<DeveloperQualityReport>> GetQualityReport(CancellationToken cancellationToken = default)
    {
        var service = _qualityService ?? new DeveloperQualityService();
        var report = await service.GetQualityReportAsync(cancellationToken);
        return Ok(report);
    }
}

