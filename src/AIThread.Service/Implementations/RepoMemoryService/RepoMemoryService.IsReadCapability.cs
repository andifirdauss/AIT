using AIThread.Service.Memory;

namespace AIThread.Service.Implementations;

public sealed partial class RepoMemoryService
{
    private static bool IsReadCapability(RepoMemoryFindingState finding, IEnumerable<TechnicalFact> declarations)
    {
        var name = finding.Module;
        var claim = finding.Text;
        var search = claim == $"{name} supports search." || claim == $"{name} mendukung pencarian.";
        var pagination = claim == $"{name} supports pagination." || claim == $"{name} mendukung paginasi.";
        if (!search && !pagination || TechnicalMemory.IsSensitive(name)) return false;
        foreach (var fact in declarations)
        {
            var signature = fact.Text;
            var dot = signature.IndexOf('.');
            if (dot < 1) continue;
            var owner = signature[..dot];
            if (owner != name && owner != name + "Service" && owner != name + "Controller" && owner != name + "Repository") continue;
            var method = signature[(dot + 1)..];
            if (search && (method.StartsWith("Search(", StringComparison.Ordinal) || method.StartsWith("SearchAsync(", StringComparison.Ordinal))) return true;
            if (pagination && (method.StartsWith("List(", StringComparison.Ordinal) || method.StartsWith("ListAsync(", StringComparison.Ordinal))
                && method.Contains("int page, int pageSize", StringComparison.Ordinal)) return true;
        }
        return false;
    }
}
