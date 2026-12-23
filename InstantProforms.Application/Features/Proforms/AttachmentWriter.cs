using FluentValidation;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Interfaces.Persistence;
using InstantProforms.Domain.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace InstantProforms.Application.Features.Proforms;

public sealed record AttachmentInput(Guid? Id, string Title, string? Description, IFormFile? File,
    Guid? SectionId = null, bool KeepOriginalResolution = false);
public sealed class AttachmentAccessDeniedException : Exception;

public interface IQuotationImageProcessor
{
    Task<byte[]> ProcessAsync(IFormFile file, CancellationToken ct);
    Task<byte[]> ProcessPlanAsync(IFormFile file, CancellationToken ct);
}

public sealed class AttachmentWriter(IUnitOfWork db, ICurrentUserService user,
    IQuotationImageProcessor processor, IFileStorageService storage, ILogger<AttachmentWriter> logger)
{
    public const int MaxImages = 20;
    public const int MaxBytes = 25 * 1024 * 1024;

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
                    (entry.SectionId ?? prior.Id) != (prior.SectionId ?? prior.Id) ||
                    entry.KeepOriginalResolution != prior.KeepOriginalResolution ||
                    (entry.Description ?? "") != (prior.Description ?? ""))
                    throw new AttachmentAccessDeniedException();
            }
        }

        var existing = quote.Attachments.ToDictionary(a => a.Id);
        var referenced = new HashSet<Guid>();
        if (input.Count > MaxImages || input.Any(item =>
            string.IsNullOrWhiteSpace(item.Title) || item.Title.Length > 150 || item.Description?.Length > 1500 ||
            item.Title.Any(char.IsControl) || item.Description?.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')) == true ||
            (item.Id is Guid id ? !existing.ContainsKey(id) || !referenced.Add(id) : item.File is null)))
            throw new ValidationException([new("Attachments", "Invalid or duplicate attachment, title or description.")]);

        // The wire format remains a flat ordered list for compatibility with existing drafts.
        // Each section must be contiguous and its images must agree on the shared fields.
        var keys = input.Select(a => a.SectionId ?? a.Id ?? Guid.NewGuid()).ToArray();
        var groups = new Dictionary<Guid, AttachmentInput>();
        var lockedSections = keys.Take(lockedCount).ToHashSet();
        for (var i = 0; i < input.Count; i++)
        {
            var key = keys[i];
            var item = input[i];
            if (i >= lockedCount && lockedSections.Contains(key)) throw new AttachmentAccessDeniedException();
            if (key == Guid.Empty || (!groups.TryAdd(key, item) &&
                (keys[i - 1] != key || groups[key].Title != item.Title ||
                 groups[key].Description != item.Description ||
                 groups[key].KeepOriginalResolution != item.KeepOriginalResolution)) || groups.Count > 10)
                throw new ValidationException([new("Attachments", "Invalid section or more than 10 sections.")]);
            if (item.Id is Guid id && item.File == null &&
                existing[id].KeepOriginalResolution != item.KeepOriginalResolution)
                throw new ValidationException([new("Attachments", "Select the original image again to change its resolution.")]);
        }

        // Count retained files as well as reconstructed images before the first storage write.
        var images = new Dictionary<int, byte[]>();
        long total = 0;
        for (var i = 0; i < input.Count; i++)
        {
            var item = input[i];
            if (item.File is { } file)
            {
                var bytes = item.KeepOriginalResolution ? await processor.ProcessPlanAsync(file, ct)
                    : await processor.ProcessAsync(file, ct);
                images.Add(i, bytes);
                total += bytes.Length;
            }
            else total += existing[item.Id!.Value].StoredFile?.SizeBytes ?? 0;
            if (total > MaxBytes)
                throw new ValidationException([new("Attachments", "The total attachment size exceeds 25 MiB.")]);
        }

        var sections = quote.AttachmentSections.ToDictionary(s => s.Id);
        foreach (var (key, entry) in groups)
        {
            if (lockedSections.Contains(key)) continue;
            if (!sections.TryGetValue(key, out var section))
            {
                section = new ProformAttachmentSection { Id = key, ProformId = quote.Id };
                quote.AttachmentSections.Add(section);
                sections.Add(key, section);
            }
            section.Title = entry.Title.Trim();
            section.Description = entry.Description?.Trim();
            section.KeepOriginalResolution = entry.KeepOriginalResolution;
        }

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
                attachment.SectionId = keys[i];
                attachment.Section = sections[keys[i]];
                attachment.SortOrder = i + 1;
                // Keep the original columns readable during a rolling deployment.
                attachment.Title = item.Title.Trim();
                attachment.Description = item.Description?.Trim();
                attachment.UpdatedAtUtc = DateTime.UtcNow;
                if (images.TryGetValue(i, out var bytes))
                {
                    var fileId = Guid.NewGuid();
                    var name = $"{fileId:N}" + (item.KeepOriginalResolution ? ".png" : ".jpg");
                    var path = $"{quote.CompanyId:N}/{quote.CreatedByUserId ?? user.UserId:N}/{quote.Id:N}/{name}";
                    await storage.SaveQuotationImageAsync(path, bytes, ct);
                    uploaded.Add(path);
                    if (item.Id.HasValue) retired.Add(attachment.StoredFile);
                    var stored = new StoredFile
                    {
                        Id = fileId, CompanyId = quote.CompanyId, OriginalFileName = name, StoredFileName = name,
                        RelativePath = path, SizeBytes = bytes.Length,
                        ContentType = item.KeepOriginalResolution ? "image/png" : "image/jpeg",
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
            foreach (var section in sections.Values.Where(s => !groups.ContainsKey(s.Id)))
                quote.AttachmentSections.Remove(section);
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
