using InstantProforms.Application.Common.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace InstantProforms.Api.Controllers;

[ApiController, Authorize(Policy = "PlatformAdminOnly")]
[Route("api/admin/attachments")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class AttachmentReviewController(IAttachmentReviewService review, ICurrentUserService user) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<ReviewPage>> List(CancellationToken ct, [FromQuery] int page = 1)
    {
        if (page < 1) return BadRequest();
        return Ok(await review.ListAsync(page, ct));
    }

    [HttpPost("scan")]
    public async Task<IActionResult> Scan(CancellationToken ct)
    {
        await review.ScanAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:guid}/decision")]
    public async Task<IActionResult> Decide(Guid id, [FromBody] Decision request, CancellationToken ct)
    {
        if (user.UserId is not Guid reviewer) return Unauthorized();
        if (request.Action is not ("keep" or "reopen" or "approve")) return BadRequest();
        if (request.Action == "approve" && request.ConfirmId != id) return BadRequest();
        return await review.DecideAsync(id, request.Action, reviewer, ct) ? NoContent() : Conflict();
    }

    public sealed record Decision(string Action, Guid? ConfirmId);
}
