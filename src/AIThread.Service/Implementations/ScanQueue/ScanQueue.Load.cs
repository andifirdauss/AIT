using System.Text.Json;
using AIThread.Common.DTOs;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.Implementations;

public sealed partial class ScanQueue
{
    private static List<Job> Load(string directory, ILogger logger)
    {
        var path = Path.Combine(directory, "jobs.json");
        if (!File.Exists(path)) return [];
        try
        {
            using var input = File.OpenRead(path);
            var jobs = new List<Job>();
            var projects = new HashSet<Guid>();
            var ids = new HashSet<Guid>();
            foreach (var status in JsonSerializer.Deserialize<ScanJobDto?[]>(input) ?? [])
            {
                if (status is null || status.ProjectId == Guid.Empty || status.Id == Guid.Empty || status.Mode is not ("quick" or "deep")
                    || status.State is not ("queued" or "running" or "stopping" or "completed" or "failed" or "stopped")
                    || projects.Contains(status.ProjectId) || !ids.Add(status.Id)) continue;
                projects.Add(status.ProjectId);
                // Never restore consent to spend model tokens or trust an error message from disk.
                var state = status.State is "queued" or "running" or "stopping" ? "stopped" : status.State;
                jobs.Add(new Job(status with { State = state, Message = null }));
            }
            return jobs;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            logger.LogWarning("Could not load local scan history ({ErrorType}).", ex.GetType().Name);
            return [];
        }
    }
}
