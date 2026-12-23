using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Features.Proforms;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace InstantProforms.Api.Controllers;

[ApiController, Authorize]
[Route("api/company/attachments")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CompanyAttachmentReviewController(IAttachmentReviewService review, ICurrentUserService user,
    IFileStorageService storage, IQuotationImageProcessor processor) : ControllerBase
{
    private async Task<Guid?> MembershipAsync(CancellationToken ct)
    {
        if (user.UserId is not Guid actor || user.CompanyId is not Guid company) return null;
        return await review.IsActiveMemberAsync(actor, company, ct) ? company : null;
    }

    [HttpGet]
    public async Task<ActionResult<ReviewPage>> List(CancellationToken ct, [FromQuery] int page = 1)
    {
        if (page < 1) return BadRequest();
        if (await MembershipAsync(ct) is not Guid company) return Forbid();
        var owner = user.IsCompanyOwner && user.UserId is Guid actor &&
            await review.IsActiveOwnerAsync(actor, company, ct);
        return Ok(await review.ListCompanyAsync(company, owner, page, ct));
    }

    public sealed record Approval(Guid? ConfirmId);

    [Authorize(Roles = "Owner")]
    [HttpPost("{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] Approval request, CancellationToken ct)
    {
        if (!user.IsCompanyOwner || user.UserId is not Guid actor || user.CompanyId is not Guid company ||
            !await review.IsActiveOwnerAsync(actor, company, ct)) return Forbid();
        if (request.ConfirmId != id) return BadRequest();
        return await review.ApproveCompanyAsync(company, id, actor, ct) ? NoContent() : Conflict();
    }

    [HttpGet("{id:guid}/preview")]
    [EnableRateLimiting("quotation-images")]
    public async Task<IActionResult> Preview(Guid id, CancellationToken ct)
    {
        if (await MembershipAsync(ct) is not Guid company) return Forbid();
        var path = await review.CompanyPathAsync(company, id, ct);
        if (path is null) return NotFound();

        // Rebuild a bounded preview. Never forward arbitrary Storage bytes or expose a signed URL.
        var bytes = await storage.ReadQuotationImageAsync(path, ct);
        using var stream = new MemoryStream(bytes, writable: false);
        var file = new FormFile(stream, 0, bytes.Length, "image", Path.GetFileName(path))
        {
            Headers = new HeaderDictionary(),
            ContentType = path.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg"
        };
        var preview = await processor.ProcessAsync(file, ct);
        if (await review.CompanyPathAsync(company, id, ct) != path) return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(preview, "image/jpeg");
    }
}
