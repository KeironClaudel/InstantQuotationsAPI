using InstantProforms.Application.Common.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace InstantProforms.Api.Controllers;

[ApiController, Authorize(Roles = "Owner,Admin"), Route("api/company/team")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class CompanyTeamController(ICompanyTeamService team, ICurrentUserService user) : ControllerBase
{
    public sealed record InviteRequest(string Email, string Role);
    public sealed record ChangeRequest(string? Role, bool? IsActive);
    public sealed record Acceptance(string Token, string FullName, string Password);

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        user.CompanyId is Guid company ? Ok(await team.ListAsync(company, ct)) : Forbid();

    [HttpPost("invitations"), EnableRateLimiting("auth-medium")]
    public async Task<IActionResult> Invite(InviteRequest body, CancellationToken ct) =>
        user.CompanyId is Guid company && user.UserId is Guid inviter
            ? Result(await team.InviteAsync(company, inviter, body.Email, body.Role, ct)) : Forbid();

    [HttpPost("invitations/{id:guid}/resend"), EnableRateLimiting("auth-medium")]
    public async Task<IActionResult> Resend(Guid id, CancellationToken ct) =>
        user.CompanyId is Guid company && user.UserId is Guid inviter
            ? Result(await team.ResendAsync(company, inviter, id, ct)) : Forbid();

    [HttpDelete("invitations/{id:guid}")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken ct) =>
        user.CompanyId is Guid company ? Result(await team.CancelAsync(company, id, ct)) : Forbid();

    [HttpPatch("members/{id:guid}")]
    public async Task<IActionResult> Change(Guid id, ChangeRequest body, CancellationToken ct) =>
        user.CompanyId is Guid company && user.UserId is Guid actor && actor != id
            ? Result(await team.ChangeAsync(company, id, body.Role, body.IsActive, ct)) : Forbid();

    [AllowAnonymous, HttpPost("~/api/public/team/accept"), EnableRateLimiting("auth-medium")]
    public async Task<IActionResult> Accept(Acceptance body, CancellationToken ct) =>
        Result(await team.AcceptAsync(body.Token, body.FullName, body.Password, ct));

    private IActionResult Result(TeamResult result) => result switch
    {
        TeamResult.Ok => NoContent(),
        TeamResult.Conflict => Conflict(),
        TeamResult.Missing => NotFound(),
        TeamResult.DeliveryFailed => StatusCode(StatusCodes.Status502BadGateway),
        _ => BadRequest()
    };
}
