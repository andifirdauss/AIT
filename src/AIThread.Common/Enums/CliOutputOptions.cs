namespace AIThread.Common.Enums;

public enum CliOutputDetail { Standard, Compact, Detailed }
public enum CliOutputStyle { Visual, Plain, Dashboard }

public readonly record struct CliOutputOptions(
    CliOutputDetail Detail = CliOutputDetail.Standard,
    CliOutputStyle Style = CliOutputStyle.Visual);
