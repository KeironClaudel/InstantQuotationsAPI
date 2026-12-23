using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Domain.Common;
using InstantProforms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace InstantProforms.Infrastructure.Services;

public sealed class AttachmentReviewService(AppDbContext db) : IAttachmentReviewService
{
    public Task<bool> IsActiveMemberAsync(Guid userId, Guid companyId, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.Id == userId && u.CompanyId == companyId && u.IsActive && u.Company.IsActive, ct);

    public Task<string?> CompanyPathAsync(Guid companyId, Guid id, CancellationToken ct) =>
        db.Database.SqlQuery<string>($"""
            select object_path as "Value" from attachment_ops.review
            where id={id} and company_id={companyId} and status in ('review','kept','pending')
            """).SingleOrDefaultAsync(ct);

    public Task<bool> CanApproveCompanyAsync(Guid userId, Guid companyId, CancellationToken ct) =>
        db.Users.AnyAsync(u => u.Id == userId && u.CompanyId == companyId && u.IsActive && u.Company.IsActive
            && (u.RoleId == RoleIds.Owner || u.RoleId == RoleIds.Admin) && u.Role.IsActive, ct);

    // Lock the current membership for the duration of the decision. The existing function
    // also locks the case and rechecks references, version, status and the seven-day wait.
    public Task<bool> ApproveCompanyAsync(Guid companyId, Guid id, Guid actor, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            select case when exists (
                select 1 from public."Users" u
                join public."Companies" c on c."Id"=u."CompanyId"
                join public."Roles" r on r."Id"=u."RoleId"
                where u."Id"={actor} and c."Id"={companyId} and r."Id" in ({RoleIds.Owner},{RoleIds.Admin})
                  and u."IsActive" and c."IsActive" and r."IsActive"
                for share of u,c,r
            ) and exists (
                select 1 from attachment_ops.review
                where id={id} and company_id={companyId} and status='review' and eligible_at<=now()
            ) then attachment_ops.decide({id},'approve',{actor}) else false end as "Value"
            """).SingleAsync(ct);

    public Task<ReviewPage> ListCompanyAsync(Guid companyId, bool canApprove, int page, CancellationToken ct) =>
        ListCoreAsync(companyId, false, canApprove, page, ct);

    public Task<ReviewPage> ListAsync(int page, CancellationToken ct) =>
        ListCoreAsync(Guid.Empty, true, true, page, ct);

    private async Task<ReviewPage> ListCoreAsync(Guid companyId, bool global, bool canAuthorize, int page, CancellationToken ct)
    {
        const int pageSize = 25;
        var totals = await db.Database.SqlQuery<ReviewTotals>($"""
            select count(*) as "Count", coalesce(sum(bytes),0)::bigint as "Bytes",
                count(*) filter(where status='review') as "Waiting",
                count(*) filter(where status='blocked') as "Blocked",
                count(*) filter(where status='pending') as "Pending",
                count(*) filter(where status='kept') as "Kept"
            from attachment_ops.review
            where {global} or (company_id={companyId} and status in ('review','kept','pending'))
            """).SingleAsync(ct);
        var files = await db.Database.SqlQuery<ReviewFile>($"""
            select id as "Id", right(split_part(object_path,'/',-1),100) as "FileName",
                company_name as "CompanyName", quote_id as "QuoteId", quote_number as "QuoteNumber", bytes as "SizeBytes",
                created_at as "CreatedAt", first_seen as "FirstSeen", eligible_at as "EligibleAt",
                {canAuthorize} and status='review' and eligible_at <= now() as "CanApprove",
                status as "Status", origin as "Origin", attempts as "Attempts",
                last_attempt as "LastAttempt", last_result as "LastResult"
            from attachment_ops.review
            where {global} or (company_id={companyId} and status in ('review','kept','pending'))
            order by case status when 'review' then 0 when 'blocked' then 1 when 'pending' then 2 else 3 end, first_seen, id
            limit {pageSize} offset {((long)page - 1) * pageSize}
            """).ToListAsync(ct);
        return new ReviewPage(totals, files, page, pageSize, canAuthorize);
    }

    public Task ScanAsync(CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("select attachment_ops.scan()", ct);

    public Task<bool> DecideAsync(Guid id, string decision, Guid reviewer, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"""
            select attachment_ops.decide({id},{decision},{reviewer}) as "Value"
            """).SingleAsync(ct);
}
