namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    private static PlannerToolOutcome MemoryReadError(InvestigationLog investigation, WikiReadFailure failure, string message)
    {
        investigation.RecordWikiFailure(failure);
        return new PlannerToolOutcome(message, null, true);
    }
}
