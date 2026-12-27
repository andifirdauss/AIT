using AIThread.Common.DTOs;

namespace AIThread.Service.Interfaces;

public interface IScanQueue
{
    IReadOnlyList<ScanJobDto> List();
    Task<ScanJobDto> EnqueueAsync(Guid projectId, string mode, CancellationToken cancellationToken);
    Task<IReadOnlyList<ScanJobDto>> EnqueueAsync(Guid[] projectIds, string mode, CancellationToken cancellationToken);
    ScanJobDto Stop(Guid jobId);

    // A single ScanWorker owns execution and shutdown. Request tokens never reach the scanner.
    Task RunNextAsync(CancellationToken stoppingToken);
    void Shutdown();
}
