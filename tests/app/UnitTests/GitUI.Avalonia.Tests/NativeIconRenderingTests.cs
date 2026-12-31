using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitUI;
using GitUI.Compat;
using GitUI.Properties;
using GitUIPluginInterfaces;

namespace GitExtensionsTests;

[TestFixture]
[NonParallelizable]
public sealed class NativeIconRenderingTests
{
    private const string IconOnly = "gitextensions-icon-only";
    private const string ToolbarButton = "gitextensions-toolbar-button";

    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Render_should_preserve_each_opaque_png_pixel_on_checked_toolbar_items(bool templated)
    {
        Control owner = templated
            ? new IconToggleButton { IsChecked = true, Content = "Panel", Icon = Images.LayoutSidebarLeft }
            : new Button
            {
                Classes = { "checked" },
                Content = new Image { Classes = { "gitextensions-icon-16" }, Source = Images.LayoutSidebarLeft },
            };
        owner.Classes.Add(ToolbarButton);
        owner.Classes.Add(IconOnly);
        owner.Width = 23;
        owner.Height = 22;
        Canvas canvas = new() { Children = { owner } };
        Window window = new() { Width = 56, Height = 40, Content = canvas };
        try
        {
            window.Show();
            foreach (double offset in new[] { 4, 4.375 })
            {
                Canvas.SetLeft(owner, offset);
                Canvas.SetTop(owner, offset);
                window.UpdateLayout();
                Image image = owner.GetVisualDescendants().OfType<Image>().Single();
                image.Source.Should().BeSameAs(Images.LayoutSidebarLeft);
                image.Bounds.Size.Should().Be(new Size(16, 16));
                using WriteableBitmap frame = Capture(window);
                using ILockedFramebuffer pixels = frame.Lock();
                PixelPoint start = GetOrigin(image, window);
                using WriteableBitmap bitmap = new(new PixelSize(16, 16), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                using ILockedFramebuffer source = bitmap.Lock();
                Images.LayoutSidebarLeft.CopyPixels(source);
                int opaque = 0;
                for (int y = 0; y < 16; y++)
                {
                    for (int x = 0; x < 16; x++)
                    {
                        Color pixel = ReadPixel(source, x, y);
                        if (pixel.A == byte.MaxValue)
                        {
                            ReadPixel(pixels, start.X + x, start.Y + y).Should().Be(pixel, $"source pixel ({x}, {y})");
                            opaque++;
                        }
                    }
                }

                opaque.Should().Be(152);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(16)]
    [TestCase(32)]
    public void Render_should_preserve_every_png_channel_on_a_transparent_surface(int size)
    {
        Bitmap original = size == 16 ? Images.LayoutSidebarLeft : Images.DashboardFolderGit;
        Image image = new() { Width = size, Height = size, Source = original };
        Canvas canvas = new() { Children = { image } };
        Window window = new() { Width = 48, Height = 48, Content = canvas };
        try
        {
            window.Show();
            using WriteableBitmap bitmap = new(original.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using ILockedFramebuffer source = bitmap.Lock();
            original.CopyPixels(source);
            foreach (double offset in new[] { 4, 4.375 })
            {
                Canvas.SetLeft(image, offset + 0.5);
                Canvas.SetTop(image, offset);
                window.UpdateLayout();
                PixelPoint start = GetOrigin(image, window);
                using RenderTargetBitmap frame = new(new PixelSize(48, 48));
                frame.Render(canvas);
                using WriteableBitmap copy = new(frame.PixelSize, new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
                using ILockedFramebuffer pixels = copy.Lock();
                frame.CopyPixels(pixels);
                for (int y = 0; y < size; y++)
                {
                    for (int x = 0; x < size; x++)
                    {
                        ReadPixel(pixels, start.X + x, start.Y + y).Should().Be(ReadPixel(source, x, y), $"premultiplied source pixel ({x}, {y})");
                    }
                }
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Render_should_match_the_scaled_native_split_button_sampling_after_an_ancestor_moves()
    {
        IconSplitButton split = new()
        {
            Classes = { ToolbarButton, IconOnly },
            Icon = Images.LayoutSidebarLeft,
            Content = "Panel",
            Width = 32,
            Height = 22,
            UseNativeToolStripLayout = true,
        };
        Canvas canvas = new() { Children = { split } };
        Window window = new() { Width = 80, Height = 48, Content = canvas };
        try
        {
            window.Show();
            window.SetRenderScaling(1.5);
            foreach (double offset in new[] { 6, 6.375 })
            {
                Canvas.SetLeft(split, offset);
                Canvas.SetTop(split, offset);
                window.UpdateLayout();
                Image image = split.GetVisualDescendants().OfType<Image>().Single();
                image.Bounds.Size.Should().Be(new Size(16, 16));
                using WriteableBitmap frame = Capture(window);
                using ILockedFramebuffer pixels = frame.Lock();
                PixelPoint start = GetOrigin(image, window);

                // Opaque red-channel samples across the native 24-pixel ToolStrip image's sidebar edge.
                int[] expected = [201, 195, 190, 184, 177, 184, 192, 203, 230, 242, 239, 239];
                for (int i = 0; i < expected.Length; i++)
                {
                    int red = ReadPixel(pixels, start.X + 2 + i, start.Y + 12).R;
                    Math.Abs(red - expected[i]).Should().BeLessThanOrEqualTo(1, $"source sample {i}");
                }
            }

            window.SetRenderScaling(1);
            window.UpdateLayout();
            Image restored = split.GetVisualDescendants().OfType<Image>().Single();
            restored.RenderTransform.Should().BeNull();
            RenderOptions.GetBitmapInterpolationMode(restored).Should().Be(BitmapInterpolationMode.None);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(1.25, 7, 99)]
    [TestCase(1.5, 8, 125)]
    public void Render_should_clip_scaled_icon_edges_without_replacing_the_enabled_source(double scale, int row, int blue)
    {
        Image image = new() { Width = 16, Height = 16, Source = Images.FileTree };
        Canvas canvas = new() { Background = Brushes.White, Children = { image } };
        Window window = new() { Width = 40, Height = 40, Content = canvas };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            Canvas.SetLeft(image, 4.375);
            Canvas.SetTop(image, 4);
            window.UpdateLayout();
            image.Source.Should().BeSameAs(Images.FileTree);
            PixelPoint start = GetOrigin(image, window);
            int size = (int)(16 * scale);
            using WriteableBitmap frame = Capture(window);
            using ILockedFramebuffer pixels = frame.Lock();
            for (int index = 0; index < size; index++)
            {
                ReadPixel(pixels, start.X - 1, start.Y + index).Should().Be(Colors.White);
                ReadPixel(pixels, start.X + index, start.Y - 1).Should().Be(Colors.White);
            }

            // GDI+ bilinear samples the outer column against transparent pixels beyond the PNG.
            int actual = ReadPixel(pixels, start.X + size - 1, start.Y + row).B;
            Math.Abs(actual - blue).Should().BeLessThanOrEqualTo(2);
            window.SetRenderScaling(1);
            window.UpdateLayout();
            image.Clip.Should().BeNull();
            image.Source.Should().BeSameAs(Images.FileTree);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Render_should_scale_the_repository_image_list_padding_with_the_icon()
    {
        NativeTreeImageListControl image = new(Images.BranchLocalRoot) { Width = 16, Height = 16 };
        Border header = new() { Background = new SolidColorBrush(Color.FromRgb(50, 50, 50)), Child = image };
        Window window = new() { Width = 23, Height = 22, Content = header };
        try
        {
            window.Show();
            window.SetRenderScaling(1.5);
            window.UpdateLayout();
            using WriteableBitmap frame = Capture(window);
            using ILockedFramebuffer pixels = frame.Lock();
            PixelPoint start = GetOrigin(image, window);

            // The native ImageList scales a 16 by 18 padded source to 24 by 27 before masking the translucent edges.
            int[] expected = [84, 129, 229, 164, 145, 173, 166, 156, 143, 138, 141, 152, 164, 171, 171, 201, 197, 159, 168, 183, 206, 125, 92, 50];
            for (int i = 0; i < expected.Length; i++)
            {
                int green = ReadPixel(pixels, start.X + 10, start.Y + i).G;
                Math.Abs(green - expected[i]).Should().BeLessThanOrEqualTo(1, $"source sample {i}");
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(DiffListSortType.FilePath, "tvDiffFiles")]
    [TestCase(DiffListSortType.FilePathFlat, "lstFiles")]
    public void Render_should_retain_the_extra_scaled_file_status_pixel(DiffListSortType sort, string presenter)
    {
        using AppSettingsTestScope settings = new();
        DiffListSortType previous = DiffListSortService.Instance.DiffListSorting;
        using FileStatusList control = new() { GroupByRevision = false };
        Window window = new() { Width = 480, Height = 300, Content = control };
        try
        {
            DiffListSortService.Instance.DiffListSorting = sort;
            window.Show();
            window.SetRenderScaling(1.5);
            GitItemStatus file = new("added.txt") { IsTracked = true, IsNew = true };
            control.SetDiffs([new FileStatusWithDescription(null, new GitRevision(ObjectId.Random()), "Files", [file])], isFileTreeMode: false);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            ItemsControl view = control.FindControl<ItemsControl>(presenter) ?? throw new AssertionException(presenter);
            Image image = view.GetVisualDescendants().OfType<Image>().Single(icon =>
                icon.Source is NativeTreeImageListImage.ScaledImage scaled && ReferenceEquals(scaled.Original, Images.FileStatusAdded));
            image.Bounds.Size.Should().Be(new Size(16, 16));
            using WriteableBitmap frame = Capture(window);
            using ILockedFramebuffer pixels = frame.Lock();
            PixelPoint start = GetOrigin(image, window);

            // The original FileStatusList.Scale uses 25 device pixels for the same 16-pixel PNG at 150%.
            int[] expected = [204, 203, 202, 202, 201, 198, 193, 192, 194, 197, 196, 195];
            for (int i = 0; i < expected.Length; i++)
            {
                int green = ReadPixel(pixels, start.X + 5 + i, start.Y + 11).G;
                Math.Abs(green - expected[i]).Should().BeLessThanOrEqualTo(1, $"source sample {i}");
            }
        }
        finally
        {
            window.Close();
            DiffListSortService.Instance.DiffListSorting = previous;
        }
    }

    [AvaloniaTest]
    public void Render_should_mask_the_scaled_file_status_edges_and_restore_the_unscaled_source()
    {
        Image image = new() { Width = 16, Height = 16, Source = Images.FileStatusAdded };
        NativeIconRendering.SetMode(image, NativeIconMode.FileStatus);
        Border header = new() { Background = new SolidColorBrush(Color.FromRgb(50, 50, 50)), Child = image };
        Window window = new() { Width = 36, Height = 30, Content = header };
        try
        {
            window.Show();
            window.SetRenderScaling(1.5);
            window.UpdateLayout();
            using WriteableBitmap frame = Capture(window);
            using ILockedFramebuffer pixels = frame.Lock();
            PixelPoint start = GetOrigin(image, window);

            // The native added-file icon has partially transparent edges above and below its stem.
            int[] expected = [50, 112, 151, 177, 178, 176, 173, 171, 169, 165, 178, 198, 191, 173, 150, 150, 151, 152, 153, 153, 151, 128, 106, 76, 50];
            for (int i = 0; i < expected.Length; i++)
            {
                int green = ReadPixel(pixels, start.X + 10, start.Y + i).G;
                Math.Abs(green - expected[i]).Should().BeLessThanOrEqualTo(1, $"source sample {i}");
            }

            image.Source = Images.FileStatusModified;
            window.UpdateLayout();
            image.Source.Should().BeOfType<NativeTreeImageListImage.ScaledImage>().Which.Original.Should().BeSameAs(Images.FileStatusModified);
            window.SetRenderScaling(1);
            window.UpdateLayout();
            image.Source.Should().BeSameAs(Images.FileStatusModified);
            image.RenderTransform.Should().BeNull();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase(1, 32, 5, 3, 204)]
    [TestCase(1.25, 40, 7, 4, 201)]
    [TestCase(1.5, 48, 7, 4, 209)]
    public void Render_should_sample_a_large_associated_file_icon_only_once(double scale, int width, int edge, int column, int expected)
    {
        // The native document edge blends columns 5 and 6 at 96 DPI and columns 7 and 8 at 144 DPI.
        byte[] input = new byte[width * width * 4];
        for (int y = 0; y < width; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int offset = ((y * width) + x) * 4;
                input.AsSpan(offset, 3).Fill(x <= edge ? (byte)121 : (byte)250);
                input[offset + 3] = 255;
            }
        }

        using AssociatedFileBitmap source = new(width, input);
        Image image = new() { Width = 16, Height = 16, Source = source };
        NativeIconRendering.SetMode(image, NativeIconMode.FileStatus);
        Window window = new() { Width = 40, Height = 40, Content = image };
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            window.UpdateLayout();
            image.Source.Should().BeOfType<NativeTreeImageListImage.ScaledImage>().Which.Original.Should().BeSameAs(source);
            image.Bounds.Size.Should().Be(new Size(16, 16));
            using WriteableBitmap frame = Capture(window);
            using ILockedFramebuffer pixels = frame.Lock();
            PixelPoint start = GetOrigin(image, window);
            ReadPixel(pixels, start.X + column - 1, start.Y + 8).R.Should().Be(121);
            Math.Abs(ReadPixel(pixels, start.X + column, start.Y + 8).R - expected).Should().BeLessThanOrEqualTo(1);
            ReadPixel(pixels, start.X + column + 1, start.Y + 8).R.Should().Be(250);
            window.SetRenderScaling(1);
            window.UpdateLayout();
            image.Source = Images.File;
            window.UpdateLayout();
            image.Source.Should().BeSameAs(Images.File);
            image.RenderTransform.Should().BeNull();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Render_should_apply_the_scaled_tab_image_list_alpha_to_translucent_strokes()
    {
        Image image = new() { Width = 16, Height = 16, Source = Images.Diff };
        NativeTabHeaderPanel panel = new() { Children = { image }, Background = new SolidColorBrush(Color.FromRgb(50, 50, 50)) };
        Window window = new() { Width = 60, Height = 34, Content = panel };
        try
        {
            window.Show();
            image.Source.Should().BeSameAs(Images.Diff);
            window.SetRenderScaling(1.5);
            window.UpdateLayout();
            using WriteableBitmap frame = Capture(window);
            using ILockedFramebuffer pixels = frame.Lock();
            PixelPoint start = GetOrigin(image, window);

            // Blue channel through the three fine strokes of the selected Diff tab at 150%.
            int[] expected = [172, 55, 54, 145, 54, 57, 212, 57, 54, 145, 54, 50];
            for (int i = 0; i < expected.Length; i++)
            {
                int blue = ReadPixel(pixels, start.X + 5, start.Y + 12 + i).B;
                Math.Abs(blue - expected[i]).Should().BeLessThanOrEqualTo(1, $"source sample {i}");
            }

            window.SetRenderScaling(1);
            window.UpdateLayout();
            image.Source.Should().BeSameAs(Images.Diff);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public void Render_should_keep_resized_previews_on_their_original_interpolation_and_transform()
    {
        Image image = new() { Width = 32, Height = 32, Source = Images.LayoutSidebarLeft };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.LowQuality);
        Window window = new() { Width = 64, Height = 64, Content = image };
        try
        {
            window.Show();
            window.SetRenderScaling(1.5);
            window.UpdateLayout();
            AssertPreview();

            image.Width = 16;
            image.Height = 16;
            window.UpdateLayout();
            image.RenderTransform.Should().NotBeNull();
            RenderOptions.GetBitmapInterpolationMode(image).Should().Be(BitmapInterpolationMode.HighQuality);

            image.Source = Images.User80;
            window.UpdateLayout();
            AssertPreview();

            image.Source = Images.LayoutSidebarLeft;
            window.UpdateLayout();
            image.RenderTransform.Should().NotBeNull();

            image.Width = 32;
            image.Height = 32;
            window.UpdateLayout();
            AssertPreview();
        }
        finally
        {
            window.Close();
        }

        void AssertPreview()
        {
            image.Clip.Should().BeNull();
            image.RenderTransform.Should().BeNull();
            RenderOptions.GetBitmapInterpolationMode(image).Should().Be(BitmapInterpolationMode.LowQuality);
        }
    }

    private static WriteableBitmap Capture(Window window)
        => window.CaptureRenderedFrame() ?? throw new AssertionException("The rendered icon frame is missing.");

    private static PixelPoint GetOrigin(Image image, Window window)
    {
        Point origin = image.TranslatePoint(default, window) ?? throw new AssertionException("The icon is detached.");
        return new PixelPoint(
            (int)Math.Round(origin.X * window.RenderScaling, MidpointRounding.AwayFromZero),
            (int)Math.Round(origin.Y * window.RenderScaling, MidpointRounding.AwayFromZero));
    }

    private static Color ReadPixel(ILockedFramebuffer pixels, int x, int y)
    {
        uint pixel = unchecked((uint)Marshal.ReadInt32(pixels.Address, (y * pixels.RowBytes) + (x * 4)));
        return pixels.Format == PixelFormat.Bgra8888 ? Color.FromUInt32(pixel)
            : Color.FromArgb((byte)(pixel >> 24), (byte)pixel, (byte)(pixel >> 8), (byte)(pixel >> 16));
    }
}
