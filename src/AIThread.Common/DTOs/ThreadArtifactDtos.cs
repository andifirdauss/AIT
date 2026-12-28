namespace AIThread.Common.DTOs;

public sealed record ThreadArtifactDto(Guid VersionId, string FilePath, DateTime SavedAt, long Bytes);
public sealed record ThreadArtifactIndexDto(IReadOnlyList<ThreadArtifactDto> Versions, bool Incomplete);
