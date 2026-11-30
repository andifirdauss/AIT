using AIThread.Service.Workspace;
using Xunit;

namespace AIThread.Tests;

public sealed class TreeSitterSymbolTests : IDisposable
{
    private readonly TempWorkspace _workspace = new();

    public void Dispose() => _workspace.Dispose();

    [Fact]
    public void Finds_qualified_object_method_and_window_assignment()
    {
        _workspace.Write("app.js", "const Grid = {\n  load: function () {}\n};\nwindow.refresh = () => {};\n");
        var search = new SymbolSearch(new WorkspaceScope(_workspace.Root));
        Assert.Contains("app.js:2: method", search.FindSymbol("Grid.load"));
        Assert.Contains("app.js:4: function", search.FindSymbol("window.refresh"));
    }

    [Fact]
    public void Pilot_finds_ambient_method_signature()
    {
        _workspace.Write("grid.d.ts", "declare class Grid {\n  load(id: number): void;\n}\n");
        var scope = new WorkspaceScope(_workspace.Root);
        Assert.Contains("grid.d.ts:2: method", new SymbolSearch(scope, typescriptPilot: true).FindSymbol("Grid.load"));
    }
}
