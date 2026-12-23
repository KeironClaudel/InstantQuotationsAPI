using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using FluentValidation;
using InstantProforms.Application.Common.Exceptions;
using InstantProforms.Application.Features.Proforms;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;

namespace InstantProforms.Infrastructure.Services;

public sealed class ScannedImageProcessor(IConfiguration config) : IQuotationImageProcessor
{
    public Task<byte[]> ProcessAsync(IFormFile file, CancellationToken ct) => ProcessAsync(file, ct, false);
    public Task<byte[]> ProcessPlanAsync(IFormFile file, CancellationToken ct) => ProcessAsync(file, ct, true);

    private async Task<byte[]> ProcessAsync(IFormFile file, CancellationToken ct, bool original)
    {
        var host = config["Attachments:ClamAvHost"];
        if (!string.IsNullOrWhiteSpace(host))
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                using var client = new TcpClient();
                var port = int.TryParse(config["Attachments:ClamAvPort"], out var value) ? value : 3310;
                await client.ConnectAsync(host, port, timeout.Token);
                await using var stream = client.GetStream();
                await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), timeout.Token);
                await using var input = file.OpenReadStream();
                var buffer = new byte[65536];
                var header = new byte[4];
                int count;
                do
                {
                    count = await input.ReadAsync(buffer, timeout.Token);
                    BinaryPrimitives.WriteInt32BigEndian(header, count);
                    await stream.WriteAsync(header, timeout.Token);
                    if (count > 0) await stream.WriteAsync(buffer.AsMemory(0, count), timeout.Token);
                } while (count > 0);

                var response = new byte[1024];
                int length = 0;
                while (length < response.Length)
                {
                    await stream.ReadExactlyAsync(response.AsMemory(length, 1), timeout.Token);
                    if (response[length++] == 0) break;
                }
                var result = Encoding.ASCII.GetString(response, 0, length);
                if (result.EndsWith(" FOUND\0", StringComparison.Ordinal))
                    throw new ValidationException([new("Attachments", "The image did not pass malware scanning.")]);
                if (result != "stream: OK\0") throw new IOException();
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or SocketException or OperationCanceledException)
            {
                throw new ExternalServiceException("The configured malware scanner is unavailable.");
            }
        }
        return await QuotationImageProcessor.NormalizeAsync(file, ct, original);
    }
}
