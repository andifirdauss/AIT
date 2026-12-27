namespace AIThread.Service.Implementations;

public sealed partial class LearningPolicyStore
{
    public void Reset(Guid projectId)
    {
        if (File.Exists(PathName))
            Run(projectId, "DELETE FROM Policies WHERE Project = $project", command => command.ExecuteNonQuery());
    }
}
