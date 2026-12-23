using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Interfaces.Persistence;
using InstantProforms.Application.Features.Proforms.CreateProform;
using InstantProforms.Application.Features.Proforms.Common;
using InstantProforms.Application.Features.Proforms.DownloadSharedProformPdf;
using InstantProforms.Application.Features.Proforms.GetProformById;
using InstantProforms.Application.Features.Proforms.UpdateProformStatus;
using InstantProforms.Application.Features.Proforms.UpdateProform;
using InstantProforms.Domain.Entities;
using InstantProforms.Domain.Enums;
using InstantProforms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

namespace InstantProforms.Tests.Application.Proforms.UpdateProform;

public sealed class UpdateProformTests
{
    private readonly Proform _quote = new()
    {
        Id = Guid.NewGuid(), CompanyId = Guid.NewGuid(), Number = "C-123",
        IssuedAtUtc = DateTime.UtcNow.AddDays(-5), CreatedAtUtc = DateTime.UtcNow.AddDays(-5),
        TaxPercentage = 13, ClientPhone = "1234",
        Items = [new() { Id = Guid.NewGuid() }, new() { Id = Guid.NewGuid() }]
    };
    private readonly Mock<IUnitOfWork> _db = new();
    private readonly UpdateProformCommandHandler _handler;
    private readonly UpdateProformCommand _edit;
    private readonly Mock<ICurrentUserService> _user = new();

    public UpdateProformTests()
    {
        _user.SetupGet(x => x.IsAuthenticated).Returns(true);
        _user.SetupGet(x => x.CompanyId).Returns(_quote.CompanyId);
        _db.Setup(x => x.Proforms.GetByIdWithItemsAsync(_quote.Id, _quote.CompanyId, default))
            .ReturnsAsync(_quote);
        var protector = new Mock<ISecretProtector>();
        protector.Setup(x => x.Protect(It.IsAny<string>())).Returns("ciphertext");
        _handler = new(_db.Object, _user.Object, protector.Object, null!);
        _edit = new(_quote.Id, _quote.CreatedAtUtc, new CreateProformCommand(
            null, " Nuevo ", null, null, null, " San José ", " Privado ",
            ClientIdentificationType.PhysicalId, "1-2345-6789", ProformCurrency.Dollars,
            "Servicio", "Alcance", "Condiciones", "Pago",
            [new("A", 2, 10, _quote.Items.Last().Id), new("B", 1.5m, 3.33m)]));
    }

    [Theory]
    [InlineData(ProformStatus.Draft)]
    [InlineData(ProformStatus.Rejected)]
    [InlineData(ProformStatus.Expired)]
    [InlineData(ProformStatus.Cancelled)]
    public async Task Save_UpdatesSameQuotationAsDraft(ProformStatus status)
    {
        _quote.Status = status;
        var issued = _quote.IssuedAtUtc;
        var kept = _quote.Items.Last();
        var removed = _quote.Items.First();
        var result = await _handler.Handle(_edit, default);
        Assert.NotNull(result);
        Assert.Equal(_edit.ProformId, result.ProformId);
        Assert.Equal("C-123", result.Number);
        Assert.Equal(issued, _quote.IssuedAtUtc);
        Assert.Equal(ProformStatus.Draft, _quote.Status);
        Assert.NotNull(_quote.UpdatedAtUtc);
        Assert.Equal("Nuevo", _quote.ClientName);
        Assert.Null(_quote.ClientPhone);
        Assert.Equal("ciphertext", _quote.ClientIdentificationNumberEncrypted);
        Assert.Equal("Privado", _quote.InternalNotes);
        Assert.Equal("Pago", _quote.PaymentConditions);
        Assert.Equal("Dollars", result.Currency);
        Assert.DoesNotContain(removed, _quote.Items);
        Assert.Equal(1, kept.SortOrder);
        Assert.Equal("A", kept.Description);
        Assert.Equal(5m, _quote.Items.Single(i => i.SortOrder == 2).Total);
        Assert.Equal(25m, result.Subtotal);
        Assert.Equal(13m, result.TaxPercentage);
        Assert.Equal(3.25m, result.TaxAmount);
        Assert.Equal(28.25m, result.Total);
        _db.Verify(x => x.SaveChangesAsync(default), Times.Once);
    }

    [Theory]
    [InlineData(ProformStatus.Sent)]
    [InlineData(ProformStatus.Accepted)]
    public async Task ProtectedStatus_RequiresExplicitStatusChange(ProformStatus status)
    {
        _quote.Status = status;
        await Assert.ThrowsAsync<ProformConflictException>(() => _handler.Handle(_edit, default));
        Assert.Equal(status, _quote.Status);
        _db.Verify(x => x.SaveChangesAsync(default), Times.Never);
    }

    [Fact]
    public async Task ReopeningAcceptedQuotation_RequiresFreshDetailBeforeSaving()
    {
        _quote.Status = ProformStatus.Accepted;
        _db.Setup(x => x.Proforms.GetByIdAsync(_quote.Id, _quote.CompanyId, default)).ReturnsAsync(_quote);
        var status = new UpdateProformStatusCommandHandler(_db.Object, _user.Object);
        await status.Handle(new(_quote.Id, "Rejected"), default);
        await Assert.ThrowsAsync<ProformConflictException>(() => _handler.Handle(_edit, default));

        var details = new GetProformByIdQueryHandler(_db.Object, _user.Object);
        var reopened = await details.Handle(new(_quote.Id), default);
        var result = await _handler.Handle(_edit with { Version = reopened.Version }, default);
        Assert.Equal("Draft", result?.Status);
        Assert.Equal(reopened.Number, result?.Number);
    }

    [Fact]
    public async Task StaleVersion_DoesNotOverwriteNewerDraft()
    {
        _quote.UpdatedAtUtc = DateTime.UtcNow;
        await Assert.ThrowsAsync<ProformConflictException>(() => _handler.Handle(_edit, default));
        _db.Verify(x => x.SaveChangesAsync(default), Times.Never);
    }

    [Fact]
    public async Task MissingOrOtherCompanyQuotation_CannotBeEdited()
    {
        Assert.Null(await _handler.Handle(_edit with { ProformId = Guid.NewGuid() }, default));
        _db.Verify(x => x.SaveChangesAsync(default), Times.Never);
    }

    [Fact]
    public async Task ForeignClient_CannotBeLinked()
    {
        var id = Guid.NewGuid();
        _db.Setup(x => x.Clients.GetByIdAsync(id, _quote.CompanyId, default)).ReturnsAsync((Client?)null);
        var data = _edit.Quotation with { ClientId = id };
        await Assert.ThrowsAsync<InvalidOperationException>(() => _handler.Handle(_edit with { Quotation = data }, default));
        _db.Verify(x => x.SaveChangesAsync(default), Times.Never);
    }

    [Fact]
    public async Task ActiveLink_UsesUpdatedDraftForPublicPdf()
    {
        var link = new ProformShareToken
        {
            ProformId = _quote.Id, Proform = _quote, ExpiresAtUtc = DateTime.UtcNow.AddDays(1)
        };
        _quote.ShareTokens.Add(link);
        _quote.Status = ProformStatus.Cancelled;
        var hash = new Mock<ITokenHashService>();
        hash.Setup(x => x.ComputeHash("link")).Returns("hash");
        _db.Setup(x => x.ProformShareTokens.GetByTokenHashWithProformAsync("hash", default)).ReturnsAsync(link);
        _db.Setup(x => x.CompanySettings.GetByCompanyIdAsync(_quote.CompanyId, default)).ReturnsAsync(new CompanySettings());
        var pdf = new Mock<IProformPdfService>();
        pdf.Setup(x => x.GenerateAsync(It.IsAny<ProformPdfModel>(), default)).ReturnsAsync(Array.Empty<byte>());

        await _handler.Handle(_edit, default);
        Assert.Same(link, Assert.Single(_quote.ShareTokens));
        var download = new DownloadSharedProformPdfQueryHandler(_db.Object, hash.Object, pdf.Object);
        await download.Handle(new("link"), default);
        pdf.Verify(x => x.GenerateAsync(It.Is<ProformPdfModel>(model =>
            model.ProformId == _quote.Id && model.Status == "Draft" && model.Total == 28.25m &&
            model.PaymentConditions == "Pago" && model.ClientName == "Nuevo"), default), Times.Once);
    }

    [Fact]
    public async Task EF_TracksLineReplacementAndChecksVersion()
    {
        // Inspect the real PostgreSQL model and change tracker without connecting to a database.
        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql().Options;
        using var context = new AppDbContext(options);
        context.Attach(_quote);
        var removed = _quote.Items.First();
        var kept = _quote.Items.Last();
        await _handler.Handle(_edit, default);
        context.ChangeTracker.DetectChanges();

        Assert.True(context.Entry(_quote).Property(x => x.UpdatedAtUtc).Metadata.IsConcurrencyToken);
        Assert.Equal(EntityState.Modified, context.Entry(_quote).State);
        Assert.Equal(EntityState.Deleted, context.Entry(removed).State);
        Assert.Equal(EntityState.Modified, context.Entry(kept).State);
        var added = Assert.Single(context.ChangeTracker.Entries<ProformItem>(), x => x.State == EntityState.Added);
        Assert.NotEqual(Guid.Empty, added.Entity.Id);
        Assert.Equal(_quote.Id, added.Entity.ProformId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DuplicateOrUnknownItem_IsRejectedBeforeChanges(bool duplicate)
    {
        var line = _edit.Quotation.Items.First();
        var other = duplicate ? line : line with { Id = Guid.NewGuid() };
        var data = _edit.Quotation with { Items = [line, other] };
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(
            () => _handler.Handle(_edit with { Quotation = data }, default));
        Assert.Null(_quote.UpdatedAtUtc);
        _db.Verify(x => x.SaveChangesAsync(default), Times.Never);
    }

    [Fact]
    public async Task SameClient_CanKeepHistoricalLinkAndClearContactEvenIfDeactivated()
    {
        _quote.ClientId = Guid.NewGuid();
        _db.Setup(x => x.Clients.GetByIdAsync(_quote.ClientId.Value, _quote.CompanyId, default))
            .ReturnsAsync((Client?)null);
        _quote.ClientIdentificationNumberEncrypted = "old";
        var data = _edit.Quotation with
        {
            ClientId = _quote.ClientId, ClientIdentificationType = null, ClientIdentificationNumber = null
        };
        await _handler.Handle(_edit with { Quotation = data }, default);
        Assert.Equal(data.ClientId, _quote.ClientId);
        Assert.Null(_quote.ClientPhone);
        Assert.Null(_quote.ClientIdentificationNumberEncrypted);
        _db.Verify(x => x.SaveChangesAsync(default), Times.Once);
    }

    [Fact]
    public void Edit_RejectsAmountsThatCannotBeStoredWithoutRounding()
    {
        var validator = new UpdateProformCommandValidator();
        var data = _edit.Quotation with { Items = [new("Item", 1, 1.234m)] };
        Assert.False(validator.Validate(_edit with { Quotation = data }).IsValid);
    }

    [Fact]
    public void Edit_RequiresVersionAndValidLines()
    {
        var validator = new UpdateProformCommandValidator();
        Assert.True(validator.Validate(_edit).IsValid);
        Assert.False(validator.Validate(_edit with { Version = default }).IsValid);
        Assert.False(validator.Validate(_edit with { Quotation = _edit.Quotation with { Items = [] } }).IsValid);
    }
}
