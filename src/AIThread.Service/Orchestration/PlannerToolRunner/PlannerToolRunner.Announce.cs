using System.Text.Json.Nodes;
using AIThread.Common.Enums;
using AIThread.Common.Localization;

namespace AIThread.Service.Orchestration;

public sealed partial class PlannerToolRunner
{
    internal static void Announce(string tool, JsonObject args, string actor, string prefix, ThreadRecorder recorder)
    {
        var detail = Diagnostics.DiagnosticText.Mask(Describe(tool, args));
        recorder.PlannerActivity(tool, prefix + detail);
        recorder.Log(ActivityLevel.Debug, $"{actor} → {tool} {detail}");
        // Never forward tool arguments (queries, commands, URLs) to a status widget.
        var text = tool switch
        {
            PlannerTools.RunBuild => Lang.T("Menjalankan build", "Running the build"),
            PlannerTools.RunTests => Lang.T("Menjalankan unit test", "Running unit tests"),
            PlannerTools.ReadFile => Lang.T("Membaca file", "Reading a file"),
            PlannerTools.WebFetch => Lang.T("Membaca halaman web", "Reading a web page"),
            PlannerTools.RunCommand or PlannerTools.StartProcess or PlannerTools.ProcessOutput or PlannerTools.StopProcess => Lang.T("Menjalankan perintah", "Running a command"),
            PlannerTools.ReadMemory or PlannerTools.SearchMemory or PlannerTools.ReadThread => Lang.T("Membaca memori proyek", "Reading project memory"),
            PlannerTools.AskUser => Lang.T("Menyiapkan pertanyaan", "Preparing a question"),
            PlannerTools.ChangeDatabase => Lang.T("Memeriksa perubahan database", "Checking a database change"),
            _ when PlannerTools.DatabaseReads.Contains(tool) => Lang.T("Membaca database", "Reading the database"),
            _ => Lang.T("Menelusuri kode", "Exploring the code")
        };
        if (tool == PlannerTools.ReadFile && Str(args, "path") is { Length: > 0 } path)
        {
            var file = Diagnostics.DiagnosticText.Mask(Path.GetFileName(path.Replace('\\', '/')));
            if (file.Length > 0 && !file.Any(char.IsControl))
            {
                recorder.Activity(text, recorder.Investigation.ProgressDetail() ?? file);
                return;
            }
        }
        recorder.PlannerActivity(text);
    }
}
