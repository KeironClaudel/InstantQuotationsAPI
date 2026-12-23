using System.Text.Json;
using InstantProforms.Api.Contracts.Proforms;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Interfaces.Persistence;
using InstantProforms.Application.Features.Proforms;
using InstantProforms.Application.Features.Proforms.UpdateProform;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace InstantProforms.Api.Controllers;

[Authorize, ApiController, Route("api/Proforms")]
public sealed class ProformAttachmentsController(ISender sender, ICurrentUserService user,
    IUnitOfWork db, IFileStorageService storage) : ControllerBase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private const int MaxBody = 26 * 1024 * 1024;

    [HttpGet("{id:guid}/attachments/{attachmentId:guid}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public async Task<IActionResult> Image(Guid id, Guid attachmentId, CancellationToken ct)
    {
        if (user.CompanyId is not Guid company) return Unauthorized();
        var quote = await db.Proforms.GetByIdWithItemsAsync(id, company, ct);
        if (quote is null || !AttachmentAccess.CanView(quote, user)) return NotFound();
        var file = quote.Attachments.SingleOrDefault(x => x.Id == attachmentId)?.StoredFile;
        if (file is null || file.CompanyId != company || !file.IsActive || file.Purpose != "QuotationAttachment")
            return NotFound();
        Response.Headers.XContentTypeOptions = "nosniff";
        if (file.ContentType is not ("image/jpeg" or "image/png")) return NotFound();
        return File(await storage.ReadQuotationImageAsync(file.RelativePath, ct), file.ContentType);
    }

    [HttpPost("with-attachments"), Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxBody), RequestFormLimits(MultipartBodyLengthLimit = 10 * 1024 * 1024)]
    [EnableRateLimiting("quotation-images")]
    public Task<IActionResult> Create([FromForm] AttachmentForm form, CancellationToken ct) =>
        SaveAsync(null, form, ct);

    [HttpPut("{id:guid}/with-attachments"), Consumes("multipart/form-data")]
    [RequestSizeLimit(MaxBody), RequestFormLimits(MultipartBodyLengthLimit = 10 * 1024 * 1024)]
    [EnableRateLimiting("quotation-images")]
    public Task<IActionResult> Update(Guid id, [FromForm] AttachmentForm form, CancellationToken ct) =>
        SaveAsync(id, form, ct);

    private async Task<IActionResult> SaveAsync(Guid? id, AttachmentForm form, CancellationToken ct)
    {
        Payload? body;
        try { body = JsonSerializer.Deserialize<Payload>(form.Payload, JsonOptions); }
        catch (JsonException) { return BadRequest(); }
        if (body?.Quotation is null || body.Attachments is null || body.Attachments.Count > AttachmentWriter.MaxImages ||
            form.Files.Count > AttachmentWriter.MaxImages || Request.Form.Files.Count != form.Files.Count ||
            form.Files.Sum(f => f.Length) > AttachmentWriter.MaxBytes) return BadRequest();

        var used = new HashSet<int>();
        var attachments = new List<AttachmentInput>();
        foreach (var item in body.Attachments)
        {
            if (item is null) return BadRequest();
            IFormFile? file = null;
            if (item.FileIndex is int index)
            {
                if (index < 0 || index >= form.Files.Count || !used.Add(index)) return BadRequest();
                file = form.Files[index];
            }
            attachments.Add(new(item.Id, item.Title, item.Description, file, item.SectionId, item.KeepOriginalResolution));
        }
        if (used.Count != form.Files.Count) return BadRequest();

        var quotation = body.Quotation.ToCommand(preserveItemIds: id.HasValue) with { Attachments = attachments };
        if (id is not Guid quoteId) return StatusCode(201, await sender.Send(quotation, ct));
        var response = await sender.Send(new UpdateProformCommand(quoteId, body.Version, quotation), ct);
        return response is null ? NotFound() : Ok(response);
    }

    private sealed record Payload(CreateProformRequest Quotation, DateTime Version, List<Entry> Attachments);
    private sealed record Entry(Guid? Id, string Title, string? Description, int? FileIndex,
        Guid? SectionId, bool KeepOriginalResolution);
}

public sealed class AttachmentForm
{
    public required string Payload { get; init; }
    public List<IFormFile> Files { get; init; } = [];
}
