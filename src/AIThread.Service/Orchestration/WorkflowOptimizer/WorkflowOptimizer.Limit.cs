namespace AIThread.Service.Orchestration;

public sealed partial class WorkflowOptimizer
{
    public int Limit(int maximum)
    {
        lock (_gate)
            return State.Policy.Mode == "auto" ? Math.Clamp(State.Limit ?? State.Policy.Ceiling, 1, Math.Min(maximum, State.Policy.Ceiling)) : maximum;
    }
}
