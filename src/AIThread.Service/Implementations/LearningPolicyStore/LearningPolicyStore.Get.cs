using AIThread.Common.DTOs;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class LearningPolicyStore
{
    public LearningPolicy Get(Guid projectId)
    {
        try { return GetSettings(projectId).Policy; }
        catch (AppValidationException)
        {
            // An unreadable policy must not grant publication, even via an inherited default.
            return new LearningPolicy("observe");
        }
    }
}
