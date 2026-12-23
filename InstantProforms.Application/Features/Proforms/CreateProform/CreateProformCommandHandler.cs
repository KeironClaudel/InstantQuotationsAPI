using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Interfaces.Persistence;
using InstantProforms.Domain.Entities;
using MediatR;

namespace InstantProforms.Application.Features.Proforms.CreateProform;

/// <summary>
/// Handles proforms creation.
/// </summary>
public sealed class CreateProformCommandHandler
    : IRequestHandler<CreateProformCommand, CreateProformResponse>
{
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentUserService _currentUserService;
    private readonly ISecretProtector _secretProtector;
    private readonly AttachmentWriter _attachments;

    /// <summary>
    /// Initializes a new instance of the <see cref="CreateProformCommandHandler"/> class.
    /// </summary>
    /// <param name="unitOfWork">The unit of work.</param>
    /// <param name="currentUserService">The current user service.</param>
    /// <param name="secretProtector">Protects the client identification snapshot.</param>
    /// <param name="attachments">Handles private attachments in the same unit of work.</param>
    public CreateProformCommandHandler(
        IUnitOfWork unitOfWork,
        ICurrentUserService currentUserService,
        ISecretProtector secretProtector,
        AttachmentWriter attachments)
    {
        _unitOfWork = unitOfWork;
        _currentUserService = currentUserService;
        _secretProtector = secretProtector;
        _attachments = attachments;
    }

    /// <inheritdoc />
    public async Task<CreateProformResponse> Handle(
        CreateProformCommand request,
        CancellationToken cancellationToken)
    {
        if (!_currentUserService.IsAuthenticated || _currentUserService.CompanyId is null)
        {
            throw new InvalidOperationException("Authenticated company context was not found.");
        }

        var companyId = _currentUserService.CompanyId.Value;
        Client? selectedClient = null;

        if (request.ClientId.HasValue)
        {
            selectedClient = await _unitOfWork.Clients.GetByIdAsync(
                request.ClientId.Value,
                companyId,
                cancellationToken);

            if (selectedClient is null)
            {
                throw new InvalidOperationException("The selected client was not found.");
            }
        }

        var settings = await _unitOfWork.CompanySettings
            .GetByCompanyIdAsync(companyId, cancellationToken);

        if (settings is null)
        {
            throw new InvalidOperationException("Company settings were not found.");
        }

        var utcNow = DateTime.UtcNow;
        var latestProform = await _unitOfWork.Proforms
            .GetLatestByCompanyAsync(companyId, cancellationToken);

        var prefixAnchorYear = settings.CreatedAtUtc.Year;
        var nextNumber = ProformNumberGenerator.GenerateNextNumber(
            latestProform?.Number,
            settings.ProformPrefix,
            prefixAnchorYear,
            utcNow.Year);
        var proform = new Proform
        {
            Id = Guid.NewGuid(),
            CompanyId = companyId,
            CreatedByUserId = _currentUserService.UserId ?? throw new UnauthorizedAccessException(),
            Number = nextNumber,
            IssuedAtUtc = utcNow,
            CreatedAtUtc = utcNow,
            TaxPercentage = settings.TaxPercentage
        };
        ProformWriter.Apply(proform, request, _secretProtector, utcNow, selectedClient);

        await _unitOfWork.Proforms.AddAsync(proform, cancellationToken);
        if (request.Attachments is null)
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        else
            await _attachments.SaveAsync(proform, request.Attachments, cancellationToken);

        return ProformWriter.ToResponse(proform);
    }
}
