using System.Reflection;
using System.Security.Claims;
using InstantProforms.Api.Authorization;
using InstantProforms.Api.Controllers;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Infrastructure.Persistence;
using InstantProforms.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace InstantProforms.Tests.Api;

public class AttachmentReviewTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CompanyOwnershipDoesNotGrantPlatformAccess(bool admin)
    {
        var policy = typeof(AttachmentReviewController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal("PlatformAdminOnly", policy?.Policy);
        var access = new Mock<IPlatformAdminAccessService>();
        access.Setup(x => x.IsPlatformAdmin("owner@example.com")).Returns(admin);
        var user = new ClaimsPrincipal(new ClaimsIdentity([
            new Claim(ClaimTypes.Role, "Owner"), new Claim(ClaimTypes.Email, "owner@example.com")], "test"));
        var context = new AuthorizationHandlerContext([new PlatformAdminRequirement()], user, null);
        await new PlatformAdminRequirementHandler(access.Object).HandleAsync(context);
        Assert.Equal(admin, context.HasSucceeded);
    }

    [Fact]
    public async Task ApprovalRequiresMatchingConfirmationAndFreshDecision()
    {
        var reviewer = Guid.NewGuid();
        var id = Guid.NewGuid();
        var service = new Mock<IAttachmentReviewService>(MockBehavior.Strict);
        var controller = new AttachmentReviewController(service.Object, Mock.Of<ICurrentUserService>(u => u.UserId == reviewer));
        Assert.IsType<BadRequestResult>(await controller.Decide(id, new("approve", null), default));
        Assert.IsType<BadRequestResult>(await controller.Decide(id, new("approve", Guid.NewGuid()), default));
        Assert.IsType<BadRequestResult>(await controller.Decide(id, new("delete", id), default));
        service.SetupSequence(s => s.DecideAsync(id, "approve", reviewer, default)).ReturnsAsync(true).ReturnsAsync(false);
        Assert.IsType<NoContentResult>(await controller.Decide(id, new("approve", id), default));
        Assert.IsType<ConflictResult>(await controller.Decide(id, new("approve", id), default));
    }

    private sealed class LocalPostgresFact : FactAttribute
    {
        public LocalPostgresFact()
        {
            if (Environment.GetEnvironmentVariable("ATTACHMENT_TEST_LOCAL") != "1")
                Skip = "Requires a disposable empty PostgreSQL database on localhost.";
        }
    }

    [LocalPostgresFact]
    public async Task ReviewProjectionAndDecisionsRoundTripInPostgres()
    {
        var port = int.Parse(Environment.GetEnvironmentVariable("PGPORT")!);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql($"Host=127.0.0.1;Port={port};Database=postgres;Pooling=false").Options;
        await using var db = new AppDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync();
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../supabase"));
        var setup = await File.ReadAllTextAsync(Path.Combine(root, "tests/attachment_review.sql"));
        var migration = await File.ReadAllTextAsync(Path.Combine(root, "migrations/attachment_review.sql"));
        var ddl = setup.Split(@"\ir")[0].Split("begin;")[1] + migration;
        await using (var command = db.Database.GetDbConnection().CreateCommand())
        {
            command.CommandText = ddl;
            await command.ExecuteNonQueryAsync();
        }
        await db.Database.ExecuteSqlRawAsync("""
            insert into storage.objects(bucket_id,name,created_at)
            values ('quotation-attachments',repeat(repeat('a',32)||'/',3)||repeat('b',32)||'.png',now()-interval '1 hour')
            """);
        var service = new AttachmentReviewService(db);
        await service.ScanAsync(default);
        var result = await service.ListAsync(1, default);
        Assert.Equal(123, result.Totals.Bytes);
        var item = Assert.Single(result.Files);
        Assert.False(item.CanApprove);
        Assert.True(await service.DecideAsync(item.Id, "keep", Guid.NewGuid(), default));
        Assert.Equal(1, (await service.ListAsync(1, default)).Totals.Kept);
        await transaction.RollbackAsync();
    }
}
