using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUIPluginInterfaces;
using ResourceManager;
using ResourceManager.CommitDataRenders;

namespace GitUI.UserControls;

/// <summary>
/// TODO: replace with some better looking RTF control (similar to Commit Tab in main window)
///       Tried RichTextBox: strangely it does not show any formatting, just plain text.
/// </summary>
public partial class CommitSummaryUserControl : GitExtensionsControl
{
    private const int MaxBranchTagLength = 75;
    private readonly TranslationString _noRevision = new("No revision");
    private readonly TranslationString _notAvailable = new("n/a");
    private readonly IDateFormatter _dateFormatter = new DateFormatter();
    private readonly string _tagsCaption;
    private readonly string _branchesCaption;

    // Avalonia resolves these backgrounds from the active theme resources.
    private readonly string _tagsBackColor = "GitExtensionsCommitSummaryTagsBackgroundBrush";
    private readonly string _branchesBackColor = "GitExtensionsCommitSummaryBranchesBackgroundBrush";
    private GitRevision? _revision;

    public CommitSummaryUserControl()
    {
        InitializeComponent();
        tableLayoutPanel1.SizeChanged += groupBox1_Resize;
        InitializeComplete();
        _tagsCaption = labelTagsCaption.Text ?? string.Empty;
        _branchesCaption = labelBranchesCaption.Text ?? string.Empty;
    }

    /// <summary>
    /// Gets or sets a revision for which to show a summary.
    /// </summary>
    public GitRevision? Revision
    {
        get => _revision;
        set
        {
            _revision = value;

            labelAuthorCaption.Text = ResourceManager.TranslatedStrings.Author + ":";
            labelDateCaption.Text = ResourceManager.TranslatedStrings.CommitDate + ":";
            labelTagsCaption.Text = _tagsCaption;
            labelBranchesCaption.Text = _branchesCaption;

            if (Revision is not null)
            {
                groupBox1.Header = Revision.ObjectId.ToShortString();
                labelAuthor.Text = Revision.Author;
                labelDate.Text = _dateFormatter.FormatDateAsRelativeLocal(Revision.CommitDate);
                labelMessage.Text = Revision.Subject;

                List<IGitRef> tagList = [.. Revision.Refs.Where(r => r.IsTag)];
                if (tagList.Count != 0)
                {
                    SetRefAppearance(
                        labelTags,
                        _tagsBackColor,
                        "GitExtensionsCommitSummaryTagsForegroundBrush");
                    string tagListStr = string.Join(", ", tagList.Select(h => h.LocalName)).ShortenTo(MaxBranchTagLength);
                    labelTags.Text = tagListStr;
                }
                else
                {
                    labelTags.Text = _notAvailable.Text;
                    ClearRefAppearance(labelTags);
                }

                List<IGitRef> branchesList = [.. Revision.Refs.Where(r => r.IsHead)];
                if (branchesList.Count != 0)
                {
                    SetRefAppearance(
                        labelBranches,
                        _branchesBackColor,
                        "GitExtensionsCommitSummaryBranchesForegroundBrush");
                    string branchesListStr = string.Join(", ", branchesList.Select(h => h.LocalName)).ShortenTo(MaxBranchTagLength);
                    labelBranches.Text = branchesListStr;
                }
                else
                {
                    labelBranches.Text = _notAvailable.Text;
                    ClearRefAppearance(labelBranches);
                }
            }
            else
            {
                groupBox1.Header = _noRevision.Text;
                labelAuthor.Text = "---";
                labelDate.Text = "---";
                labelMessage.Text = "---";
                labelTags.Text = "---";
                ClearRefAppearance(labelTags, "GitExtensionsKnownColorControlBrush");
                labelBranches.Text = "---";
                ClearRefAppearance(labelBranches, "GitExtensionsKnownColorControlBrush");
            }
        }
    }

    private void groupBox1_Resize(object? sender, SizeChangedEventArgs e)
    {
        // Avalonia reports the group content size through its grid. Leave room for the revision details.
        double detailsHeight = tableLayoutPanel1.RowDefinitions.Skip(1).Sum(row => row.Height.IsAbsolute ? row.Height.Value : row.MinHeight);
        labelMessage.MaxHeight = Math.Clamp(e.NewSize.Height - detailsHeight, labelMessage.MinHeight, 50);
    }

    // Avalonia constraint: dynamic resources preserve the original adapted label colors when
    // the application switches between light, dark, and custom themes at runtime.
    private static void SetRefAppearance(TextBlock label, string backgroundResourceKey, string foregroundResourceKey)
    {
        label[!TextBlock.BackgroundProperty] = new DynamicResourceExtension(backgroundResourceKey);
        label[!TextBlock.ForegroundProperty] = new DynamicResourceExtension(foregroundResourceKey);
        label.FontWeight = FontWeight.Bold;
    }

    // Avalonia stores the resolved ref emphasis on the retained label until its local values are cleared.
    private static void ClearRefAppearance(TextBlock label, string? backgroundResourceKey = null)
    {
        if (backgroundResourceKey is null)
        {
            label.ClearValue(TextBlock.BackgroundProperty);
        }
        else
        {
            label[!TextBlock.BackgroundProperty] = new DynamicResourceExtension(backgroundResourceKey);
        }

        label.ClearValue(TextBlock.ForegroundProperty);
        label.ClearValue(TextBlock.FontWeightProperty);
    }
}
