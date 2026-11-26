using System.Drawing;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia.Controls;
using GitExtensions.Extensibility.Git;
using GitUI.Blame;
using GitUI.Editor;
using Microsoft.VisualStudio.Threading;

namespace GitExtensionsTests;

// parity-scaffolding: Observes the native blame surface and drives its existing runtime handlers.
internal static class BlameControlTestSupport
{
    public static Accessor GetBlameTestAccessor(this BlameControl control) => new(control);

    internal readonly struct Accessor(BlameControl control)
    {
        private BlameControl.TestAccessor Source => control.GetTestAccessor();

        public GitBlame? Blame => Source.Blame;

        public FileViewer BlameFile => Source.BlameFile;

        public Grid SplitContainer => control.FindControl<Grid>("splitContainer1")!;

        public IReadOnlyList<MenuItem> RepositoryHostMenuItems => GetRepositoryHostItems(control);

        public double AuthorMarginWidth
        {
            get
            {
                ColumnDefinition authorColumn = control.FindControl<Grid>("splitContainer2")!.ColumnDefinitions[0];
                return authorColumn.ActualWidth > 0 ? authorColumn.ActualWidth : authorColumn.Width.Value;
            }
            set => control.FindControl<Grid>("splitContainer2")!.ColumnDefinitions[0].Width = new GridLength(value);
        }

        public DateTime ArtificialOldBoundary => Source.ArtificialOldBoundary;

        public void SetBlame(GitBlame? blame)
        {
            BlameControl.TestAccessor accessor = Source;
            accessor.Blame = blame;
        }

        public void BuildAuthorLine(GitBlameLine line, StringBuilder lineBuilder, int lineLength, string dateTimeFormat,
            string filename, bool showAuthor, bool showAuthorDate, bool showOriginalFilePath, bool displayAuthorFirst)
            => Source.BuildAuthorLine(line, lineBuilder, lineLength, dateTimeFormat, filename, showAuthor,
                showAuthorDate, showOriginalFilePath, displayAuthorFirst);

        public (string gutter, string body, List<GitBlameEntry> avatars) BuildBlameContents(string filename) => Source.BuildBlameContents(filename);

        public Task LoadAvatarsAsync(IReadOnlyList<GitBlameEntry> entries, CancellationToken cancellationToken = default)
            => LoadAvatars(control, entries, GitUI.ThreadHelper.JoinableTaskFactory, cancellationToken);

        public List<GitBlameEntry> CalculateBlameGutterData(IReadOnlyList<GitBlameLine> lines) => Source.CalculateBlameGutterData(lines);

        public IReadOnlyList<Color> GetAgeBucketGradientColors() => GetAgeColors(control);

        public Color GetCommitHighlightColor() => GetThemeColor(control, "GitExtensionsBlameHighlightBrush", SystemColors.ControlLight);

        public void OpenContextMenu(string fileName, int lineIndex, ObjectId blameId, GitBlame blame)
        {
            GetFileName(control) = fileName;
            GetLineIndex(control) = lineIndex;
            GetBlameId(control) = blameId;
            SetBlame(blame);
            ContextMenuOpened(control, control.BlameAuthor.ContextMenu!, EventArgs.Empty);
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_repositoryHostMenuItems")]
    private static extern ref readonly List<MenuItem> GetRepositoryHostItems(BlameControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_fileName")]
    private static extern ref string? GetFileName(BlameControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_lineIndex")]
    private static extern ref int GetLineIndex(BlameControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_blameId")]
    private static extern ref ObjectId? GetBlameId(BlameControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "contextMenu_Opened")]
    private static extern void ContextMenuOpened(BlameControl control, object sender, EventArgs e);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadAvatarsAsync")]
    private static extern Task LoadAvatars(BlameControl control, IReadOnlyList<GitBlameEntry> entries, JoinableTaskFactory factory,
        CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetAgeBucketGradientColors")]
    private static extern Color[] GetAgeColors(BlameControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetThemeColor")]
    private static extern Color GetThemeColor(BlameControl control, string resourceKey, Color fallback);
}
