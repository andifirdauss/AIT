using AIThread.Common.Localization;
using AIThread.Service.Models;

namespace AIThread.Service.Implementations;

public sealed partial class KnowledgeHub
{
    private static void RequireClient(State state, string source)
    {
        if (source == "cursor" && state.CursorLinked || source == "claude" && state.ClaudeLinked) return;
        throw new AppValidationException(Lang.T("Aplikasi ini belum dihubungkan ke proyek tersebut.", "This app is not connected to that project."));
    }
}
