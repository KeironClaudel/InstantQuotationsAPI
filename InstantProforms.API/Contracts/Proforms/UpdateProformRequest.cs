namespace InstantProforms.Api.Contracts.Proforms;

public sealed record UpdateProformRequest(DateTime Version, CreateProformRequest Quotation);
