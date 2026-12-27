using System.Text.Json;
using AIThread.Common.DTOs;

namespace AIThread.Service.Implementations;

public sealed partial class LearningPolicyStore
{
    public bool TryEnableBalanced(Guid projectId, bool background)
    {
        // Check both scopes in the insert itself: an old onboarding tab cannot overwrite newer consent.
        return Run(projectId, """
            INSERT INTO Policies(Project, Policy)
            SELECT $project, $policy WHERE NOT EXISTS (SELECT 1 FROM Policies WHERE Project IN ('', $project))
            """, command =>
        {
            command.Parameters.AddWithValue("$policy", JsonSerializer.Serialize(new LearningPolicy("balanced", background)));
            return command.ExecuteNonQuery() == 1;
        });
    }
}
