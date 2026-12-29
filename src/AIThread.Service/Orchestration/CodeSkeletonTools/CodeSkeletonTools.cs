using AIThread.Service.Interfaces;
using AIThread.Service.Workspace.Structure;

namespace AIThread.Service.Orchestration;

// Planner tools code_outline and function_calls, and the outline of the files a request names in the planner brief:
// the skeleton of the code (types, members and their line ranges) and the calls the tools node recorded, so the
// planner reads only the lines it needs. Prepared declarations are reused only for matching content; call notes
// and line text still come from the current file and the live call store.
public sealed partial class CodeSkeletonTools(ICodeStructureService structure, IFunctionCallStore store, IFunctionCallQueue queue) : ICodeSkeletonTools
{
    private const int MaxOutputChars = 24_000;
    private const int MaxFolderFiles = 300;
    private const int MaxFunctionsListed = 12;
    private const int MaxClassFiles = 6;
    private const int MaxClassMatches = 40;
    private const int MaxOverloads = 5;
    private const int MaxCallers = 40;

    private sealed record OutlinedFile(string Language, string[] Lines, FileOutline Outline);
}
