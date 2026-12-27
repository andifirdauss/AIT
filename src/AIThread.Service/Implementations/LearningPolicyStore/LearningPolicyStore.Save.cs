using System.Text.Json;
using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class LearningPolicyStore
{
    public void Save(Guid? projectId, LearningPolicy policy, bool confirmPublishing = false)
    {
        Validate(policy);
        if (policy.Mode == "automatic" && !confirmPublishing)
            throw new AppValidationException(Lang.T("Setujui penerbitan otomatis terlebih dahulu.", "Confirm automatic publishing first."));
        Run(projectId, """
            INSERT INTO Policies(Project, Policy) VALUES ($project, $policy)
            ON CONFLICT(Project) DO UPDATE SET Policy = excluded.Policy
            """, command =>
        {
            command.Parameters.AddWithValue("$policy", JsonSerializer.Serialize(policy));
            return command.ExecuteNonQuery();
        });
    }
}
