using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Models;
using Microsoft.Extensions.Options;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using InstantProforms.Application.Common.Exceptions;
using System.Net.Http.Json;

namespace InstantProforms.Infrastructure.Services;

/// <summary>
/// Stores company assets in Supabase Storage.
/// </summary>
public sealed class SupabaseFileStorageService : IFileStorageService
{
    private static readonly IReadOnlyDictionary<string, string> ContentTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".gif"] = "image/gif",
        [".svg"] = "image/svg+xml"
    };

    private readonly HttpClient _httpClient;
    private readonly SupabaseStorageSettings _settings;
    private bool _privateBucketChecked;

    private async Task<string> PrivateBucketAsync(CancellationToken ct)
    {
        var name = _settings.AttachmentsBucketName;
        if (string.IsNullOrWhiteSpace(name) || name == _settings.BucketName)
            throw new ExternalServiceException("Quotation attachments require a separate private storage bucket.");
        var bucket = EscapePathSegment(name);
        if (!_privateBucketChecked)
        {
            using var result = await _httpClient.GetAsync($"storage/v1/bucket/{bucket}", ct);
            if (!result.IsSuccessStatusCode ||
                !(await result.Content.ReadFromJsonAsync<JsonElement>(ct)).TryGetProperty("public", out var flag) ||
                flag.ValueKind != JsonValueKind.False)
                throw new ExternalServiceException("Private quotation storage is not configured.");
            _privateBucketChecked = true;
        }
        return bucket;
    }

    private static string ImageType(string path) =>
        path.EndsWith(".png", StringComparison.Ordinal) ? "image/png" : "image/jpeg";

    public async Task SaveQuotationImageAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        var bucket = await PrivateBucketAsync(cancellationToken);
        using var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue(ImageType(path));
        using var response = await _httpClient.PostAsync($"storage/v1/object/{bucket}/{EscapeObjectPath(path)}", content, cancellationToken);
        if (!response.IsSuccessStatusCode) throw new ExternalServiceException("Quotation image upload failed.");
    }

    public async Task<byte[]> ReadQuotationImageAsync(string path, CancellationToken cancellationToken)
    {
        var bucket = await PrivateBucketAsync(cancellationToken);
        using var response = await _httpClient.GetAsync($"storage/v1/object/authenticated/{bucket}/{EscapeObjectPath(path)}",
            HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentType?.MediaType != ImageType(path))
            throw new ExternalServiceException("Quotation image could not be retrieved.");
        await response.Content.LoadIntoBufferAsync(ImageType(path) == "image/png" ? 10 * 1024 * 1024 : 500_000);
        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    public async Task DeleteQuotationImageAsync(string path, CancellationToken cancellationToken)
    {
        var bucket = await PrivateBucketAsync(cancellationToken);
        using var request = new HttpRequestMessage(HttpMethod.Delete, $"storage/v1/object/{bucket}")
        {
            Content = JsonContent.Create(new { prefixes = new[] { path } })
        };
        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="SupabaseFileStorageService"/> class.
    /// </summary>
    public SupabaseFileStorageService(
        HttpClient httpClient,
        IOptions<SupabaseStorageSettings> options)
    {
        _httpClient = httpClient;
        _settings = options.Value;

        if (string.IsNullOrWhiteSpace(_settings.Url))
        {
            throw new InvalidOperationException("SupabaseStorage:Url is required.");
        }

        if (string.IsNullOrWhiteSpace(_settings.ServiceRoleKey))
        {
            throw new InvalidOperationException("SupabaseStorage:ServiceRoleKey is required.");
        }

        if (string.IsNullOrWhiteSpace(_settings.BucketName))
        {
            throw new InvalidOperationException("SupabaseStorage:BucketName is required.");
        }

        _httpClient.BaseAddress = NormalizeBaseAddress(_settings.Url);
        _httpClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ServiceRoleKey);
        _httpClient.DefaultRequestHeaders.Remove("apikey");
        _httpClient.DefaultRequestHeaders.Add("apikey", _settings.ServiceRoleKey);
    }

    /// <inheritdoc />
    public async Task<FileStorageSaveResult> SaveCompanyLogoAsync(
        Guid companyId,
        string fileName,
        Stream content,
        CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(fileName);
        var storedFileName = $"{Guid.NewGuid()}{extension}";
        var relativePath = BuildRelativePath(companyId, storedFileName);

        using var request = new HttpRequestMessage(HttpMethod.Post, BuildObjectUri(relativePath));
        request.Headers.TryAddWithoutValidation("x-upsert", "true");

        var streamContent = new StreamContent(content);
        streamContent.Headers.ContentType = new MediaTypeHeaderValue(GetContentType(extension));
        request.Content = streamContent;

        using var response = await _httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        return new FileStorageSaveResult(storedFileName, relativePath);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(string relativePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return;
        }

        using var request = new HttpRequestMessage(HttpMethod.Delete, BuildDeleteObjectsUri())
        {
            Content = new StringContent(
                JsonSerializer.Serialize(new { prefixes = new[] { NormalizeRelativePath(relativePath) } }),
                Encoding.UTF8,
                "application/json")
        };

        using var response = await _httpClient.SendAsync(request, cancellationToken);

        if (response.IsSuccessStatusCode
            || response.StatusCode == System.Net.HttpStatusCode.NotFound
            || response.StatusCode == System.Net.HttpStatusCode.BadRequest)
        {
            return;
        }
    }

    /// <inheritdoc />
    public string? GetPublicUrl(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        if (Uri.TryCreate(relativePath, UriKind.Absolute, out var absoluteUri))
        {
            return absoluteUri.ToString();
        }

        return new Uri(_httpClient.BaseAddress!, BuildPublicObjectUri(relativePath)).ToString();
    }

    /// <inheritdoc />
    public async Task<byte[]?> GetBytesAsync(string? relativePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return null;
        }

        var requestUri = Uri.TryCreate(relativePath, UriKind.Absolute, out var absoluteUri)
            ? absoluteUri.ToString()
            : BuildObjectUri(relativePath);

        using var response = await _httpClient.GetAsync(requestUri, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return await response.Content.ReadAsByteArrayAsync(cancellationToken);
    }

    private string BuildRelativePath(Guid companyId, string storedFileName)
    {
        var companyLogosFolder = _settings.CompanyLogosFolder.Trim('/').Replace("\\", "/");
        return $"{companyLogosFolder}/{companyId}/{storedFileName}";
    }

    private string NormalizeRelativePath(string relativePath)
    {
        return relativePath.Trim().TrimStart('/').Replace("\\", "/");
    }

    private string BuildObjectUri(string relativePath)
    {
        return $"storage/v1/object/{EscapePathSegment(_settings.BucketName)}/{EscapeObjectPath(NormalizeRelativePath(relativePath))}";
    }

    private string BuildPublicObjectUri(string relativePath)
    {
        return $"storage/v1/object/public/{EscapePathSegment(_settings.BucketName)}/{EscapeObjectPath(NormalizeRelativePath(relativePath))}";
    }

    private string BuildDeleteObjectsUri()
    {
        return $"storage/v1/object/{EscapePathSegment(_settings.BucketName)}";
    }

    private static string EscapeObjectPath(string relativePath)
    {
        return string.Join(
            "/",
            relativePath
                .Replace("\\", "/")
                .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(EscapePathSegment));
    }

    private static string EscapePathSegment(string segment)
    {
        return Uri.EscapeDataString(segment);
    }

    private static string GetContentType(string extension)
    {
        return ContentTypes.TryGetValue(extension, out var contentType)
            ? contentType
            : "application/octet-stream";
    }

    private static Uri NormalizeBaseAddress(string configuredUrl)
    {
        if (!Uri.TryCreate(configuredUrl.Trim(), UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException("SupabaseStorage:Url must be a valid absolute URL.");
        }

        return new Uri(uri.GetLeftPart(UriPartial.Authority) + "/", UriKind.Absolute);
    }
}
