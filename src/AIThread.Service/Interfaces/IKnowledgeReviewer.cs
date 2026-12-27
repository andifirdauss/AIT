namespace AIThread.Service.Interfaces;

public sealed record KnowledgeReviewItem(Guid Id, string Module, string Text, string File, int Line, string Evidence, string ExtractorModel);

public sealed record KnowledgeReviewResult(IReadOnlySet<Guid> Verified, int Tokens);

public interface IKnowledgeReviewer
{
    Task<KnowledgeReviewResult> ReviewAsync(IReadOnlyList<KnowledgeReviewItem> items, int maxTokens, CancellationToken cancellationToken);
}
