using AIThread.Common.Entities;
using AIThread.Common.Localization;
using AIThread.Service.Interfaces;
using AIThread.Service.Orchestration;
using Microsoft.Extensions.Logging;

namespace AIThread.Service.UnitTests;

// How one test came back: moved (found in another file), snapshot (its file was written back), method (its method was
// put back into its file), task (an executor puts it back) or regenerate (an executor writes it again from its scenario).
public sealed record UnitTestRestoreItem(string Number, string File, string How, string? Note = null)
{
    public const string Moved = "moved";
    public const string Snapshot = "snapshot";
    public const string Method = "method";
    public const string Task = "task";
    public const string Regenerate = "regenerate";
}

// Only catalog numbers cross into progress history. Never relay a file, branch, snapshot, note or command output.
public sealed record UnitTestRestoreWarning(int[] Uncommitted, int[] WithoutSource)
{
    public string Summary()
    {
        var count = Uncommitted.Length + WithoutSource.Length;
        return Lang.T($"{count} unit test tidak dipulihkan", count == 1 ? "1 unit test not restored" : $"{count} unit tests not restored");
    }

    internal IReadOnlyList<string> History()
    {
        var lines = new List<string> { Summary() };
        if (Uncommitted.Length > 0)
        {
            lines.Add(Lang.T("Tidak ada commit lokal yang memuat test ini.", "No locally known commit contains these tests."));
            Numbers(Uncommitted);
            lines.Add(Lang.T("Periksa salinan asal dan riwayat Git. Tandai usang hanya jika test sengaja dibuang.",
                "Check the original working copy and Git history. Mark tests obsolete only if intentionally removed."));
        }
        if (WithoutSource.Length > 0)
        {
            lines.Add(Lang.T("Tidak ada snapshot yang bisa dipakai atau skenario untuk menulis ulang test.",
                "No usable snapshot or scenario is available to recreate these tests."));
            Numbers(WithoutSource);
            lines.Add(Lang.T("Periksa riwayat Git dan sumber asli sebelum melengkapi skenario di katalog unit test.",
                "Check Git history and the original source before completing the scenario in the unit test catalog."));
        }
        return lines;

        void Numbers(int[] numbers)
        {
            foreach (var group in numbers.Chunk(8)) lines.Add(string.Join(", ", group.Select(UnitTestCase.FormatNumber)));
        }
    }
}

// Absent identifies unavailable catalog entries for test selection. Only their numbers are saved with the warning.
public sealed record UnitTestRestoreResult(IReadOnlyList<UnitTestRestoreItem> Items, IReadOnlyList<PlanTask> Tasks, IReadOnlyList<string> Notes,
    IReadOnlyList<Guid> Absent, UnitTestRestoreWarning? Warning = null)
{
    public static readonly UnitTestRestoreResult None = new([], [], [], []);
}

// Before a thread plans, the tests of the catalog that this repository lacks are put back automatically: they are part
// of the project's standard code. A test no commit here ever held is left out (it lived only in some working tree, with
// the code it tests). Layer 1 tells where the original is in git, layer 2 restores from the snapshot without a model,
// layer 3 has an executor write the test again from its scenario.
public sealed partial class UnitTestRestorer(IUnitTestCatalog catalog, IUnitTestScanner scanner, ILogger<UnitTestRestorer> logger) : IUnitTestRestorer
{
    private static readonly TimeSpan SolutionTimeout = TimeSpan.FromSeconds(60);

    // Lines of an existing test file the executor sees as the style to follow.
    private const int ExampleLines = 120;
}
