using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Domain.Entities;
using InstantProforms.Domain.Enums;

namespace InstantProforms.Application.Features.Proforms;

public static class AttachmentAccess
{
    public static bool CanView(Proform quotation, ICurrentUserService user) =>
        user.IsAuthenticated && user.UserId.HasValue && user.CompanyId == quotation.CompanyId;

    public static bool CanAdd(Proform quotation, ICurrentUserService user) =>
        CanView(quotation, user) && quotation.Status is ProformStatus.Draft or ProformStatus.Rejected
            or ProformStatus.Cancelled or ProformStatus.Expired;

    public static bool CanManage(Proform quotation, ICurrentUserService user) =>
        CanAdd(quotation, user) && (quotation.CreatedByUserId is Guid creator
            ? user.UserId == creator : user.IsCompanyOwner);
}
