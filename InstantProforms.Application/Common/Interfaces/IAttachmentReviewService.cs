namespace InstantProforms.Application.Common.Interfaces;

public sealed record ReviewFile(Guid Id, string FileName, string? CompanyName, Guid? QuoteId, string? QuoteNumber,
    long? SizeBytes, DateTime? CreatedAt, DateTime FirstSeen, DateTime EligibleAt, bool CanApprove,
    string Status, string? Origin, int Attempts, DateTime? LastAttempt, string? LastResult);

public sealed record ReviewTotals(long Count, long Bytes, long Waiting, long Blocked, long Pending, long Kept);

public sealed record ReviewPage(ReviewTotals Totals, IReadOnlyList<ReviewFile> Files, int Page, int PageSize);

public interface IAttachmentReviewService
{
    Task<bool> IsActiveMemberAsync(Guid userId, Guid companyId, CancellationToken ct);
    Task<ReviewPage> ListCompanyAsync(Guid companyId, int page, CancellationToken ct);
    Task<string?> CompanyPathAsync(Guid companyId, Guid id, CancellationToken ct);
    Task<ReviewPage> ListAsync(int page, CancellationToken ct);
    Task ScanAsync(CancellationToken ct);
    Task<bool> DecideAsync(Guid id, string decision, Guid reviewer, CancellationToken ct);
}
