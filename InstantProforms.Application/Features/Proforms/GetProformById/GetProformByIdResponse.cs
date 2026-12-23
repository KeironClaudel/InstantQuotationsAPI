namespace InstantProforms.Application.Features.Proforms.GetProformById;

/// <summary>
/// Represents the details of a proform.
/// </summary>
public sealed record GetProformByIdResponse(
    Guid Id,
    string Number,
    Guid? ClientId,
    string Currency,
    string Status,
    string ClientName,
    string? ClientEmail,
    string? ClientPhone,
    string? ClientIdentificationType,
    string? ClientIdentificationNumber,
    DateTime IssuedAtUtc,
    string? Notes,
    string? Location,
    string? InternalNotes,
    string? ServiceDescription,
    string? ScopeOfWork,
    string? ServiceConditions,
    string? PaymentConditions,
    decimal Subtotal,
    decimal TaxPercentage,
    decimal TaxAmount,
    decimal Total,
    IReadOnlyCollection<GetProformByIdItemResponse> Items,
    DateTime Version,
    bool CanAddAttachments,
    bool CanManageAttachments,
    IReadOnlyList<AttachmentResponse> Attachments);

public sealed record AttachmentResponse(Guid Id, string Title, string? Description, long SizeBytes,
    Guid SectionId, bool KeepOriginalResolution);

/// <summary>
/// Represents a proform item detail.
/// </summary>
public sealed record GetProformByIdItemResponse(
    Guid Id,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal Total,
    int SortOrder);
