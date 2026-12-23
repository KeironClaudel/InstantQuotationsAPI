namespace InstantProforms.Application.Common.Interfaces;

public sealed record ReviewFile(Guid Id, string FileName, string? CompanyName, Guid? QuoteId, string? QuoteNumber,
    long? SizeBytes, DateTime? CreatedAt, DateTime FirstSeen, DateTime EligibleAt, bool CanApprove,
    string Status, string? Origin, int Attempts, DateTime? LastAttempt, string? LastResult);

public sealed record ReviewTotals(long Count, long Bytes, long Waiting, long Blocked, long Pending, long Kept);

public sealed record ReviewPage(ReviewTotals Totals, IReadOnlyList<ReviewFile> Files, int Page, int PageSize,
    bool CanAuthorizeDeletion = false);

public interface IAttachmentReviewService
{
    Task<bool> IsActiveMemberAsync(Guid userId, Guid companyId, CancellationToken ct);
    Task<bool> CanApproveCompanyAsync(Guid userId, Guid companyId, CancellationToken ct);
    Task<ReviewPage> ListCompanyAsync(Guid companyId, bool canApprove, int page, CancellationToken ct);
    Task<bool> ApproveCompanyAsync(Guid companyId, Guid id, Guid actor, CancellationToken ct);
    Task<string?> CompanyPathAsync(Guid companyId, Guid id, CancellationToken ct);
    Task<ReviewPage> ListAsync(int page, CancellationToken ct);
    Task ScanAsync(CancellationToken ct);
    Task<bool> DecideAsync(Guid id, string decision, Guid reviewer, CancellationToken ct);
}
