namespace InstantProforms.Application.Common.Interfaces;

public sealed record TeamMember(Guid Id, string FullName, string Email, string Role, bool IsActive);
public sealed record TeamInvite(Guid Id, string Email, string Role, DateTime ExpiresAtUtc);
public sealed record TeamDirectory(IReadOnlyList<TeamMember> Members, IReadOnlyList<TeamInvite> Invitations);
public enum TeamResult { Ok, Invalid, Conflict, Missing, DeliveryFailed }

public interface ICompanyTeamService
{
    Task<TeamDirectory> ListAsync(Guid company, CancellationToken ct);
    Task<TeamResult> InviteAsync(Guid company, Guid inviter, string email, string role, CancellationToken ct);
    Task<TeamResult> ResendAsync(Guid company, Guid inviter, Guid id, CancellationToken ct);
    Task<TeamResult> CancelAsync(Guid company, Guid id, CancellationToken ct);
    Task<TeamResult> ChangeAsync(Guid company, Guid id, string? role, bool? active, CancellationToken ct);
    Task<TeamResult> AcceptAsync(string token, string fullName, string password, CancellationToken ct);
}
