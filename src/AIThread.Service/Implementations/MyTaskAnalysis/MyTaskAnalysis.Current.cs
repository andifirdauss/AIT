using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class MyTaskAnalysis
{
    public MyTaskDto Current(MyTaskDto task) => pending.TryGetValue(task.Id, out var state)
        ? task with { AnalysisState = state }
        : task;
}
