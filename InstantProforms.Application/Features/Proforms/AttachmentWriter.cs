using FluentValidation;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Interfaces.Persistence;
using InstantProforms.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace InstantProforms.Application.Features.Proforms;

public sealed record AttachmentInput(Guid? Id, string Title, string? Description, IFormFile? File);
public sealed class AttachmentAccessDeniedException : Exception;

public interface IQuotationImageProcessor
{
    Task<byte[]> ProcessAsync(IFormFile file, CancellationToken ct);
}

public sealed class AttachmentWriter(IUnitOfWork db, ICurrentUserService user,
    IQuotationImageProcessor processor, IFileStorageService storage, ILogger<AttachmentWriter> logger)
{
    public async Task SaveAsync(Proform quote, IReadOnlyList<AttachmentInput> input, CancellationToken ct)
    {
        if (!AttachmentAccess.CanAdd(quote, user)) throw new AttachmentAccessDeniedException();

        // Company members may append. Only the creator (legacy owner) can alter previous pages.
        var lockedCount = 0;
        if (!AttachmentAccess.CanManage(quote, user))
        {
            foreach (var prior in quote.Attachments.OrderBy(a => a.SortOrder))
            {
                if (lockedCount >= input.Count) throw new AttachmentAccessDeniedException();
                var entry = input[lockedCount++];
                if (entry.Id != prior.Id || entry.File != null || entry.Title != prior.Title ||
                    (entry.Description ?? "") != (prior.Description ?? ""))
                    throw new AttachmentAccessDeniedException();
            }
        }

        var existing = quote.Attachments.ToDictionary(a => a.Id);
        var referenced = new HashSet<Guid>();
        if (input.Count > 10 || input.Any(item =>
            string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 150 || item.Description?.Length > 1500 ||
            item.Title.Any(char.IsControl) || item.Description?.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) == true ||
            (item.Id is Guid id ? !existing.ContainsKey(id) || !referenced.Add(id) : item.File is null)))
            throw new ValidationException([new("Attachments", "Invalid or duplicate attachment, title or description.")]);

        // Validate and reconstruct all files before touching storage. No original bytes are persisted.
        var images = new Dictionary<int, byte[]>();
        for (var i = 0; i < input.Count; i++)
            if (input[i].File is { } file) images.Add(i, await processor.ProcessAsync(file, ct));

        var uploaded = new List<string>();
        var retired = new List<StoredFile>();
        try
        {
            for (var i = lockedCount; i < input.Count; i++)
            {
                var item = input[i];
                var attachment = item.Id is Guid id ? existing[id] : new ProformAttachment
                {
                    ProformId = quote.Id, CreatedAtUtc = DateTime.UtcNow
                };
                attachment.SortOrder = i + 1;
                attachment.Title = item.Title.Trim();
                attachment.Description = item.Description?.Trim();
                attachment.UpdatedAtUtc = DateTime.UtcNow;
                if (images.TryGetValue(i, out var jpeg))
                {
                    var fileId = Guid.NewGuid();
                    var name = $"{fileId:N}.jpg";
                    var path = $"{quote.CompanyId:N}/{quote.CreatedByUserId ?? user.UserId:N}/{quote.Id:N}/{name}";
                    await storage.SaveQuotationImageAsync(path, jpeg, ct);
                    uploaded.Add(path);
                    if (item.Id.HasValue) retired.Add(attachment.StoredFile);
                    var stored = new StoredFile
                    {
                        Id = fileId, CompanyId = quote.CompanyId, OriginalFileName = name, StoredFileName = name,
                        RelativePath = path, SizeBytes = jpeg.Length, ContentType = "image/jpeg",
                        Purpose = "QuotationAttachment", CreatedAtUtc = DateTime.UtcNow
                    };
                    await db.StoredFiles.AddAsync(stored, ct);
                    attachment.StoredFile = stored;
                    attachment.StoredFileId = fileId;
                }
                if (!item.Id.HasValue) quote.Attachments.Add(attachment);
            }
            foreach (var old in existing.Values.Where(a => !referenced.Contains(a.Id)))
            {
                retired.Add(old.StoredFile);
                quote.Attachments.Remove(old);
            }
            foreach (var file in retired) file.IsActive = false;
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            await CleanupAsync(uploaded);
            throw;
        }

        // Old files must still be usable if the optimistic concurrency check fails.
        await CleanupAsync(retired.Select(f => f.RelativePath));
    }

    private async Task CleanupAsync(IEnumerable<string> paths)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        foreach (var path in paths)
        {
            try { await storage.DeleteQuotationImageAsync(path, timeout.Token); }
            catch (Exception ex) { logger.LogWarning(ex, "Failed to remove private attachment {Path}", path); }
        }
    }
}
