using System.Text.Json;
using AIThread.Common.IO;
using AIThread.Service.Desktop;
using AIThread.Service.Interfaces;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

internal static partial class TechnicalChoices
{
    private sealed record Vote(string Value, int Count, Guid Thread);
    private static readonly Lock PreferenceLock = new();
    private static readonly JsonSerializerOptions Json = new() { AllowDuplicateProperties = false };
    private static string FileFor(Guid project, string? directory) =>
        Path.Combine(directory ?? Path.Combine(AppStorage.Root, "smart-questions"), $"{project:N}.json");

    // Free-text answers (including a native client's text that looks like a number) and approvals do not have the
    // exact structured option result. Never look for a choice in a prompt, summary, translated prose or substring.
    internal static void Remember(TechnicalPrompt prompt, PlannerInput input, Guid thread, string answer, ISecretGuard guard,
        CancellationToken token, string? directory = null)
    {
        if (thread != prompt.Thread || !input.CanAsk || input.AnswerOnly || !Enabled(input.Scope)) return;
        for (var i = 0; i < prompt.Options.Length; i++)
        {
            if (answer != PlannerQuestion.OptionAnswer(i + 1, prompt.Options[i])) continue;
            if (Inspect(input, prompt.Kind, prompt.File, guard, token) is not { } current || current.Stamp != prompt.Stamp
                || current.Key != prompt.Key || !current.Values.Contains(prompt.Values[i])) return;
            lock (PreferenceLock)
            {
                var state = Load(input.Project.ProjectId, directory);
                if (state is null) return;
                var value = prompt.Values[i];
                var prior = state.GetValueOrDefault(current.Key);
                if (prior?.Thread == thread) return;
                var count = prior?.Value == value ? 2 : 1;
                if (prior is null && state.Count == 256) state.Remove(state.Keys.First());
                state[current.Key] = new(value, count, thread);
                var path = FileFor(input.Project.ProjectId, directory);
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    DesktopStore.CheckPath(path);
                    var temp = path + $".{Guid.NewGuid():N}.tmp";
                    try
                    {
                        using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                            JsonSerializer.Serialize(stream, state, Json);
                        File.Move(temp, path, overwrite: true);
                    }
                    finally { File.Delete(temp); }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or AppValidationException)
                {
                    // An unavailable local preference store must not prevent the developer's answer from being used.
                }
            }
            return;
        }
    }

    private static Dictionary<string, Vote>? Load(Guid project, string? directory)
    {
        var path = FileFor(project, directory);
        try
        {
            DesktopStore.CheckPath(path);
            if (!File.Exists(path)) return [];
            if (ReadSmall(path) is not { } text || JsonSerializer.Deserialize<Dictionary<string, Vote>>(text, Json) is not { Count: <= 256 } state) return null;
            foreach (var (key, vote) in state)
                if (key.Length != 64 || !key.All(char.IsAsciiHexDigit) || vote is not { Count: 1 or 2 } || vote.Thread == Guid.Empty
                    || !Cases.Contains(vote.Value) && !Bodies.Contains(vote.Value)) return null;
            return state;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or AppValidationException or System.Text.DecoderFallbackException)
        {
            return null;
        }
    }
}
