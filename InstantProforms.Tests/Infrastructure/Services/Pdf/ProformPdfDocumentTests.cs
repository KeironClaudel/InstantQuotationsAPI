using InstantProforms.Application.Features.Proforms.Common;
using InstantProforms.Infrastructure.Services.Pdf;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using Xunit;
using SkiaSharp;

namespace InstantProforms.Tests.Infrastructure.Services.Pdf;

public sealed class ProformPdfDocumentTests
{
    [Fact]
    public void GeneratePdf_WhenEditorialSectionsExist_ReturnsDocumentBytes()
    {
        var bytes = Document().GeneratePdf();
        Assert.NotEmpty(bytes);
    }

    [Fact]
    public void GeneratePdf_AppendsExactlyOnePagePerImageIncludingLongCaptions()
    {
        var settings = new ImageGenerationSettings { RasterDpi = 25 };
        var baseline = Document().GenerateImages(settings).Count();
        Assert.Equal(baseline + 2, Document(true).GenerateImages(settings).Count());
    }

    [Fact]
    public void LandscapePhotosSharePagesButSectionsAndPlansStartFreshPages()
    {
        var settings = new ImageGenerationSettings { RasterDpi = 25 };
        var baseline = Document().GenerateImages(settings).Count();
        var photos = Guid.NewGuid();
        var plans = Guid.NewGuid();
        var next = Guid.NewGuid();
        var document = Document(true, [
            new("Fotos", "Lugar", "a", photos), new("Fotos", "Lugar", "b", photos),
            new("Fotos", "Lugar", "c", photos), new("Otra", null, "d", next),
            new("Planos", null, "e", plans, true), new("Planos", null, "f", plans, true)
        ]);
        Assert.Equal(baseline + 5, document.GenerateImages(settings).Count());
        Assert.NotEmpty(document.GeneratePdf());
    }

    [Fact]
    public void LandscapePhotosHaveOneLineOfWhitespaceInTheRenderedPage()
    {
        var id = Guid.NewGuid();
        var doc = Document(true, [new("Fotos", null, "1", id), new("Fotos", null, "2", id)]);
        using var page = SKBitmap.Decode(doc.GenerateImages(new ImageGenerationSettings { RasterDpi = 72 }).Last());
        var blueRows = Enumerable.Range(0, page.Height).Where(y =>
        {
            var pixel = page.GetPixel(page.Width / 2, y);
            return pixel.Blue > 220 && pixel.Red < 30 && pixel.Green < 30;
        }).ToArray();
        Assert.True(blueRows.Length > 500);
        var gap = blueRows.Zip(blueRows.Skip(1), (a, b) => b - a - 1).Max();
        Assert.InRange(gap, 13, 15);
    }

    [Fact]
    public void PlanOrientationIsPerImageEvenWithinOneSectionAndResetsForPhotos()
    {
        var section = Guid.NewGuid();
        var plan = new ProformPdfAttachment("Planos", new string('W', 1500), "a.png", section, true);
        var photo = new ProformPdfAttachment("Fotos", null, "photo.jpg", Guid.NewGuid());
        var document = Document(true, [plan, plan, plan, plan, photo], dimensions:
            [(1600, 900), (900, 1600), (800, 800), (1600, 900), (1600, 900)]);
        var pages = document.GenerateImages(new ImageGenerationSettings { RasterDpi = 36 })
            .Select(bytes =>
            {
                using var page = SKBitmap.Decode(bytes);
                return page.Width > page.Height;
            }).ToArray();
        Assert.All(pages[..^5], landscape => Assert.False(landscape));
        Assert.Equal(new[] { true, false, false, true, false }, pages[^5..]);
        Assert.NotEmpty(document.GeneratePdf());
    }

    [Fact]
    public void PdfRetainsFullPlanDimensionsEvenAboveTheDefaultRasterDpi()
    {
        var plan = new ProformPdfAttachment("Planos", null, "plan.png", Guid.NewGuid(), true);
        var pdf = Document(true, [plan], true).GeneratePdf();
        var objects = System.Text.Encoding.Latin1.GetString(pdf);
        Assert.Matches(@"/Width\s+3200\b", objects);
        Assert.Matches(@"/Height\s+450\b", objects);
    }

    private static ProformPdfDocument Document(bool withImages = false, ProformPdfAttachment[]? entries = null,
        bool fullSize = false, (int Width, int Height)[]? dimensions = null)
    {
        QuestPDF.Settings.License = LicenseType.Community;

        var model = new ProformPdfModel(
            DisplayName: "Instant Proforms",
            Website: "https://instantproforms.test",
            Phone: "2222-3333",
            Email: "hello@test.com",
            Address: "San Jose, Costa Rica",
            LogoFileName: null,
            PrimaryColor: "#123456",
            SecondaryColor: "#DDE7FF",
            AccentColor: "#F5F8FF",
            CurrencySymbol: "₡",
            TaxLabel: "IVA (13%)",
            TermsAndConditions: "- Validez de 30 dias",
            ProformId: Guid.NewGuid(),
            Number: "C2026200",
            Status: "Draft",
            ClientName: "Cliente Demo",
            ClientEmail: "cliente@test.com",
            ClientPhone: "1111-2222",
            ClientIdentificationType: "PhysicalId",
            ClientIdentificationNumber: "1-2345-6789",
            TaxPercentage: 13m,
            TaxAmount: 13m,
            IssuedAtUtc: new DateTime(2026, 5, 7, 0, 0, 0, DateTimeKind.Utc),
            Location: "Escazu",
            InternalNotes: "Solo interno",
            ServiceDescription: "Primer parrafo.\n\n- Punto uno\n- Punto dos",
            ScopeOfWork: "Detalle del alcance.",
            ServiceConditions: "Condiciones del servicio.",
            PaymentConditions: "Condiciones de pago.",
            Subtotal: 100m,
            Total: 113m,
            Items: new[]
            {
                new ProformPdfItemModel(Guid.NewGuid(), "Diseno", 1m, 100m, 100m, 1)
            });

        if (!withImages) return new ProformPdfDocument(model, null);
        if (dimensions != null)
            return new ProformPdfDocument(model with { Attachments = entries }, null, dimensions.Select(size =>
            {
                using var image = new SKBitmap(size.Width, size.Height);
                image.Erase(SKColors.Blue);
                using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                return png.ToArray();
            }).ToList());
        using var bitmap = fullSize ? new SKBitmap(3200, 450) : new SKBitmap(1920, 1080);
        bitmap.Erase(SKColors.Blue);
        using var encoded = bitmap.Encode(fullSize ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 85);
        if (entries != null) return new ProformPdfDocument(model with { Attachments = entries }, null,
            entries.Select(_ => encoded.ToArray()).ToList());
        return new ProformPdfDocument(model with
        {
            Attachments = [
                new("Plano", "Exterior", "photo1"),
                new(new string('W', 150), string.Concat(Enumerable.Repeat("A\n", 750)), "photo2")
            ]
        }, null, [encoded.ToArray(), encoded.ToArray()]);
    }
}
