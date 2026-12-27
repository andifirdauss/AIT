using AIThread.Common.DTOs;
using AIThread.Common.IO;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

// Per registration, never per shared project key. An absent row inherits the machine policy.
public sealed partial class LearningPolicyStore(string? directory = null) : ILearningPolicyStore
{
    private static readonly LearningPolicy Default = new();
    private readonly string _directory = directory ?? Path.Combine(AppStorage.Root, "learning");
    private string PathName => Path.Combine(_directory, "policies.db");
}
