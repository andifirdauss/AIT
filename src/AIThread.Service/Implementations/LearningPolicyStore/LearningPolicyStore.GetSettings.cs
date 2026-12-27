using AIThread.Common.DTOs;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class LearningPolicyStore
{
    public LearningSettings GetSettings(Guid? projectId)
    {
        if (!File.Exists(PathName)) return new(Default, Default, false, projectId.HasValue);
        return Run(projectId, "SELECT Project, Policy FROM Policies WHERE Project IN ('', $project)", command =>
        {
            using var reader = command.ExecuteReader();
            LearningPolicy? global = null, local = null;
            while (reader.Read())
            {
                var policy = ReadPolicy(reader.GetString(1));
                if (reader.GetString(0).Length == 0) global = policy;
                else local = policy;
            }
            return new LearningSettings(local ?? global ?? Default, global ?? Default, local != null,
                projectId.HasValue && global == null && local == null);
        });
    }
}
