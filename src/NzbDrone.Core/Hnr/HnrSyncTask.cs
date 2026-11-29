using System;
using System.Threading;
using NLog;
using NzbDrone.Core.Jobs;

namespace NzbDrone.Core.Hnr;

public class HnrSyncTask : IScheduledTask
{
    private readonly IHnrCoordinator _coordinator;
    private readonly Logger _logger;

    public int DefaultInterval => 45;

    public HnrSyncTask(IHnrCoordinator coordinator)
    {
        _coordinator = coordinator;
        _logger = LogManager.GetCurrentClassLogger();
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
