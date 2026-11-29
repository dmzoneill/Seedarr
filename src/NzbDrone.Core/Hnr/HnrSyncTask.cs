using System;
using System.Threading;
using System.Threading.Tasks;
using NLog;
using NzbDrone.Core.Jobs;
using NzbDrone.Core.Lifecycle;
using NzbDrone.Core.Messaging.Events;

namespace NzbDrone.Core.Hnr;

public class HnrSyncTask : IScheduledTask, IHandle<ApplicationStartedEvent>
{
    private readonly IHnrCoordinator _coordinator;
    private readonly Logger _logger;

    public int DefaultInterval => 45;

    public HnrSyncTask(IHnrCoordinator coordinator)
    {
        _coordinator = coordinator;
        _logger = LogManager.GetCurrentClassLogger();
    }

    public void Handle(ApplicationStartedEvent message)
    {
        _ = Task.Run(() => Execute(CancellationToken.None));
    }

    public void Execute(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _logger.Info("Starting scheduled HnR plugin sync");

        try
        {
            _coordinator.PollAll();
            _logger.Info("Scheduled HnR plugin sync completed");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Scheduled HnR plugin sync failed");
        }
    }
}
