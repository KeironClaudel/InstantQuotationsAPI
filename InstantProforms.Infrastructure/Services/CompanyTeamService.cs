using System.Net;
using System.Net.Mail;
using System.Text;
using InstantProforms.Application.Common.Exceptions;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Models;
using InstantProforms.Domain.Common;
using InstantProforms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace InstantProforms.Infrastructure.Services;

public sealed class CompanyTeamService(AppDbContext db, IEmailService mail, IJwtTokenService tokens,
    ITokenHashService hashes, IPasswordHasher passwords, IOptions<PasswordResetSettings> settings,
    IPlatformAdminAccessService platform) : ICompanyTeamService
{
    private static bool Assignable(string role) => role is "Admin" or "Employee";

    private IQueryable<TeamInvite> Pending(Guid company) => db.Database.SqlQuery<TeamInvite>($"""
        select id as "Id", email as "Email", role_name as "Role", expires_at as "ExpiresAtUtc"
        from company_team.invitations where company_id={company} and closed_at is null
        """);

    public async Task<TeamDirectory> ListAsync(Guid company, CancellationToken ct)
    {
        var users = await db.Users.Where(u => u.CompanyId == company)
            .OrderByDescending(u => u.RoleId == RoleIds.Owner).ThenBy(u => u.FullName)
            .Select(u => new TeamMember(u.Id, u.FullName, u.Email, u.Role.Name, u.IsActive)).ToListAsync(ct);
        var invites = await Pending(company).OrderByDescending(i => i.ExpiresAtUtc).ToListAsync(ct);
        return new(users, invites);
    }

    public Task<TeamResult> InviteAsync(Guid company, Guid inviter, string email, string role, CancellationToken ct)
    {
        email = email.Trim().ToLowerInvariant();
        if (!Assignable(role) || email.Length > 200 || !MailAddress.TryCreate(email, out var address)
            || address.Address != email || email.Any(char.IsControl)) return Task.FromResult(TeamResult.Invalid);
        return SendAsync(company, inviter, null, email, role, ct);
    }

    public async Task<TeamResult> ResendAsync(Guid company, Guid inviter, Guid id, CancellationToken ct)
    {
        var invite = await Pending(company).SingleOrDefaultAsync(i => i.Id == id, ct);
        return invite is null ? TeamResult.Missing : await SendAsync(company, inviter, id, invite.Email, invite.Role, ct);
    }

    private async Task<TeamResult> SendAsync(Guid company, Guid inviter, Guid? id, string email, string role,
        CancellationToken ct)
    {
        var name = await db.Users.Where(u => u.Id == inviter && u.CompanyId == company
            && (u.RoleId == RoleIds.Owner || u.RoleId == RoleIds.Admin)
            && u.IsActive && u.Role.IsActive && u.Company.IsActive).Select(u => u.Company.Name).SingleOrDefaultAsync(ct);
        if (name is null) return TeamResult.Missing;
        if (platform.IsPlatformAdmin(email) || await db.Users.AnyAsync(u => u.Email.Trim().ToLower() == email, ct))
            return TeamResult.Conflict;
        if (!Uri.TryCreate(settings.Value.ResetUrl, UriKind.Absolute, out var origin) ||
            !(origin.Scheme == "https" || origin.Scheme == "http" && origin.IsLoopback) || origin.UserInfo.Length != 0)
            return TeamResult.DeliveryFailed;

        var token = tokens.GenerateRefreshToken();
        var digest = hashes.ComputeHash(token);
        var affected = id is Guid existing
            ? await db.Database.ExecuteSqlAsync($"""
                update company_team.invitations set token_hash={digest}, invited_by={inviter},
                    expires_at=now()+interval '48 hours'
                where id={existing} and company_id={company} and closed_at is null
                """, ct)
            : await db.Database.ExecuteSqlAsync($"""
                insert into company_team.invitations(company_id,invited_by,email,role_name,token_hash,expires_at)
                values ({company},{inviter},{email},{role},{digest},now()+interval '48 hours')
                on conflict do nothing
                """, ct);
        if (affected != 1) return TeamResult.Conflict;

        // The fragment stays out of the request URL. Only an explicit POST consumes the link.
        var url = new Uri(origin, "/accept-invitation#" + Uri.EscapeDataString(token));
        var roleLabel = role == "Admin" ? "Administrador" : "Empleado";
        var html = $"""
            <p>Te han invitado a <strong>{WebUtility.HtmlEncode(name)}</strong> en InstantQuotations.</p>
            <p>Tu rol será {roleLabel}.</p>
            <p><a href="{WebUtility.HtmlEncode(url.AbsoluteUri)}">Aceptar invitación y crear contraseña</a></p>
            <p>El enlace vence en 48 horas y es de un solo uso. Si no esperabas esta invitación, ignora el mensaje.</p>
            """;
        try
        {
            await mail.SendAsync(company, email, "Invitación a InstantQuotations", html, null, null, ct);
            return TeamResult.Ok;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is ExternalServiceException
            or ConfigurationException or HttpRequestException or OperationCanceledException)
        {
            // A retry rotates the token. Keep the row visible even if the provider timed out.
            return TeamResult.DeliveryFailed;
        }
    }

    public async Task<TeamResult> CancelAsync(Guid company, Guid id, CancellationToken ct)
    {
        var affected = await db.Database.ExecuteSqlAsync($"""
            update company_team.invitations set closed_at=now(), token_hash=null
            where id={id} and company_id={company} and closed_at is null
            """, ct);
        return affected == 1 ? TeamResult.Ok : TeamResult.Missing;
    }

    public async Task<TeamResult> AcceptAsync(string token, string fullName, string password, CancellationToken ct)
    {
        fullName = fullName.Trim();
        if (token.Length is < 32 or > 256 || fullName.Length is < 1 or > 150 || fullName.Any(char.IsControl)
            || password.Length < 8 || Encoding.UTF8.GetByteCount(password) > 72
            || !password.Any(char.IsAsciiLetterUpper) || !password.Any(char.IsAsciiLetterLower)
            || !password.Any(char.IsAsciiDigit)) return TeamResult.Invalid;

        var digest = hashes.ComputeHash(token);
        var email = await db.Database.SqlQuery<string>($"""
            select email as "Value" from company_team.invitations
            where token_hash={digest} and closed_at is null and expires_at>now()
            """).SingleOrDefaultAsync(ct);
        if (email is null || platform.IsPlatformAdmin(email)) return TeamResult.Invalid;

        var passwordHash = passwords.HashPassword(password);
        // One statement consumes a still-valid invitation and creates at most one account.
        // The caller supplies neither the role, the company nor the email address.
        var inserted = await db.Database.ExecuteSqlAsync($"""
            with accepted as (
                update company_team.invitations i set closed_at=now(), token_hash=null
                from public."Companies" c, public."Roles" r, public."Users" inviter
                where i.token_hash={digest} and i.closed_at is null and i.expires_at>now()
                    and c."Id"=i.company_id and c."IsActive"
                    and inviter."Id"=i.invited_by and inviter."CompanyId"=c."Id"
                    and inviter."IsActive" and inviter."RoleId" in ({RoleIds.Owner},{RoleIds.Admin})
                    and exists (select from public."Roles" source_role
                        where source_role."Id"=inviter."RoleId" and source_role."IsActive")
                    and r."Name"=i.role_name and r."IsActive" and r."Id" in ({RoleIds.Admin},{RoleIds.Employee})
                returning i.company_id, i.email, r."Id" as role_id
            )
            insert into public."Users" ("Id","CompanyId","RoleId","Email","FullName","PasswordHash","IsActive","CreatedAtUtc")
            select gen_random_uuid(),company_id,role_id,email,{fullName},{passwordHash},true,now() from accepted
            on conflict do nothing
            """, ct);
        return inserted == 1 ? TeamResult.Ok : TeamResult.Invalid;
    }

    public async Task<TeamResult> ChangeAsync(Guid company, Guid id, string? role, bool? active, CancellationToken ct)
    {
        if ((role is null) == (active is null) || role is not null && !Assignable(role)) return TeamResult.Invalid;
        // A change of access ends current sessions and outstanding reset links atomically.
        var changed = await db.Database.SqlQuery<int>($"""
            with changed as (
                update public."Users" u set "IsActive"=coalesce({active}::boolean,u."IsActive"),
                    "RoleId"=coalesce((select "Id" from public."Roles" where "Name"={role}::text and "IsActive"),u."RoleId"),
                    "UpdatedAtUtc"=now()
                where u."CompanyId"={company} and u."Id"={id} and u."RoleId" in ({RoleIds.Admin},{RoleIds.Employee})
                    and ({role}::text is null or exists(select from public."Roles" r
                        where r."Name"={role}::text and r."IsActive" and r."Id" in ({RoleIds.Admin},{RoleIds.Employee})))
                returning u."Id"
            ), revoked as (
                update public."RefreshTokens" set "RevokedAtUtc"=now()
                where "UserId" in (select "Id" from changed) and "RevokedAtUtc" is null
            ), expired_invitations as (
                update company_team.invitations set token_hash=null, expires_at=now()
                where company_id={company} and invited_by in (select "Id" from changed) and closed_at is null
                  and ({active}::boolean=false or {role}::text='Employee')
            ), invalidated as (
                update public."PasswordResetTokens" set "UsedAtUtc"=now()
                where "UserId" in (select "Id" from changed) and "UsedAtUtc" is null
            )
            select count(*)::int as "Value" from changed
            """).ToListAsync(ct);
        return changed.Single() == 1 ? TeamResult.Ok : TeamResult.Missing;
    }
}
