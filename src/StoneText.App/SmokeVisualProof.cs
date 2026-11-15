using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace StoneText.App;

/// <summary>
/// The smoke's visual proof: the app renders its own Activity dock and completion receipt as
/// PNGs beside the run JSON. The ghost desktop stays isolated, so a harness screenshot would be
/// blank; an in-app render sees the real visuals. DWM thumbnails and Desktop Duplication stay
/// fallbacks only.
/// </summary>
internal static class SmokeVisualProof
{
    /// <summary>
    /// Resolves the current run directory from the configured data root, or null outside a
    /// smoke run. The harness launches the app with the data root under its per-run smoke root,
    /// beside an evidence folder holding one subdirectory per invocation; a production data root
    /// never sits beside one, so the folder's presence is the smoke marker and no new flag is
    /// needed. The newest evidence subdirectory is the current run because invocations run one
    /// at a time and each wipes the folder first.
    /// </summary>
    internal static string? TryResolveRunDirectory(string dataRoot)
    {
        try
        {
            string? parent = Path.GetDirectoryName(Path.GetFullPath(dataRoot));
            if (parent is null)
                return null;
            string evidence = Path.Combine(parent, "evidence");
            if (!Directory.Exists(evidence))
                return null;
            string? newest = null;
            DateTime newestTime = DateTime.MinValue;
            foreach (string directory in Directory.EnumerateDirectories(evidence))
            {
                DateTime created = Directory.GetCreationTimeUtc(directory);
                if (newest is null || created > newestTime)
                {
                    newest = directory;
                    newestTime = created;
                }
            }
            return newest;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// Renders the dock beside the run JSON, and the receipt beside it when the receipt
    /// actually has size. A collapsed receipt renders nothing, so the receipt file is written
    /// only when the element shows.
    /// </summary>
    internal static void Capture(FrameworkElement dock, FrameworkElement? receipt, string runDirectory)
    {
        ArgumentNullException.ThrowIfNull(dock);
        RenderToPng(dock, Path.Combine(runDirectory, "dock.png"));
        if (receipt is not null && receipt.Visibility == Visibility.Visible && receipt.ActualWidth > 0 && receipt.ActualHeight > 0)
            RenderToPng(receipt, Path.Combine(runDirectory, "receipt.png"));
    }

    private static void RenderToPng(FrameworkElement element, string path)
    {
        int width = Math.Max(1, (int)Math.Ceiling(element.ActualWidth));
        int height = Math.Max(1, (int)Math.Ceiling(element.ActualHeight));
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
        {
            var brush = new VisualBrush(element);
            context.DrawRectangle(brush, null, new Rect(0, 0, width, height));
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(stream);
    }
}
