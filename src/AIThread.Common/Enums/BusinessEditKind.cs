namespace AIThread.Common.Enums;

public enum BusinessEditKind
{
    // Written by the business wiki writer from the developers' threads.
    Ai = 1,

    // Edited in the Memory menu.
    Manual = 2,

    // An earlier revision put back.
    Restore = 3,

    // A description of a local Git snapshot, not an environment or deployment record.
    RepoScan = 4
}
