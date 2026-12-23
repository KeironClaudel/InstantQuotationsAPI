using System.Reflection;
using System.Text.RegularExpressions;
using InstantProforms.Api.Controllers;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Models;
using InstantProforms.Domain.Common;
using InstantProforms.Domain.Entities;
using InstantProforms.Infrastructure.Persistence;
using InstantProforms.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace InstantProforms.Tests.Api;

[Collection("Isolated PostgreSQL")]
public sealed class CompanyTeamTests
{
    [Fact]
    public void ManagementRequiresOwnerOrAdminAndOnlyAcceptanceIsPublic()
    {
        var type = typeof(CompanyTeamController);
        Assert.Equal("Owner,Admin", type.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
        var anonymous = Assert.Single(type.GetMethods(), m => m.IsDefined(typeof(AllowAnonymousAttribute)));
        Assert.Equal("Accept", anonymous.Name);
        foreach (var method in new[] { "Upsert", "ReplaceLogo" })
            Assert.Equal("Owner,Admin", typeof(CompanySettingsController).GetMethod(method)!
                .GetCustomAttribute<AuthorizeAttribute>()?.Roles);
    }

    [Fact]
    public async Task AdministratorsCannotChangeTheirOwnAccess()
    {
        var actor = Guid.NewGuid();
        var company = Guid.NewGuid();
        var account = Mock.Of<ICurrentUserService>(x => x.UserId == actor && x.CompanyId == company);
        var controller = new CompanyTeamController(new Mock<ICompanyTeamService>(MockBehavior.Strict).Object, account);
        Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await controller.Change(actor, new(null, false), default));
        Assert.IsType<Microsoft.AspNetCore.Mvc.ForbidResult>(await controller.Change(actor, new("Employee", null), default));
    }

    private sealed class LocalPostgresFact : FactAttribute
    {
        public LocalPostgresFact()
        {
            if (Environment.GetEnvironmentVariable("ATTACHMENT_TEST_LOCAL") != "1")
                Skip = "Requires an empty disposable PostgreSQL database on localhost.";
        }
    }

    [LocalPostgresFact]
    public async Task InvitationLifecycleAndTenantIsolation()
    {
        var port = int.Parse(Environment.GetEnvironmentVariable("PGPORT")!);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql($"Host=127.0.0.1;Port={port};Database=postgres;Pooling=false").Options;
        await using var db = new AppDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../supabase"));
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = db.Database.GenerateCreateScript() +
                await File.ReadAllTextAsync(Path.Combine(root, "migrations/company_team.sql"));
            await command.ExecuteNonQueryAsync();
        }
        var company = Guid.NewGuid();
        var other = Guid.NewGuid();
        var owner = Guid.NewGuid();
        db.Companies.AddRange(new Company { Id = company, Name = "A & B", Slug = "first" },
            new Company { Id = other, Name = "Second", Slug = "second" });
        db.Users.Add(new User { Id = owner, CompanyId = company, RoleId = RoleIds.Owner, Email = "owner@example.com" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var messages = new List<string>();
        var mail = new Mock<IEmailService>(MockBehavior.Strict);
        mail.Setup(x => x.SendAsync(company, "member@example.com", It.IsAny<string>(), It.IsAny<string>(),
            null, null, default)).Callback<Guid,string,string,string,string?,byte[]?,CancellationToken>(
                (_,_,_,html,_,_,_) => messages.Add(html)).Returns(Task.CompletedTask);
        var hash = new BcryptPasswordHasher();
        var service = new CompanyTeamService(db, mail.Object, new JwtTokenService(Options.Create(new JwtSettings())),
            new Sha256TokenHashService(), hash, Options.Create(new PasswordResetSettings
                { ResetUrl = "https://web.example.com/reset-password" }), Mock.Of<IPlatformAdminAccessService>());
        const string email = "Member@Example.com";
        const string password = "CorrectPass7";
        string Token() => Regex.Match(messages.Last(), @"https://web.example.com/accept-invitation#([\w-]+)").Groups[1].Value;
        Assert.Equal(TeamResult.Invalid, await service.InviteAsync(company, owner, email, "Owner", default));
        Assert.Equal(TeamResult.Conflict, await service.InviteAsync(company, owner, "OWNER@example.com", "Employee", default));
        Assert.Equal(TeamResult.Ok, await service.InviteAsync(company, owner, email, "Employee", default));
        Assert.Contains("A &amp; B", Assert.Single(messages));
        var old = Token();
        Assert.NotEmpty(old);
        var invite = Assert.Single((await service.ListAsync(company, default)).Invitations);
        Assert.Empty((await service.ListAsync(other, default)).Invitations);
        Assert.Equal(TeamResult.Conflict, await service.InviteAsync(company, owner, email, "Admin", default));
        Assert.Equal(TeamResult.Missing, await service.CancelAsync(other, invite.Id, default));
        Assert.Equal(TeamResult.Missing, await service.ResendAsync(other, owner, invite.Id, default));
        Assert.Equal(TeamResult.Ok, await service.ResendAsync(company, owner, invite.Id, default));
        Assert.NotEqual(old, Token());
        var canceled = Token();
        Assert.Equal(TeamResult.Ok, await service.CancelAsync(company, invite.Id, default));
        Assert.Equal(TeamResult.Invalid, await service.AcceptAsync(canceled, "Test User", password, default));
        Assert.Equal(TeamResult.Ok, await service.InviteAsync(company, owner, email, "Employee", default));
        await db.Database.ExecuteSqlRawAsync("update company_team.invitations set expires_at=now()-interval '1 hour'");
        Assert.Equal(TeamResult.Invalid, await service.AcceptAsync(Token(), "Test User", password, default));
        var expired = Assert.Single((await service.ListAsync(company, default)).Invitations);
        Assert.Equal(TeamResult.Ok, await service.ResendAsync(company, owner, expired.Id, default));
        Assert.Equal(TeamResult.Invalid, await service.AcceptAsync(old, "Test User", password, default));
        Assert.Equal(TeamResult.Invalid, await service.AcceptAsync(Token(), "Test User", "weak", default));
        Assert.Equal(TeamResult.Ok, await service.AcceptAsync(Token(), "Test User", password, default));
        Assert.Equal(TeamResult.Invalid, await service.AcceptAsync(Token(), "Test User", password, default));
        var user = await db.Users.AsNoTracking().SingleAsync(u => u.Id != owner);
        Assert.True(hash.VerifyPassword(password, user.PasswordHash));
        Assert.Equal(RoleIds.Employee, user.RoleId);
        Assert.True(await SessionAccess.IsCurrentAsync(db, user.Id, company, "Employee", "0", default));
        Assert.Equal(company, user.CompanyId);
        Assert.Empty((await service.ListAsync(company, default)).Invitations);
        Assert.Equal(TeamResult.Missing, await service.ChangeAsync(other, user.Id, "Admin", null, default));
        Assert.Equal(TeamResult.Missing, await service.ChangeAsync(company, owner, null, false, default));
        Assert.Equal(TeamResult.Invalid, await service.ChangeAsync(company, user.Id, "Owner", null, default));
        db.RefreshTokens.Add(new RefreshToken { UserId = user.Id, Token = "sample", ExpiresAtUtc = DateTime.UtcNow.AddDays(1) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        Assert.Equal(TeamResult.Ok, await service.ChangeAsync(company, user.Id, "Admin", null, default));
        Assert.Equal("Admin", (await service.ListAsync(company, default)).Members.Single(m => m.Id == user.Id).Role);
        Assert.NotNull((await db.RefreshTokens.AsNoTracking().SingleAsync()).RevokedAtUtc);
        Assert.Equal(TeamResult.Ok, await service.ChangeAsync(company, user.Id, null, false, default));
        Assert.False(await db.Users.AnyAsync(u => u.Id == user.Id && u.IsActive));
        Assert.False(await SessionAccess.IsCurrentAsync(db, user.Id, company, "Admin", "0", default));
        Assert.Equal(TeamResult.Ok, await service.ChangeAsync(company, user.Id, null, true, default));
        Assert.True(await db.Users.AnyAsync(u => u.Id == user.Id && u.IsActive));
        Assert.False(await SessionAccess.IsCurrentAsync(db, user.Id, company, "Admin", "0", default));
        Assert.False(await SessionAccess.IsCurrentAsync(db, user.Id, other, "Admin", "0", default));
        var revised = await db.Users.AsNoTracking().SingleAsync(u => u.Id == user.Id);
        Assert.True(await SessionAccess.IsCurrentAsync(db, user.Id, company, "Admin", SessionAccess.Version(revised.UpdatedAtUtc), default));
        Assert.Equal(TeamResult.Missing, await service.InviteAsync(other, user.Id, "foreign@example.com", "Admin", default));
        Assert.Equal(TeamResult.Conflict, await service.InviteAsync(company, owner, email, "Admin", default));
        mail.Setup(x => x.SendAsync(company, "fail@example.com", It.IsAny<string>(), It.IsAny<string>(),
            null, null, default)).ThrowsAsync(new HttpRequestException());
        Assert.Equal(TeamResult.DeliveryFailed, await service.InviteAsync(company, owner, "fail@example.com", "Admin", default));
        Assert.Equal("fail@example.com", Assert.Single((await service.ListAsync(company, default)).Invitations).Email);
        Assert.Equal(2, await db.Users.CountAsync());

        const string colleague = "colleague@example.com";
        mail.Setup(x => x.SendAsync(company, colleague, It.IsAny<string>(), It.IsAny<string>(), null, null, default))
            .Callback<Guid,string,string,string,string?,byte[]?,CancellationToken>(
                (_,_,_,html,_,_,_) => messages.Add(html)).Returns(Task.CompletedTask);
        Assert.Equal(TeamResult.Ok, await service.InviteAsync(company, user.Id, colleague, "Employee", default));
        var pending = (await service.ListAsync(company, default)).Invitations.Single(i => i.Email == colleague);
        Assert.Equal(TeamResult.Ok, await service.ResendAsync(company, user.Id, pending.Id, default));
        Assert.Equal(TeamResult.Ok, await service.AcceptAsync(Token(), "Colleague", password, default));
        var employee = await db.Users.AsNoTracking().SingleAsync(u => u.Email == colleague);
        Assert.Equal(company, employee.CompanyId);
        Assert.Equal(TeamResult.Missing, await service.InviteAsync(company, employee.Id, "other@example.com", "Admin", default));
        Assert.Equal(TeamResult.Invalid, await service.InviteAsync(company, user.Id, "other@example.com", "Owner", default));
        const string waiting = "waiting@example.com";
        mail.Setup(x => x.SendAsync(company, waiting, It.IsAny<string>(), It.IsAny<string>(), null, null, default))
            .Callback<Guid,string,string,string,string?,byte[]?,CancellationToken>(
                (_,_,_,html,_,_,_) => messages.Add(html)).Returns(Task.CompletedTask);
        Assert.Equal(TeamResult.Ok, await service.InviteAsync(company, user.Id, waiting, "Admin", default));
        var stale = Token();
        Assert.Equal(TeamResult.Ok, await service.ChangeAsync(company, user.Id, "Employee", null, default));
        Assert.Equal(TeamResult.Invalid, await service.AcceptAsync(stale, "Pending", password, default));
        Assert.Equal(TeamResult.Ok, await service.ChangeAsync(company, user.Id, "Admin", null, default));
        Assert.Equal(TeamResult.Invalid, await service.AcceptAsync(stale, "Pending", password, default));
        var resend = (await service.ListAsync(company, default)).Invitations.Single(i => i.Email == waiting);
        Assert.Equal(TeamResult.Ok, await service.ResendAsync(company, owner, resend.Id, default));
        Assert.Equal(TeamResult.Ok, await service.AcceptAsync(Token(), "Pending", password, default));
        await transaction.RollbackAsync();
    }
}
