using System.Text.RegularExpressions;
using AIThread.Service.Models;

namespace AIThread.Service.Orchestration;

internal enum GitOperation { Status, Fetch, Pull }

internal static partial class RequestText
{
    // Match the entire developer turn, not a command mentioned in history, an example or the first step of an edit.
    // Bare verbs (pull/fetch), arbitrary objects and free-form tails are ambiguous. Keep the normal pipeline for those.
    internal static GitOperation? GitOnly(ThreadRequest request)
    {
        if (request.Images is { Count: > 0 } || request.ReplyFiles is not null || request.Prompt.Length > 400) return null;
        var text = request.Prompt.Trim();
        if (GitStatus().IsMatch(text)) return GitOperation.Status;
        if (GitPull().IsMatch(text)) return GitOperation.Pull;
        if (GitFetch().IsMatch(text)) return GitOperation.Fetch;
        return null;
    }

    private const string GitStart = @"\A(?:(?:tolong|coba|bisa(?:kah)?|mohon|kamu|please|(?:can|could|would) you|jalankan|run) +)*";
    private const string GitEnd = @"(?: +(?:dulu|terlebih dahulu|sekarang|first|now|please|ya))* *[.!?]*\z";
    private const string GitRef = @"(?:main|master|develop|dev|staging|production|env_[a-z0-9_]+|(?:feature|bugfix|hotfix|release|fix)/[a-z0-9_./-]+)";
    private const string GitRemote = @"(?:origin|upstream)(?: +" + GitRef + @")?";
    private const string Branch = @"(?:(?:the |this |my )?(?:current |active )?branch(?:-?nya| ini| saat ini| sekarang| +" + GitRef + @")?)";

    [GeneratedRegex(GitStart + @"(?:(?:cek|periksa|lihat|tampilkan|bagaimana|check|show(?: me)?) +(?:the )?|(?:what is|what['’]s) the )?" +
        @"(?:git status(?: (?:-sb|-s|--short|--branch))*|status git(?:nya)?|status (?:of )?(?:the )?git branch)" + GitEnd, PlanningPattern)]
    private static partial Regex GitStatus();

    [GeneratedRegex(GitStart + @"(?:git pull(?: --ff-only)?(?: +" + GitRemote + @")?" +
        @"|(?:git )?pull +(?:" + Branch + @"|(?:from )?" + GitRemote + @"|" + GitRef + @"|(?:the )?latest changes(?: from (?:the )?(?:current )?branch)?)" +
        @"|ambil (?:pembaruan|perubahan|update)(?: terbaru)? (?:dari )?" + Branch + @")" + GitEnd, PlanningPattern)]
    private static partial Regex GitPull();

    [GeneratedRegex(GitStart + @"(?:git fetch(?: --all)?(?: --prune)?(?: +" + GitRemote + @")?" +
        @"|(?:git )?fetch +(?:" + Branch + @"|(?:from )?" + GitRemote + @"|(?:all )?(?:remote )?branches|--all(?: --prune)?))" + GitEnd, PlanningPattern)]
    private static partial Regex GitFetch();

    // An additional restriction, never a grant. Match the restored command literally: no shell operators,
    // aliases, option injection, external helpers, arbitrary URLs or write destinations. CommandPolicy still applies.
    internal static bool MatchesGitOperation(GitOperation operation, string command)
    {
        var match = GitCommand().Match(command);
        return match.Success && (match.Groups["read"].Success || operation == GitOperation.Pull && match.Groups["pull"].Success
            || operation == GitOperation.Fetch && match.Groups["fetch"].Success);
    }

    [GeneratedRegex(@"\Agit +(?:(?<read>status(?: +(?:-s|-b|-sb|--short|--branch|--porcelain))*" +
        @"|branch +(?:--show-current|-vv)|rev-parse +(?:--abbrev-ref +)?HEAD|remote +-v)" +
        @"|(?:(?<pull>pull(?: +--ff-only)?)|(?<fetch>fetch(?: +--all)?(?: +--prune)?))" +
        @"(?: +[a-zA-Z0-9_][a-zA-Z0-9_.-]*(?: +[a-zA-Z0-9_][a-zA-Z0-9_./-]*)?)?)\z", RegexOptions.NonBacktracking)]
    private static partial Regex GitCommand();
}
