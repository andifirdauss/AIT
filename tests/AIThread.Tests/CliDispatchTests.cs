using AIThread.Common.Localization;
using AIThread.UI.Hosting;

namespace AIThread.Tests;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public class CliDispatchTests
{
    [Theory]
    [InlineData("version")]
    [InlineData("--version")]
    [InlineData("-v")]
    [InlineData("help")]
    [InlineData("--help")]
    [InlineData("-h")]
    public void Information_never_selects_a_host_or_menu(string arg)
    {
        using var language = Lang.Use("en");
        var result = Cli.Classify([arg], false);
        Assert.Null(result.Command);
        Assert.Equal(0, result.ExitCode);
        if (arg.Contains('v')) Assert.Equal($"AIT {Cli.Version}", result.Message);
        else Assert.Contains("--version", result.Message);
    }

    [Theory]
    [InlineData("salahketik")]
    [InlineData("--versoin")]
    [InlineData("serve --version")]
    [InlineData("--version serve")]
    [InlineData("tray --opne")]
    [InlineData("serve --port 0")]
    [InlineData("serve --start")]
    [InlineData("--urls")]
    [InlineData("--urls --help")]
    [InlineData("--urls=http://localhost:5225 --bad")]
    [InlineData("--urls=not-a-url")]
    [InlineData("--environment=Production typo")]
    [InlineData("--environment=")]
    [InlineData("setup auto --unknown")]
    [InlineData("task")]
    [InlineData("task add")]
    [InlineData("task add ")]
    [InlineData("task add one two")]
    [InlineData("task list")]
    public void Invalid_invocation_never_reaches_a_command(string line)
    {
        var result = Cli.Classify(line.Split(' '), true);
        Assert.Equal(2, result.ExitCode);
        Assert.Null(result.Command);
        Assert.Contains("--help", result.Message);
    }

    [Theory]
    [InlineData("Follow up tomorrow")]
    [InlineData("--json")]
    public void Task_add_dispatches_one_literal_message(string message)
    {
        var result = Cli.Classify(["task", "add", message, "--port", "6000"], false);
        Assert.Equal("task", result.Command);
        Assert.Equal(6000, result.Options!.Port);
        Assert.Equal(message, result.Options.Rest[1]);
    }

    [Fact]
    public void Explicit_startup_and_prompt_arguments_still_work()
    {
        Assert.Equal("menu", Cli.Classify([], true).Command);
        Assert.Equal("plain", Cli.Classify([], false).Command);
        Assert.Equal("plain", Cli.Classify(["--urls", "http://localhost:6000", "--environment=Development"], true).Command);
        Assert.Equal("plain", Cli.Classify(["--urls=http://*:6000;https://localhost:6001"], false).Command);
        Assert.Equal("serve", Cli.Classify(["serve"], true).Command);
        Assert.Equal(6000, Cli.Classify(["tray", "--port", "6000", "--open"], false).Options!.Port);
        Assert.Equal("--version", Cli.Classify(["chat", "-p", "--version"], false).Options!.Prompt);
        Assert.Equal("-", Cli.Classify(["chat", "-p", "-", "--detach", "--json"], false).Options!.Prompt);
    }
}
