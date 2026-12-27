using AIThread.Common.DTOs;
using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class LearningPolicyStore
{
    public IReadOnlyDictionary<Guid, LearningPolicy> GetAll()
    {
        var policies = new Dictionary<Guid, LearningPolicy> { [Guid.Empty] = Default };
        if (!File.Exists(PathName)) return policies;
        return Run(null, "SELECT Project, Policy FROM Policies", command =>
        {
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var key = reader.GetString(0);
                var id = Guid.Empty;
                if (key.Length > 0 && (!Guid.TryParseExact(key, "N", out id) || id == Guid.Empty))
                    throw new AppValidationException(Lang.T("ID proyek di kebijakan pembelajaran tidak valid.", "Invalid project ID in learning settings."));
                policies[id] = ReadPolicy(reader.GetString(1));
            }
            return policies;
        });
    }
}
