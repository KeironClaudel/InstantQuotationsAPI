using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using FluentValidation;
using InstantProforms.Application.Common.Exceptions;
using InstantProforms.Application.Common.Models;
using InstantProforms.Infrastructure.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using SkiaSharp;
using Xunit;

namespace InstantProforms.Tests.Infrastructure.Services;

public sealed class QuotationImageSecurityTests
{
    private sealed class BucketHandler(string metadata) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("/storage/v1/bucket/quotation-attachments", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(metadata, Encoding.UTF8, "application/json")
            });
        }
    }

    [Theory]
    [InlineData("{\"public\":true}")]
    [InlineData("{}")]
    public async Task RefusesUploadUnlessBucketIsPrivate(string metadata)
    {
        using var http = new HttpClient(new BucketHandler(metadata));
        var storage = new SupabaseFileStorageService(http, Options.Create(new SupabaseStorageSettings
        {
            Url = "https://storage.example.test", ServiceRoleKey = "test"
        }));
        await Assert.ThrowsAsync<ExternalServiceException>(() =>
            storage.SaveQuotationImageAsync("photo.jpg", [1, 2, 3], default));
    }

    [Theory]
    [InlineData("stream: OK\0", null)]
    [InlineData("stream: Test FOUND\0", typeof(ValidationException))]
    [InlineData("stream: ERROR\0", typeof(ExternalServiceException))]
    [InlineData("", typeof(ExternalServiceException))]
    public async Task ConfiguredScannerRequiresExplicitSuccess(string response, Type? error)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct = timeout.Token;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var scanner = new ScannedImageProcessor(new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Attachments:ClamAvHost"] = "127.0.0.1",
                ["Attachments:ClamAvPort"] = ((IPEndPoint)listener.LocalEndpoint).Port.ToString()
            }).Build());
        using var image = new SKBitmap(10, 10);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var bytes = new MemoryStream(png.ToArray());
        var file = new FormFile(bytes, 0, bytes.Length, "files", "photo.png")
            { Headers = new HeaderDictionary(), ContentType = "image/png" };

        var processing = scanner.ProcessAsync(file, ct);
        using (var client = await listener.AcceptTcpClientAsync(ct))
        {
            using var stream = client.GetStream();
            var request = new byte[10 + 4 + bytes.Length + 4];
            await stream.ReadExactlyAsync(request, ct);
            Assert.Equal("zINSTREAM\0", Encoding.ASCII.GetString(request, 0, 10));
            Assert.Equal(bytes.Length, BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(10)));
            Assert.Equal(bytes.ToArray(), request[14..^4]);
            Assert.Equal(0, BinaryPrimitives.ReadInt32BigEndian(request.AsSpan(request.Length - 4)));
            await stream.WriteAsync(Encoding.ASCII.GetBytes(response), ct);
        }
        if (error != null) await Assert.ThrowsAsync(error, () => processing);
        else Assert.NotEmpty(await processing);
    }
}
