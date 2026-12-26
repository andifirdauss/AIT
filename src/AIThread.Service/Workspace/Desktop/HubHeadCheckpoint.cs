namespace AIThread.Service.Workspace.Desktop;

// A project starts at the current HEAD, not at the beginning of its history. A restart
// resumes from disk; an explicit opt-out invalidates even a poll already in progress.
public sealed class HubHeadCheckpoint(string path)
{
    private const string Unborn = "unborn";
    private static readonly Dictionary<string, HubHeadCheckpoint> Active = [];
    private static readonly Lock Gate = new();
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);
    private volatile bool _revoked;
    internal bool Revoked => _revoked;

    public static HubHeadCheckpoint For(Guid projectId)
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AIThread", "desktop-watch", projectId.ToString("N"));
        lock (Gate)
        {
            if (!Active.TryGetValue(path, out var checkpoint)) Active[path] = checkpoint = new(path);
            return checkpoint;
        }
    }

    public void Clear()
    {
        lock (Gate)
        {
            if (_revoked) return;
            _revoked = true;
            Active.Remove(path);
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // Metadata only. Diff two immutable trees, not the index or working files. --relative
    // and the pathspec restrict both names and traversal for projects beneath a repo root.
    public async Task PollAsync(string root, Func<IReadOnlyList<string>, string, Task> observe, CancellationToken ct)
    {
        if (_revoked || !GitTools.IsRepository(root)) return;
        var result = await GitProcess.RunAsync(root, ["cat-file", "--batch-check=%(objectname) %(objecttype)"],
            ct, input: "HEAD\n", timeout: Timeout, localOnly: true);
        if (!result.Ok || _revoked) return;
        var tip = result.Output.Trim().Split(' ');
        var previous = Read();
        if (tip is ["HEAD", "missing"] && previous is null) Save(Unborn);
        if (tip is not [var head, "commit"] || !IsSha(head) || head == previous) return;
        if (previous is not null)
        {
            var diff = await GitProcess.RunAsync(root, previous == Unborn
                ? ["ls-tree", "-rz", "--name-only", head, "--", "."]
                : ["diff", "--name-only", "-z", "--relative", "--no-renames", "--no-ext-diff", "--no-textconv",
                    "--ignore-submodules=all", previous, head, "--", "."], ct, timeout: Timeout, localOnly: true);
            if (!diff.Ok)
            {
                if (previous == Unborn) return;
                // A replaced clone or garbage-collected old branch has no comparable baseline.
                // Only rebase the checkpoint on a confirmed missing object, never on a timeout.
                var old = await GitProcess.RunAsync(root, ["cat-file", "--batch-check"], ct,
                    input: previous + "\n", timeout: Timeout, localOnly: true);
                if (!old.Ok || old.Output.Trim() != previous + " missing") return;
            }
            else
            {
                var paths = SourcePaths(root, diff.Output);
                if (paths.Count > 0 && !_revoked) await observe(paths, head);
            }
        }
        ct.ThrowIfCancellationRequested();
        Save(head); // A failed observation must be retried after a restart.
    }

    // Do not split a whole checkout into strings when the hub keeps only a bounded sample.
    private static List<string> SourcePaths(string root, string output)
    {
        var paths = new List<string>();
        foreach (var range in output.AsSpan().Split('\0'))
        {
            var file = output[range];
            if (file.Contains('\\') || !HubWatchPaths.IsSource(root, file)) continue;
            paths.Add(file);
            if (paths.Count == HubWatchBatch.MaxFiles) break;
        }
        return paths;
    }

    private static bool IsSha(string value) => value.Length is 40 or 64 && value.All(char.IsAsciiHexDigit);

    private string? Read()
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > 64 || (file.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        var value = File.ReadAllText(path);
        return value == Unborn || IsSha(value) ? value : null;
    }

    private void Save(string value)
    {
        lock (Gate)
        {
            if (_revoked) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write))
                using (var writer = new StreamWriter(stream)) writer.Write(value);
                File.Move(pending, path, overwrite: true);
            }
            finally { File.Delete(pending); }
        }
    }
}
