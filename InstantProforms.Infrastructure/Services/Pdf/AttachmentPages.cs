using QuestPDF.Elements;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using SkiaSharp;

namespace InstantProforms.Infrastructure.Services.Pdf;

// QuestPDF supplies the remaining height after measuring the repeated section header and footer.
internal sealed class AttachmentPages(IReadOnlyList<byte[]> images, bool plans) : IDynamicComponent<int>
{
    internal const float Gap = 14;
    public int State { get; set; }
    private readonly float[] _ratios = images.Select(bytes =>
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes, writable: false))
            ?? throw new InvalidDataException("Invalid stored image.");
        return (float)codec.Info.Height / codec.Info.Width;
    }).ToArray();

    // Stored images have already been corrected for EXIF rotation.
    public bool IsLandscape => plans && _ratios[0] < 1;

    public DynamicComponentComposeResult Compose(DynamicContext context)
    {
        var first = State;
        var available = context.AvailableSize;
        var heights = new List<float>();
        var remaining = available.Height;
        for (var i = first; i < images.Count; i++)
        {
            var height = plans ? available.Height : Math.Min(available.Height, available.Width * _ratios[i]);
            if (heights.Count > 0 && height + Gap > remaining) break;
            if (heights.Count > 0) remaining -= Gap;
            heights.Add(height);
            remaining -= height;
            if (plans) break;
        }

        var content = context.CreateElement(container => container.Width(available.Width).Column(column =>
        {
            column.Spacing(Gap);
            for (var i = 0; i < heights.Count; i++)
            {
                var image = column.Item().Height(heights[i]).AlignCenter().AlignMiddle()
                    .Image(images[first + i]);
                image.FitArea();
                if (plans) image.UseOriginalImage(true);
            }
        }));
        State = first + heights.Count;
        return new DynamicComponentComposeResult { Content = content, HasMoreContent = State < images.Count };
    }
}
