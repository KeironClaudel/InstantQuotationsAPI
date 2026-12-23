using FluentValidation;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Interfaces.Persistence;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using InstantProforms.Infrastructure.Persistence;
using InstantProforms.Application.Features.Proforms;
using InstantProforms.Domain.Entities;
using InstantProforms.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Moq;
using SkiaSharp;
using Xunit;

namespace InstantProforms.Tests.Application.Proforms;

public sealed class AttachmentTests
{
    private readonly Guid _company = Guid.NewGuid();
    private readonly Guid _user = Guid.NewGuid();

    [Fact]
    public async Task Writer_OrdersAttachmentsAndDoesNotTrustForeignIds()
    {
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(x => x.IsAuthenticated).Returns(true);
        user.SetupGet(x => x.CompanyId).Returns(_company);
        user.SetupGet(x => x.UserId).Returns(_user);
        var quote = new Proform { Id = Guid.NewGuid(), CompanyId = _company, CreatedByUserId = _user };
        var old = new ProformAttachment { Id = Guid.NewGuid(), StoredFile = new() { Id = Guid.NewGuid(), RelativePath = "old" } };
        quote.Attachments.Add(old);
        using var context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql().Options);
        context.Attach(quote);
        var unit = new Mock<IUnitOfWork>();
        unit.Setup(x => x.StoredFiles.AddAsync(It.IsAny<StoredFile>(), default))
            .Callback<StoredFile, CancellationToken>((f, _) => context.StoredFiles.Add(f)).Returns(Task.CompletedTask);
        var images = new Mock<IQuotationImageProcessor>();
        images.Setup(x => x.ProcessAsync(It.IsAny<IFormFile>(), default)).ReturnsAsync(new byte[] { 1, 2 });
        var storage = new Mock<IFileStorageService>();
        var writer = new AttachmentWriter(unit.Object, user.Object, images.Object, storage.Object, NullLogger<AttachmentWriter>.Instance);
        await Assert.ThrowsAsync<ValidationException>(() => writer.SaveAsync(quote, [new(Guid.NewGuid(), "foreign", null, null)], default));
        await Assert.ThrowsAsync<ValidationException>(() => writer.SaveAsync(quote,
            Enumerable.Repeat(new AttachmentInput(null, "file", null, Upload([1], "file.jpg", "image/jpeg")), 11).ToList(), default));
        user.SetupGet(x => x.UserId).Returns(Guid.NewGuid());
        await Assert.ThrowsAsync<AttachmentAccessDeniedException>(() => writer.SaveAsync(quote, [], default));
        user.SetupGet(x => x.UserId).Returns(_user);
        await writer.SaveAsync(quote, [new(null, " one ", null, Upload([1], "anything.jpg", "image/jpeg")),
            new(old.Id, "two", "caption", null)], default);
        context.ChangeTracker.DetectChanges();
        var added = quote.Attachments.Single(x => x.SortOrder == 1);
        Assert.Equal(EntityState.Added, context.Entry(added).State);
        Assert.Equal(EntityState.Added, context.Entry(added.StoredFile).State);
        Assert.StartsWith($"{_company:N}/{_user:N}/{quote.Id:N}/", added.StoredFile.RelativePath);
        Assert.Equal("one", added.Title);
        Assert.Equal(2, old.SortOrder);
        unit.Verify(x => x.SaveChangesAsync(default), Times.Once);
    }

    [Fact]
    public async Task CompanyMember_CanAppendToLegacyOrOtherUsersQuoteWithoutReplacingTheirImages()
    {
        var member = new Mock<ICurrentUserService>();
        member.SetupGet(u => u.IsAuthenticated).Returns(true);
        member.SetupGet(u => u.CompanyId).Returns(_company);
        member.SetupGet(u => u.UserId).Returns(_user);
        var db = new Mock<IUnitOfWork>();
        db.SetupGet(x => x.StoredFiles).Returns(Mock.Of<IStoredFileRepository>());
        var processor = new Mock<IQuotationImageProcessor>();
        processor.Setup(x => x.ProcessAsync(It.IsAny<IFormFile>(), default)).ReturnsAsync(new byte[] { 1 });
        var writer = new AttachmentWriter(db.Object, member.Object, processor.Object,
            Mock.Of<IFileStorageService>(), NullLogger<AttachmentWriter>.Instance);
        foreach (var creator in new Guid?[] { null, Guid.NewGuid() })
        {
            var first = new ProformAttachment { Id = Guid.NewGuid(), Title = "original", SortOrder = 1 };
            var quote = new Proform { CompanyId = _company, CreatedByUserId = creator, Attachments = [first] };
            var existing = new AttachmentInput(first.Id, first.Title, null, null);
            var extra = new AttachmentInput(null, "extra", null, Upload([1], "photo.jpg", "image/jpeg"));
            await Assert.ThrowsAsync<AttachmentAccessDeniedException>(() => writer.SaveAsync(quote, [existing with { Title = "changed" }], default));
            await Assert.ThrowsAsync<AttachmentAccessDeniedException>(() => writer.SaveAsync(quote, [extra], default));
            await writer.SaveAsync(quote, [existing, extra], default);
            Assert.Equal(2, quote.Attachments.Count);
            Assert.Equal("original", first.Title);
            Assert.Null(first.UpdatedAtUtc);
        }
        member.SetupGet(x => x.CompanyId).Returns(Guid.NewGuid());
        await Assert.ThrowsAsync<AttachmentAccessDeniedException>(() => writer.SaveAsync(
            new Proform { CompanyId = _company }, [new(null, "other", null, Upload([1], "photo.jpg", "image/jpeg"))], default));
    }

    [Fact]
    public async Task AmbiguousSaveFailureNeverDeletesTheUploadOrTheOriginal()
    {
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(x => x.IsAuthenticated).Returns(true);
        user.SetupGet(x => x.CompanyId).Returns(_company);
        user.SetupGet(x => x.UserId).Returns(_user);
        var old = new ProformAttachment { Id = Guid.NewGuid(), StoredFile = new() { RelativePath = "old" } };
        var quote = new Proform { CompanyId = _company, CreatedByUserId = _user, Attachments = [old] };
        var unit = new Mock<IUnitOfWork>();
        unit.SetupGet(x => x.StoredFiles).Returns(Mock.Of<IStoredFileRepository>());
        unit.Setup(x => x.SaveChangesAsync(default)).ThrowsAsync(new TimeoutException("commit result unknown"));
        var images = new Mock<IQuotationImageProcessor>();
        images.Setup(x => x.ProcessAsync(It.IsAny<IFormFile>(), default)).ReturnsAsync(new byte[] { 1 });
        var storage = new Mock<IFileStorageService>();
        var writer = new AttachmentWriter(unit.Object, user.Object, images.Object, storage.Object, NullLogger<AttachmentWriter>.Instance);
        await Assert.ThrowsAsync<TimeoutException>(() => writer.SaveAsync(quote,
            [new(old.Id, "replace", null, Upload([1], "random.jpg", "image/jpeg"))], default));
        storage.Verify(x => x.DeleteQuotationImageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteOnlyWithCommittedProofAndKeepSaveSuccessfulIfStorageFails(bool eligible)
    {
        var user = Mock.Of<ICurrentUserService>(u => u.UserId == _user && u.CompanyId == _company && u.IsAuthenticated);
        var file = new StoredFile { Id = Guid.NewGuid(), RelativePath = "removed" };
        var quote = new Proform { CompanyId = _company, CreatedByUserId = _user,
            Attachments = [new ProformAttachment { StoredFile = file, Id = Guid.NewGuid() }] };
        var unit = new Mock<IUnitOfWork>();
        var storage = new Mock<IFileStorageService>();
        var committed = false;
        unit.Setup(x => x.SaveChangesAsync(default)).Callback(() => committed = true).ReturnsAsync(1);
        unit.Setup(x => x.StoredFiles.CanDeleteAttachmentAsync(file.Id, file.RelativePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => committed && eligible);
        storage.Setup(x => x.DeleteQuotationImageAsync(file.RelativePath, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException());
        var writer = new AttachmentWriter(unit.Object, user, Mock.Of<IQuotationImageProcessor>(), storage.Object,
            NullLogger<AttachmentWriter>.Instance);
        await writer.SaveAsync(quote, [], default);
        Assert.False(file.IsActive);
        Assert.Empty(quote.Attachments);
        storage.Verify(x => x.DeleteQuotationImageAsync(file.RelativePath, It.IsAny<CancellationToken>()),
            eligible ? Times.Once() : Times.Never());
    }

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(false, false, false)]
    [InlineData(false, true, false)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    public void OnlyCreatorOrLegacyOwner(bool? creator, bool owner, bool allowed)
    {
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(u => u.UserId).Returns(_user);
        current.SetupGet(u => u.CompanyId).Returns(_company);
        current.SetupGet(u => u.IsAuthenticated).Returns(true);
        current.SetupGet(u => u.IsCompanyOwner).Returns(owner);
        var quote = new Proform { CompanyId = _company, CreatedByUserId = creator == null ? null : creator.Value ? _user : Guid.NewGuid() };
        Assert.Equal(allowed, AttachmentAccess.CanManage(quote, current.Object));
        Assert.True(AttachmentAccess.CanView(quote, current.Object));
        quote.CompanyId = Guid.NewGuid();
        Assert.False(AttachmentAccess.CanView(quote, current.Object));
        Assert.False(AttachmentAccess.CanManage(quote, current.Object));
    }

    private static IFormFile Upload(byte[] bytes, string name, string mime) =>
        new FormFile(new MemoryStream(bytes), 0, bytes.Length, "files", name) { Headers = new HeaderDictionary(), ContentType = mime };

    [Fact]
    public async Task ReconstructsStaticPngAsBoundedJpeg()
    {
        using var source = new SKBitmap(2400, 1200);
        source.Erase(SKColors.Red);
        using var png = source.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = await QuotationImageProcessor.NormalizeAsync(Upload(png.ToArray(), "photo.png", "image/png"), default);
        using var result = SKCodec.Create(new MemoryStream(bytes));
        Assert.Equal(SKEncodedImageFormat.Jpeg, result.EncodedFormat);
        Assert.Equal(1920, result.Info.Width);
        Assert.Equal(960, result.Info.Height);
        Assert.InRange(bytes.Length, 1, 500_000);
    }

    [Fact]
    public async Task RejectsSplitOrInconsistentSectionsAndOversizedQuotesBeforeUpload()
    {
        var member = new Mock<ICurrentUserService>();
        member.SetupGet(u => u.IsAuthenticated).Returns(true);
        member.SetupGet(u => u.CompanyId).Returns(_company);
        member.SetupGet(u => u.UserId).Returns(_user);
        var quote = new Proform { CompanyId = _company, CreatedByUserId = _user };
        var store = new Mock<IFileStorageService>(MockBehavior.Strict);
        var writer = new AttachmentWriter(Mock.Of<IUnitOfWork>(), member.Object,
            Mock.Of<IQuotationImageProcessor>(), store.Object, NullLogger<AttachmentWriter>.Instance);
        var first = new AttachmentInput(null, "A", null, Upload([1], "a.jpg", "image/jpeg"), Guid.NewGuid());
        var second = first with { SectionId = Guid.NewGuid() };
        await Assert.ThrowsAsync<ValidationException>(() => writer.SaveAsync(quote, [first, second, first], default));
        await Assert.ThrowsAsync<ValidationException>(() => writer.SaveAsync(quote, [first, first with { Title = "B" }], default));
        await Assert.ThrowsAsync<ValidationException>(() => writer.SaveAsync(quote, [first, first with { KeepOriginalResolution = true }], default));
        await Assert.ThrowsAsync<ValidationException>(() => writer.SaveAsync(quote, Enumerable.Repeat(first, 21).ToList(), default));
        var prior = new ProformAttachment { Id = Guid.NewGuid(), StoredFile = new StoredFile { SizeBytes = AttachmentWriter.MaxBytes + 1 } };
        quote.Attachments.Add(prior);
        await Assert.ThrowsAsync<ValidationException>(() => writer.SaveAsync(quote, [first with { File = null, Id = prior.Id }], default));
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PlanPreservesPixelsAndResolutionWithoutRetainingOriginalContainer()
    {
        using var source = new SKBitmap(3200, 450);
        source.Erase(SKColors.White);
        source.SetPixel(1285, 93, SKColors.Red);
        using var png = source.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = await QuotationImageProcessor.NormalizeAsync(Upload(png.ToArray(), "plan.png", "image/png"), default, true);
        Assert.Equal((byte)137, bytes[0]);
        using var result = SKBitmap.Decode(bytes);
        Assert.Equal(3200, result.Width);
        Assert.Equal(450, result.Height);
        Assert.Equal(SKColors.Red, result.GetPixel(1285, 93));
        await Assert.ThrowsAsync<ValidationException>(() =>
            QuotationImageProcessor.NormalizeAsync(Upload(png.ToArray(), "plan.jpg", "image/jpeg"), default, true));
    }

    [Fact]
    public async Task RejectsSpoofingCorruptionAndExcessiveDimensions()
    {
        using var source = new SKBitmap(100, 100);
        using var png = source.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = png.ToArray();
        foreach (var bad in new[] {
            Upload(bytes, "test.jpg", "image/jpeg"), Upload(bytes, "test.png", "text/html"),
            Upload(bytes[..12], "fake.png", "image/png"), Upload(bytes, "a.svg", "image/svg+xml"),
            Upload("<svg/>"u8.ToArray(), "a.jpg", "image/jpeg")
        })
            await Assert.ThrowsAsync<ValidationException>(() => QuotationImageProcessor.NormalizeAsync(bad, default));
        Assert.Throws<ValidationException>(() => QuotationImageProcessor.CheckDimensions(6000, 5000));
    }
}
