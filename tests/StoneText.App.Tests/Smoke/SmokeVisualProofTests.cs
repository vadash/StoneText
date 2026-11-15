using StoneText.App.Tests.Infrastructure;
using Xunit;

namespace StoneText.App.Tests.Smoke;

/// <summary>
/// The smoke marker behind the in-app visual proof: a data root beside an evidence folder
/// resolves the newest run directory, and anything else resolves nothing so production never
/// writes proof files.
/// </summary>
public sealed class SmokeVisualProofTests
{
    [Fact]
    public void Data_root_without_an_evidence_sibling_resolves_nothing()
    {
        string root = WorkPaths.NewCaseDirectory("smoke-proof-no-evidence");

        Assert.Null(SmokeVisualProof.TryResolveRunDirectory(Path.Combine(root, "data")));
    }

    [Fact]
    public void Data_root_beside_evidence_resolves_the_newest_run_directory()
    {
        string root = WorkPaths.NewCaseDirectory("smoke-proof-runs");
        string evidence = Path.Combine(root, "evidence");
        string older = Path.Combine(evidence, "20261114-000000-aaaaaaaa");
        string newer = Path.Combine(evidence, "20261115-000000-bbbbbbbb");
        Directory.CreateDirectory(older);
        Directory.CreateDirectory(newer);
        Directory.SetCreationTimeUtc(older, new DateTime(2026, 11, 14, 0, 0, 0, DateTimeKind.Utc));
        Directory.SetCreationTimeUtc(newer, new DateTime(2026, 11, 15, 0, 0, 0, DateTimeKind.Utc));

        Assert.Equal(newer, SmokeVisualProof.TryResolveRunDirectory(Path.Combine(root, "tag-data")));
    }

    [Fact]
    public void Empty_evidence_folder_resolves_nothing()
    {
        string root = WorkPaths.NewCaseDirectory("smoke-proof-empty");
        Directory.CreateDirectory(Path.Combine(root, "evidence"));

        Assert.Null(SmokeVisualProof.TryResolveRunDirectory(Path.Combine(root, "data")));
    }
    [Fact]
    public void Capture_writes_a_nonblank_dock_and_the_visible_receipt()
    {
        (int dockColors, bool receiptWritten) = StaCapture.Run(() =>
        {
            string dir = WorkPaths.NewCaseDirectory("smoke-proof-capture");
            var dock = new System.Windows.Controls.Border
            {
                Width = 200,
                Height = 100,
                Background = System.Windows.Media.Brushes.Black,
                Child = new System.Windows.Controls.TextBlock { Text = "receipt", Foreground = System.Windows.Media.Brushes.White },
            };
            var receipt = new System.Windows.Controls.Border
            {
                Width = 200,
                Height = 40,
                Background = System.Windows.Media.Brushes.White,
                Visibility = System.Windows.Visibility.Visible,
            };
            foreach (var element in new System.Windows.FrameworkElement[] { dock, receipt })
            {
                element.Measure(new System.Windows.Size(1000, 1000));
                element.Arrange(new System.Windows.Rect(element.DesiredSize));
                element.UpdateLayout();
            }
            SmokeVisualProof.Capture(dock, receipt, dir);
            return (PngColors(Path.Combine(dir, "dock.png")), File.Exists(Path.Combine(dir, "receipt.png")));
        });

        Assert.True(dockColors > 1);
        Assert.True(receiptWritten);
    }

    [Fact]
    public void Capture_skips_a_collapsed_receipt()
    {
        bool receiptWritten = StaCapture.Run(() =>
        {
            string dir = WorkPaths.NewCaseDirectory("smoke-proof-no-receipt");
            var dock = new System.Windows.Controls.Border { Width = 200, Height = 100 };
            var receipt = new System.Windows.Controls.Border { Width = 200, Height = 40, Visibility = System.Windows.Visibility.Collapsed };
            foreach (var element in new System.Windows.FrameworkElement[] { dock, receipt })
            {
                element.Measure(new System.Windows.Size(1000, 1000));
                element.Arrange(new System.Windows.Rect(element.DesiredSize));
                element.UpdateLayout();
            }
            SmokeVisualProof.Capture(dock, receipt, dir);
            return File.Exists(Path.Combine(dir, "receipt.png"));
        });

        Assert.False(receiptWritten);
    }

    private static int PngColors(string path)
    {
        var decoder = new System.Windows.Media.Imaging.PngBitmapDecoder(
            new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read),
            System.Windows.Media.Imaging.BitmapCreateOptions.None,
            System.Windows.Media.Imaging.BitmapCacheOption.OnLoad);
        var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(decoder.Frames[0], System.Windows.Media.PixelFormats.Bgr24, null, 0);
        int stride = (converted.PixelWidth * 3 + 3) & ~3;
        var pixels = new byte[stride * converted.PixelHeight];
        converted.CopyPixels(pixels, stride, 0);
        var colors = new HashSet<int>();
        for (int i = 0; i + 2 < pixels.Length; i += 3)
            colors.Add(pixels[i] | (pixels[i + 1] << 8) | (pixels[i + 2] << 16));
        return colors.Count;
    }

    /// <summary>
    /// Runs WPF rendering on a dedicated STA thread: RenderTargetBitmap needs one, and the
    /// test runner's thread is not it.
    /// </summary>
    private static class StaCapture
    {
        internal static T Run<T>(Func<T> capture)
        {
            T? result = default;
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    result = capture();
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure is not null)
                throw new Xunit.Sdk.XunitException("STA capture failed: " + failure);
            return result!;
        }
    }
}

