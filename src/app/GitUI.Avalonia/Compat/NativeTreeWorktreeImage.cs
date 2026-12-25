using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using GitUI.LeftPanel;
using GitUI.Properties;
using Size = Avalonia.Size;

namespace GitUI.Compat;

/// <summary>
///  Composes the original branch and worktree assets in the repository tree's image slot.
/// </summary>
internal sealed class NativeTreeWorktreeImage(Bitmap image) : IImage
{
    private static readonly Lazy<IImage> _branch = new(() => new NativeTreeWorktreeImage(Images.BranchLocal));
    private static readonly Lazy<IImage> _mergedBranch = new(() => new NativeTreeWorktreeImage(Images.BranchLocalMerged));

    public Size Size => image.Size;

    internal static IImage Get(string key)
        => key == LocalBranchNode.BranchLocalWorktreeImageKey ? _branch.Value : _mergedBranch.Value;

    public void Draw(DrawingContext context, Rect sourceRect, Rect destRect)
    {
        NativeTreeImageListImage.Create(image).Draw(context, sourceRect, destRect);

        // A small worktree in the bottom right corner, for a branch checked out in another worktree.
        int size = image.PixelSize.Width * 5 / 8;
        double badgeSize = size * Size.Width / image.PixelSize.Width;
        double scaleX = destRect.Width / sourceRect.Width;
        double scaleY = destRect.Height / sourceRect.Height;
        Rect badge = new(
            destRect.X + ((Size.Width - badgeSize - sourceRect.X) * scaleX),
            destRect.Y + ((Size.Height - badgeSize - sourceRect.Y) * scaleY),
            badgeSize * scaleX,
            badgeSize * scaleY);
        using (context.PushClip(destRect))
        using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = BitmapInterpolationMode.HighQuality }))
        {
            context.DrawImage(Images.WorkTree, badge);
        }
    }
}
