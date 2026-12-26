using System.Text.RegularExpressions;

namespace AIThread.Tests;

/// <summary>
/// Deterministic contract checks for the Basic onboarding flow.
/// The test project has no browser harness; these checks pin the state-machine
/// boundaries that must remain stable when the page is refactored.
/// </summary>
public sealed class BasicOnboardingMatrixTests
{
    private static readonly string UiRoot = FindUiRoot();
    private static readonly string Script = File.ReadAllText(Path.Combine(UiRoot, "wwwroot", "js", "pages", "basic.js"));
    private static readonly string View = File.ReadAllText(Path.Combine(UiRoot, "Views", "Home", "Basic.cshtml"));
    private static readonly string Css = File.ReadAllText(Path.Combine(UiRoot, "wwwroot", "css", "basic.css"));

    [Fact]
    public void Language_and_workflow_choices_are_persisted_as_basic_state()
    {
        Assert.Contains("const key = 'aithread.basic'", Script);
        Assert.Contains("localStorage.getItem(key)", Script);
        Assert.Contains("localStorage.setItem(key, JSON.stringify(state))", Script);
        Assert.Contains("data-language=\"id\"", View);
        Assert.Contains("data-language=\"en\"", View);
        Assert.Contains("data-path=\"desktop\"", View);
        Assert.Contains("data-path=\"cli\"", View);
        Assert.Contains("remember({ path: button.dataset.path })", Script);
    }

    [Fact]
    public void Local_memory_and_offline_replica_are_available_without_live_connections()
    {
        Assert.Contains("function storageInfo(storage)", Script);
        Assert.Contains("status.connected || status.localReplica", Script);
        Assert.Contains("provider === 'Sqlite'", Script);
        Assert.Contains("document.body.dataset", Script);
        Assert.Contains("Salinan lokal tersedia saat offline.", Script);
        Assert.Contains("A local copy is available offline.", Script);
        Assert.Contains("Use local storage", Script);
        Assert.Contains("copyExistingData: true", Script);
    }

    [Fact]
    public void Failed_setup_load_exposes_a_retry_that_reenters_the_same_step()
    {
        Assert.Contains("catch (error)", Script);
        Assert.Contains("showError(error, () => go(name))", Script);
        Assert.Contains("button.onclick = retry", Script);
        Assert.Contains("Coba lagi", Script);
        Assert.Contains("Try again", Script);
    }

    [Fact]
    public void Desktop_and_cli_workflows_have_distinct_setup_matrices()
    {
        Assert.Contains("const order = () => ['profile', 'project', 'memory', ...(state.path === 'cli' ? ['router', 'model', 'cli'] : ['desktop'])]", Script);
        Assert.Contains("path === 'cli' ? basicCli.status(state) : null", Script);
        Assert.Contains("const hub = path === 'desktop'", Script);
        Assert.Contains("if (!cli) ready.desktop", Script);
        Assert.Contains("state.path === 'cli' ? '9router + CLI'", Script);
        Assert.Contains("t('Memori untuk AI desktop', 'Memory for desktop AI')", Script);
    }

    [Fact]
    public void Basic_layout_has_explicit_mobile_breakpoints_covering_320px()
    {
        Assert.Contains("@media (max-width: 760px)", Css);
        Assert.Contains("@media (max-width: 360px)", Css);
        Assert.Contains(".basic-brand span { display: none; }", Css);
        Assert.Contains(".step-card strong { font-size: 1.04rem; }", Css);
        Assert.Contains("#setup .step-header p { display: none; }", Css);

        // Keep the smallest supported breakpoint at or above a 320px viewport.
        var match = Regex.Match(Css, @"@media \(max-width: (?<width>\d+)px\)\s*\{");
        Assert.True(match.Success);
        Assert.True(int.Parse(match.Groups["width"].Value) >= 320);
    }

    private static string FindUiRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "AIThread.UI");
            if (File.Exists(Path.Combine(candidate, "AIThread.UI.csproj"))) return candidate;
        }

        throw new DirectoryNotFoundException("Could not locate src/AIThread.UI from the test output directory.");
    }
}
