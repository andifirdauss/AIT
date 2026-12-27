using AIThread.Service.CliBackend;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeReviewer
{
    private static string? ModelId(string model)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        var id = model.Trim();
        if (CliModelId.TryParse(id, out var cli)) return cli.Id;
        return id.Equals("unknown", StringComparison.OrdinalIgnoreCase) || CliModelId.IsCli(id) ? null : id;
    }
}
