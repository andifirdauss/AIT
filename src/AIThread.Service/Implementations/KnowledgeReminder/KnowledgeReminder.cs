using AIThread.Common.IO;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeReminder(TimeProvider clock, string? stateDirectory = null) : IKnowledgeReminder
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromHours(8);
    private readonly string _directory = stateDirectory ?? Path.Combine(AppStorage.Root, "scan-center");
}
