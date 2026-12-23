using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Interfaces.Persistence;
using InstantProforms.Application.Features.Proforms.CreateProform;
using InstantProforms.Domain.Enums;
using MediatR;

namespace InstantProforms.Application.Features.Proforms.UpdateProform;

public sealed class UpdateProformCommandHandler(
    IUnitOfWork unitOfWork,
    ICurrentUserService currentUser,
    ISecretProtector protector,
    AttachmentWriter attachments) : IRequestHandler<UpdateProformCommand, CreateProformResponse?>
{
    public async Task<CreateProformResponse?> Handle(UpdateProformCommand request, CancellationToken cancellationToken)
    {
        if (!currentUser.IsAuthenticated || currentUser.CompanyId is not Guid companyId)
        {
            throw new InvalidOperationException("Authenticated company context was not found.");
        }

        var proform = await unitOfWork.Proforms.GetByIdWithItemsAsync(request.ProformId, companyId, cancellationToken);
        if (proform is null)
        {
            return null;
        }

        if (proform.Status is not (ProformStatus.Draft or ProformStatus.Rejected or ProformStatus.Expired or ProformStatus.Cancelled))
        {
            throw new ProformConflictException("Change the quotation status before editing.");
        }

        if (request.Version != (proform.UpdatedAtUtc ?? proform.CreatedAtUtc))
        {
            throw new ProformConflictException("The quotation has changed. Reload it before editing.");
        }

        // An existing historical link remains valid even if the client is no longer active.
        if (request.Quotation.ClientId is Guid clientId && clientId != proform.ClientId &&
            await unitOfWork.Clients.GetByIdAsync(clientId, companyId, cancellationToken) is null)
        {
            throw new InvalidOperationException("The selected client was not found.");
        }

        // An edit supplies the complete snapshot. Clearing a field must not restore the client's default.
        var now = DateTime.UtcNow;
        ProformWriter.Apply(proform, request.Quotation, protector, now);
        proform.UpdatedAtUtc = now;
        if (request.Quotation.Attachments is null)
            await unitOfWork.SaveChangesAsync(cancellationToken);
        else
            await attachments.SaveAsync(proform, request.Quotation.Attachments, cancellationToken);
        return ProformWriter.ToResponse(proform);
    }
}
