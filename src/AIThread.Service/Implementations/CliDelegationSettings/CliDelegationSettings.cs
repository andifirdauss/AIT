using AIThread.Common.IO;
using AIThread.Service.Interfaces;

namespace AIThread.Service.Implementations;

public sealed partial class CliDelegationSettings(string? storageRoot = null) : ICliDelegationSettings
{
    // Separate from skill.json: old hooks and CLI commands still write that file.
    private readonly string _path = Path.Combine(storageRoot ?? AppStorage.Root, "cli-delegation.json");
}
