namespace AIThread.Service.Interfaces;

[Flags]
public enum SidebarArea
{
    None = 0,
    Dashboard = 1 << 0,
    MyTasks = 1 << 1,
    Project = 1 << 2,
    Memory = 1 << 3,
    BusinessMemory = 1 << 4,
    Setup = 1 << 5,
    Node = 1 << 6,
    Skill = 1 << 7,
    Cli = 1 << 8,
    Setting = 1 << 9
}

public enum SidebarOperation
{
    SyncShortMemory, SyncLongMemory, ScanRepository, DeepScanRepository, CheckModules, RelabelMemory,
    ExtractMemory, DigestWiki, ScanIntegrations, AnalyzeIntegrations, AnalyzeTask, BenchmarkNodes, CallNode,
    RunThread, ImportSkill, SaveReview, SaveMemory, DeleteMemory, PromoteMemory, ImportMemory,
    ConsolidateMemory, QueueRelabel, SaveModule, MergeModules, UndoMerge, RejectMerge, RestoreMemory,
    SaveWiki, DeleteWiki, RestoreWiki, PreviewWiki, UploadWiki, WikiSettings, SetupRouter, SetupPreset,
    ImportSetup, ToggleCli, SaveSettings, TestRouter, ClaudeSettings, SaveStorage, ResolveConflict,
    TestStorage, SaveDelegation, SaveGit, IngestCommits, FetchGit, RefreshGit, Environments, RegisterProject,
    SetProjectKey, MapCode, DeleteProject, ConfigureIntegrations, QueueIntegrations, SelectDatabase,
    RestoreDatabase, SaveNode, DeleteNode, TestNode, ConfigureGroup, SaveSkillSettings, QueueSkill,
    DeleteSkillSource, SuggestSkill, CaptureTask, UpdateTask, SaveTaskSettings, QueueAnalysis, StartTask
}

public sealed record SidebarWork(long Id, IReadOnlyList<string> Areas, string Operation, DateTime StartedAt, DateTime? EndedAt);

public interface ISidebarActivity
{
    IDisposable Begin(SidebarArea areas, SidebarOperation operation);
    IReadOnlyList<string> Snapshot();
    IReadOnlyList<SidebarWork> WorkSnapshot();
    void RecordLog();
}
