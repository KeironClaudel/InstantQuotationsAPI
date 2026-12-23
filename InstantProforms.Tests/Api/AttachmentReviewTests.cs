using System.Reflection;
using System.Security.Claims;
using InstantProforms.Api.Authorization;
using InstantProforms.Api.Controllers;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Features.Proforms;
using InstantProforms.Domain.Common;
using InstantProforms.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using SkiaSharp;
using InstantProforms.Infrastructure.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace InstantProforms.Tests.Api;

[Collection("Isolated PostgreSQL")]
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

    [Fact]
    public async Task CompanyReviewRejectsStaleMembershipAndRestrictsApprovalToManagers()
    {
        var type = typeof(CompanyAttachmentReviewController);
        Assert.NotNull(type.GetCustomAttribute<AuthorizeAttribute>());
        var write = Assert.Single(type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly),
            m => m.GetCustomAttribute<HttpGetAttribute>() == null);
        Assert.Equal("Owner,Admin", write.GetCustomAttribute<AuthorizeAttribute>()?.Roles);
        var actor = Guid.NewGuid();
        var company = Guid.NewGuid();
        var user = Mock.Of<ICurrentUserService>(u => u.UserId == actor && u.CompanyId == company);
        var review = new Mock<IAttachmentReviewService>();
        var storage = new Mock<IFileStorageService>(MockBehavior.Strict);
        var controller = new CompanyAttachmentReviewController(review.Object, user, storage.Object,
            Mock.Of<IQuotationImageProcessor>());
        Assert.IsType<ForbidResult>((await controller.List(default)).Result);
        Assert.IsType<ForbidResult>(await controller.Preview(Guid.NewGuid(), default));
        review.Verify(x => x.ListCompanyAsync(It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<int>(), default), Times.Never);
        var id = Guid.NewGuid();
        Assert.IsType<ForbidResult>(await controller.Approve(id, new(id), default));
        review.Verify(x => x.ApproveCompanyAsync(company, id, actor, default), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ManagerMustStillHoldRoleAndConfirmSpecificFile(bool isOwner)
    {
        var actor = Guid.NewGuid();
        var company = Guid.NewGuid();
        var id = Guid.NewGuid();
        var user = Mock.Of<ICurrentUserService>(u => u.UserId == actor && u.CompanyId == company && u.IsCompanyOwner == isOwner);
        var review = new Mock<IAttachmentReviewService>(MockBehavior.Strict);
        var controller = new CompanyAttachmentReviewController(review.Object, user,
            Mock.Of<IFileStorageService>(), Mock.Of<IQuotationImageProcessor>());
        review.Setup(x => x.CanApproveCompanyAsync(actor, company, default)).ReturnsAsync(false);
        Assert.IsType<ForbidResult>(await controller.Approve(id, new(id), default));
        review.Setup(x => x.CanApproveCompanyAsync(actor, company, default)).ReturnsAsync(true);
        Assert.IsType<BadRequestResult>(await controller.Approve(id, new(null), default));
        Assert.IsType<BadRequestResult>(await controller.Approve(id, new(Guid.NewGuid()), default));
        review.SetupSequence(x => x.ApproveCompanyAsync(company, id, actor, default))
            .ReturnsAsync(true).ReturnsAsync(false);
        Assert.IsType<NoContentResult>(await controller.Approve(id, new(id), default));
        Assert.IsType<ConflictResult>(await controller.Approve(id, new(id), default));
    }

    [Fact]
    public async Task EmployeeSeesOnlyAuthorizedPreviewAsNormalizedJpeg()
    {
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var id = Guid.NewGuid();
        var user = Mock.Of<ICurrentUserService>(u => u.UserId == actor && u.CompanyId == company && !u.IsCompanyOwner);
        var service = new Mock<IAttachmentReviewService>();
        service.Setup(x => x.IsActiveMemberAsync(actor, company, default)).ReturnsAsync(true);
        var path = $"{company:N}/{Guid.NewGuid():N}/{Guid.NewGuid():N}/{Guid.NewGuid():N}.png";
        service.Setup(x => x.CompanyPathAsync(company, id, default)).ReturnsAsync(path);
        var storage = new Mock<IFileStorageService>(MockBehavior.Strict);
        using var bitmap = new SKBitmap(64, 64);
        bitmap.Erase(SKColors.Green);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        storage.Setup(s => s.ReadQuotationImageAsync(path, default)).ReturnsAsync(png.ToArray());
        var controller = new CompanyAttachmentReviewController(service.Object, user, storage.Object,
            new ScannedImageProcessor(new ConfigurationBuilder().Build()))
            { ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() } };
        Assert.IsType<NotFoundResult>(await controller.Preview(Guid.NewGuid(), default));
        storage.VerifyNoOtherCalls();
        var preview = Assert.IsType<FileContentResult>(await controller.Preview(id, default));
        Assert.Equal("image/jpeg", preview.ContentType);
        Assert.Equal(0xff, preview.FileContents[0]);
        Assert.Equal(0xd8, preview.FileContents[1]);
        Assert.Equal("nosniff", controller.Response.Headers.XContentTypeOptions.ToString());
        await controller.List(default);
        service.Verify(x => x.ListCompanyAsync(company, false, 1, default), Times.Once);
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
        var companyA = Guid.Parse(new string('a', 32));
        var companyB = Guid.Parse(new string('c', 32));
        var actor = Guid.NewGuid();
        await db.Database.ExecuteSqlRawAsync("""
            alter table "Companies" add "IsActive" boolean;
            create table "Roles" ("Id" uuid primary key, "IsActive" boolean);
            create table "Users" ("Id" uuid primary key, "CompanyId" uuid, "IsActive" boolean, "RoleId" uuid);
            """);
        await db.Database.ExecuteSqlAsync($"""
            insert into "Companies" ("Id","Name","IsActive") values ({companyA},'Company A',true),({companyB},'Company B',true);
            insert into "Roles" values ({RoleIds.Owner},true),({RoleIds.Admin},true),({RoleIds.Employee},true);
            insert into "Users" values ({actor},{companyA},true,{RoleIds.Employee});
            """);
        Assert.True(await service.IsActiveMemberAsync(actor, companyA, default));
        Assert.False(await service.IsActiveMemberAsync(actor, companyB, default));
        await db.Database.ExecuteSqlRawAsync("""update "Users" set "IsActive"=false""");
        Assert.False(await service.IsActiveMemberAsync(actor, companyA, default));
        await db.Database.ExecuteSqlRawAsync("""
            update "Users" set "IsActive"=true;
            update "Companies" set "IsActive"=false;
            """);
        Assert.False(await service.IsActiveMemberAsync(actor, companyA, default));
        await db.Database.ExecuteSqlRawAsync("""update "Companies" set "IsActive"=true""");
        await db.Database.ExecuteSqlRawAsync("""
            insert into storage.objects(bucket_id,name,created_at) values
            ('quotation-attachments',repeat(repeat('c',32)||'/',3)||repeat('d',32)||'.jpg',now()-interval '1 hour'),
            ('quotation-attachments','unattributed.png',now()-interval '1 hour');
            update attachment_ops.cases set first_seen=now()-interval '8 days';
            """);
        await service.ScanAsync(default);
        Assert.True(await service.DecideAsync(item.Id, "reopen", Guid.NewGuid(), default));
        var global = await service.ListAsync(1, default);
        Assert.Equal(3, global.Totals.Count);
        Assert.True(global.Files.Single(f => f.Id == item.Id).CanApprove);
        var first = await service.ListCompanyAsync(companyA, false, 1, default);
        var second = await service.ListCompanyAsync(companyB, false, 1, default);
        Assert.Equal(new ReviewTotals(1, 123, 1, 0, 0, 0), first.Totals);
        Assert.Equal(first.Totals, second.Totals);
        Assert.Equal(item.Id, Assert.Single(first.Files).Id);
        Assert.False(first.Files[0].CanApprove);
        Assert.NotEqual(item.Id, Assert.Single(second.Files).Id);
        Assert.Empty((await service.ListCompanyAsync(companyA, false, 2, default)).Files);
        Assert.Empty((await service.ListCompanyAsync(Guid.NewGuid(), false, 1, default)).Files);
        Assert.Null(await service.CompanyPathAsync(companyB, item.Id, default));
        Assert.NotNull(await service.CompanyPathAsync(companyA, item.Id, default));
        var otherId = second.Files[0].Id;
        Assert.False(await service.CanApproveCompanyAsync(actor, companyA, default));
        Assert.False(await service.ApproveCompanyAsync(companyA, item.Id, actor, default));
        await db.Database.ExecuteSqlAsync($"""update "Users" set "RoleId"={RoleIds.Owner}""");
        Assert.True(await service.CanApproveCompanyAsync(actor, companyA, default));
        Assert.False(await service.CanApproveCompanyAsync(actor, companyB, default));
        var ownerPage = await service.ListCompanyAsync(companyA, true, 1, default);
        Assert.True(ownerPage.CanAuthorizeDeletion);
        Assert.True(Assert.Single(ownerPage.Files).CanApprove);
        await db.Database.ExecuteSqlRawAsync("update attachment_ops.cases set first_seen=now()");
        Assert.False(await service.ApproveCompanyAsync(companyA, item.Id, actor, default));
        await db.Database.ExecuteSqlRawAsync("update attachment_ops.cases set first_seen=now()-interval '8 days'");
        Assert.False(await service.ApproveCompanyAsync(companyA, otherId, actor, default));
        Assert.False(await service.ApproveCompanyAsync(companyB, otherId, actor, default));
        await db.Database.ExecuteSqlAsync($"""update "Users" set "RoleId"={RoleIds.Admin}""");
        Assert.True(await service.CanApproveCompanyAsync(actor, companyA, default));
        Assert.False(await service.ApproveCompanyAsync(companyA, otherId, actor, default));
        Assert.False(await service.ApproveCompanyAsync(companyB, otherId, actor, default));
        Assert.True(await service.ApproveCompanyAsync(companyA, item.Id, actor, default));
        Assert.False(await service.ApproveCompanyAsync(companyA, item.Id, actor, default));
        Assert.Equal(1, (await service.ListCompanyAsync(companyA, true, 1, default)).Totals.Pending);
        Assert.Equal(0, (await service.ListCompanyAsync(companyB, false, 1, default)).Totals.Pending);
        await transaction.RollbackAsync();
    }
}
