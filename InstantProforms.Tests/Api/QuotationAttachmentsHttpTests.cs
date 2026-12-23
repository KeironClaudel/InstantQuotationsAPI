using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using InstantProforms.Api.Controllers;
using InstantProforms.Api.Middleware;
using InstantProforms.Api.Services;
using InstantProforms.Application.Common.Interfaces;
using InstantProforms.Application.Common.Interfaces.Persistence;
using InstantProforms.Application.DependencyInjection;
using InstantProforms.Application.Features.Proforms;
using InstantProforms.Application.Features.Proforms.GetProformById;
using InstantProforms.Domain.Entities;
using InstantProforms.Infrastructure.Persistence;
using InstantProforms.Infrastructure.Persistence.Repositories;
using InstantProforms.Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using SkiaSharp;
using Xunit;

namespace InstantProforms.Tests.Api;

public class QuotationAttachmentsHttpTests
{
    [Fact]
    public async Task CreatorAndColleague_CanAppendReadAndDownload_ButOtherTenantCannot()
    {
        var company = Guid.NewGuid();
        var actor = Guid.NewGuid();
        var creator = actor;
        var tenant = company;
        var store = new Mock<IFileStorageService>();
        var objects = new Dictionary<string, byte[]>();
        store.Setup(x => x.SaveQuotationImageAsync(It.IsAny<string>(), It.IsAny<byte[]>(), It.IsAny<CancellationToken>()))
            .Callback<string, byte[], CancellationToken>((key, bytes, _) => objects.Add(key, bytes)).Returns(Task.CompletedTask);
        store.Setup(x => x.ReadQuotationImageAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string key, CancellationToken _) => Task.FromResult(objects[key]));

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var services = builder.Services;
        services.AddApplication();
        services.AddControllers().AddApplicationPart(typeof(ProformsController).Assembly);
        services.AddAuthorization();
        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddSingleton(store.Object);
        services.AddSingleton(Mock.Of<ISecretProtector>());
        services.AddScoped<AttachmentWriter>();
        services.AddScoped<IQuotationImageProcessor, ScannedImageProcessor>();
        services.AddScoped<IProformPdfService, QuestPdfProformPdfService>();
        services.AddDbContext<AppDbContext>(options => options.UseInMemoryDatabase(company.ToString()));
        services.AddScoped<IUnitOfWork>(sp =>
        {
            var db = sp.GetRequiredService<AppDbContext>();
            var unit = new Mock<IUnitOfWork>();
            unit.SetupGet(x => x.Proforms).Returns(new ProformRepository(db, sp.GetRequiredService<ISecretProtector>()));
            unit.SetupGet(x => x.StoredFiles).Returns(new StoredFileRepository(db));
            unit.Setup(x => x.CompanySettings.GetByCompanyIdAsync(company, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new CompanySettings { CompanyId = company, CreatedAtUtc = DateTime.UtcNow, DisplayName = "Test" });
            unit.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
                .Returns((CancellationToken ct) => db.SaveChangesAsync(ct));
            return unit.Object;
        });
        await using var app = builder.Build();
        app.UseMiddleware<GlobalExceptionHandlerMiddleware>();
        app.UseRouting();
        app.Use(async (ctx, next) =>
        {
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim("companyId", tenant.ToString()), new Claim(ClaimTypes.NameIdentifier, actor.ToString())
            ], "test"));
            await next();
        });
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();
        using var http = app.GetTestClient();

        var first = await http.PostAsync("/api/Proforms/with-attachments", Form(null, true));
        Assert.True(first.StatusCode == HttpStatusCode.Created, await first.Content.ReadAsStringAsync());
        var id = (await first.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("proformId").GetGuid();
        var url = $"/api/Proforms/{id}";
        actor = Guid.NewGuid();
        var detail = (await http.GetFromJsonAsync<GetProformByIdResponse>(url))!;
        Assert.True(detail.CanAddAttachments);
        Assert.False(detail.CanManageAttachments);
        var imageUrl = $"{url}/attachments/{Assert.Single(detail.Attachments).Id}";
        var image = await http.GetAsync(imageUrl);
        Assert.Equal("image/jpeg", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.OK, image.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.PutAsync(url + "/with-attachments", Form(detail, true))).StatusCode);
        var updated = (await http.GetFromJsonAsync<GetProformByIdResponse>(url))!;
        Assert.Equal(2, updated.Attachments.Count);
        Assert.Equal(HttpStatusCode.Conflict, (await http.PutAsync(url + "/with-attachments", Form(detail, true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.PutAsync(url + "/with-attachments", Form(updated, false))).StatusCode);
        var pdf = await http.GetByteArrayAsync(url + "/pdf");
        Assert.True(pdf.AsSpan().StartsWith("%PDF"u8));
        Assert.Equal(2, objects.Count);
        tenant = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(imageUrl)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.PutAsync(url + "/with-attachments", Form(updated, true))).StatusCode);
        tenant = company;
        actor = creator;
        Assert.Equal(HttpStatusCode.OK, (await http.PutAsync(url + "/with-attachments", Form(updated, false))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(imageUrl)).StatusCode);

        var empty = (await http.GetFromJsonAsync<GetProformByIdResponse>(url))!;
        var section = Guid.NewGuid();
        using var plans = Form(empty, true, section);
        Assert.Equal(HttpStatusCode.OK, (await http.PutAsync(url + "/with-attachments", plans)).StatusCode);
        var grouped = (await http.GetFromJsonAsync<GetProformByIdResponse>(url))!;
        Assert.Equal(2, grouped.Attachments.Count);
        Assert.All(grouped.Attachments, a => {
            Assert.True(a.KeepOriginalResolution);
            Assert.Equal(section, a.SectionId);
        });
        var plan = await http.GetAsync($"{url}/attachments/{grouped.Attachments[0].Id}");
        Assert.Equal("image/png", plan.Content.Headers.ContentType?.MediaType);
        Assert.True((await http.GetByteArrayAsync(url + "/pdf")).AsSpan().StartsWith("%PDF"u8));
        actor = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.Forbidden,
            (await http.PutAsync(url + "/with-attachments", Form(grouped, true, section))).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await http.PutAsync(url + "/with-attachments", Form(grouped, true))).StatusCode);
    }

    private static MultipartFormDataContent Form(GetProformByIdResponse? detail, bool append, Guid? section = null)
    {
        var form = new MultipartFormDataContent();
        var attachments = new List<object>();
        if (append)
        {
            if (detail != null) attachments.AddRange(detail.Attachments);
            using var source = new SKBitmap(320, 240);
            source.Erase(SKColors.Green);
            using var png = source.Encode(SKEncodedImageFormat.Png, 100);
            for (var i = 0; i < (section.HasValue ? 2 : 1); i++)
            {
                attachments.Add(new { title = "Inspection", description = "Image", fileIndex = i,
                    sectionId = section, keepOriginalResolution = section.HasValue });
                var content = new ByteArrayContent(png.ToArray());
                content.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(content, "files", "example.png");
            }
        }
        var payload = JsonSerializer.Serialize(new
        {
            version = detail?.Version ?? default,
            quotation = new { clientName = "Test", currency = "Dollars", items = new[] { new { description = "Line", quantity = 1, unitPrice = 20 } } },
            attachments
        });
        form.Add(new StringContent(payload), "payload");
        return form;
    }
}
