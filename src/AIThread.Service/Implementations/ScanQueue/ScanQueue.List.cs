using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue
{
    public IReadOnlyList<ScanJobDto> List()
    {
        lock (_gate) return _jobs.Select(j => Describe(j.Status)).ToArray();
    }
}
