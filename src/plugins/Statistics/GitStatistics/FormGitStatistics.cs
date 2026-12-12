using System.Text;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Plugins.GitStatistics.PieChart;
using GitExtUtils;
using GitExtUtils.GitUI;
using GitExtUtils.GitUI.Theming;
using GitUI;
using Microsoft;
using Microsoft.VisualStudio.Threading;
using ResourceManager;

namespace GitExtensions.Plugins.GitStatistics;

public partial class FormGitStatistics : GitExtensionsFormBase
{
    private readonly TranslationString _commits = new("{0:N0} Commits");
    private readonly TranslationString _commitsBy = new("{0:N0} Commits by {1}");
    private readonly TranslationString _linesOfCodeInFiles = new("{0:N0} Lines of code in {1} files ({2:P1})");
    private readonly TranslationString _linesOfCode = new("{0:N0} Lines of code");
    private readonly TranslationString _linesOfCodeP = new("{0:N0} Lines of code ({1:P1})");
    private readonly TranslationString _linesOfTestCode = new("{0:N0} Lines of test code");
    private readonly TranslationString _linesOfTestCodeP = new("{0:N0} Lines of test code ({1:P1})");
    private readonly TranslationString _linesOfProductionCodeP = new("{0:N0} Lines of production code ({1:P1})");
    private readonly TranslationString _blankLinesP = new("{0:N0} Blank lines ({1:P1})");
    private readonly TranslationString _commentLinesP = new("{0:N0} Comment lines ({1:P1})");
    private readonly TranslationString _linesOfDesignerFilesP = new("{0:N0} Lines in designer files ({1:P1})");

    private readonly string _codeFilePattern = "";
    private readonly bool _countSubmodules;
    private readonly IGitModule? _module;
    private readonly IGitExecutorProvider? _executorProvider;

    private LineCounter? _lineCounter;

    protected Color[] DecentColors { get; } =
            [
                Color.Red,
                Color.Yellow,
                Color.DodgerBlue,
                Color.LightGreen,
                Color.Coral,
                Color.Goldenrod,
                Color.YellowGreen,
                Color.MediumPurple,
                Color.LightGray,
                Color.Brown,
                Color.Pink,
                Color.DarkBlue,
                Color.Purple
            ];

    public string DirectoriesToIgnore { get; set; } = "";

    /// <summary>
    ///  Binds the statistics form to the repository selected by the plugin invocation.
    /// </summary>
    internal FormGitStatistics(IGitUICommands commands, string codeFilePattern, bool countSubmodules)
        : this(commands.GetRequiredService<IGitExecutorProvider>(), commands.Module, codeFilePattern, countSubmodules)
    {
    }

    public FormGitStatistics(IGitExecutorProvider executorProvider, IGitModule module, string codeFilePattern, bool countSubmodules)
        : this()
    {
        _executorProvider = executorProvider;
        _module = module;
        _codeFilePattern = codeFilePattern;
        _countSubmodules = countSubmodules;
    }

    // TranslationApp constructs the form without a repository and never starts statistics collection.
    private FormGitStatistics()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        InitializeComponent();

        splitContainer1.SplitterDistance = DpiUtil.Scale(splitContainer1.SplitterDistance);
        splitContainer2.SplitterDistance = DpiUtil.Scale(splitContainer2.SplitterDistance);
        splitContainer3.SplitterDistance = DpiUtil.Scale(splitContainer3.SplitterDistance);
        splitContainer4.SplitterDistance = DpiUtil.Scale(splitContainer4.SplitterDistance);
        splitContainer5.SplitterDistance = DpiUtil.Scale(splitContainer5.SplitterDistance);
        splitContainer6.SplitterDistance = DpiUtil.Scale(splitContainer6.SplitterDistance);
        splitContainer7.SplitterDistance = DpiUtil.Scale(splitContainer7.SplitterDistance);
        splitContainer8.SplitterDistance = DpiUtil.Scale(splitContainer8.SplitterDistance);

        TotalLinesOfCode.Font = new Font(TotalLinesOfCode.Font, FontStyle.Bold);
        TotalLinesOfCode2.Font = TotalLinesOfCode.Font;
        TotalLinesOfTestCode.Font = TotalLinesOfCode.Font;
        TotalCommits.Font = TotalLinesOfCode.Font;
        LoadingLabel.Font = TotalLinesOfCode.Font;

        InitializeComplete();
    }

    private void FormGitStatisticsSizeChanged(object? sender, EventArgs e)
    {
        SetPieStyle(CommitCountPie);
        SetPieStyle(LinesOfCodeExtensionPie);
        SetPieStyle(LinesOfCodePie);
        SetPieStyle(TestCodePie);
    }

    public void Initialize()
    {
        Validates.NotNull(_module);
        Validates.NotNull(_executorProvider);
        InitializeCommitCount(_module);
        InitializeLinesOfCode(_module, _executorProvider);
    }

    private void InitializeCommitCount(IGitModule module)
    {
        ThreadHelper.FileAndForget(async () =>
            {
                (int totalCommits, Dictionary<string, int> commitsPerUser) = module.GetCommitsByContributor();

                await this.SwitchToMainThreadAsync();

                TotalCommits.Text = string.Format(_commits.Text, totalCommits);

                StringBuilder builder = new();

                decimal[] commitCountValues = new decimal[commitsPerUser.Count];
                string[] commitCountLabels = new string[commitsPerUser.Count];
                int n = 0;
                foreach ((string user, int commits) in commitsPerUser)
                {
                    builder.AppendLine($"{commits:N0} {user}");

                    commitCountValues[n] = commits;
                    commitCountLabels[n] = string.Format(_commitsBy.Text, commits, user);
                    n++;
                }

                CommitCountPie.SetValues(commitCountValues);
                CommitCountPie.ToolTips = commitCountLabels;

                CommitStatistics.Text = builder.ToString();
            });
    }

    private void SetPieStyle(PieChartControl pie)
    {
        pie.SetLeftMargin(DpiUtil.Scale(10));
        pie.SetRightMargin(DpiUtil.Scale(10));
        pie.SetTopMargin(DpiUtil.Scale(10));
        pie.SetBottomMargin(DpiUtil.Scale(10));
        pie.SetFitChart(false);
        pie.SetEdgeColorType(EdgeColorType.DarkerThanSurface);
        pie.SetSliceRelativeHeight(0.20f);
        pie.SetColors([.. DecentColors.Select(c => c.AdaptBackColor())]);
        pie.SetShadowStyle(ShadowStyle.GradualShadow);

        if (pie.Parent!.Width > pie.Parent.Height)
        {
            pie.Height = pie.Parent.Height;
            pie.Width = pie.Parent.Height;
        }
        else
        {
            pie.Height = pie.Parent.Width;
            pie.Width = pie.Parent.Width;
        }
    }

    private void InitializeLinesOfCode(IGitModule repository, IGitExecutorProvider executorProvider)
    {
        if (_lineCounter is not null)
        {
            return;
        }

        _lineCounter = new LineCounter();
        _lineCounter.Updated += OnLineCounterUpdated;

        Task.Run(() => LoadLinesOfCode());

        void LoadLinesOfCode()
        {
            LoadLinesOfCodeForModule(repository);

            if (_countSubmodules)
            {
                IEnumerable<GitModule> submodules = repository.GetSubmodulesInfo()
                    .WhereNotNull()
                    .Select(submodule => new GitModule(executorProvider, Path.Combine(repository.WorkingDir, submodule.LocalPath)));

                foreach (GitModule submodule in submodules)
                {
                    LoadLinesOfCodeForModule(submodule);
                }
            }

            // Send 'changed' event when done
            OnLineCounterUpdated(_lineCounter, EventArgs.Empty);

            return;

            void LoadLinesOfCodeForModule(IGitModule module)
            {
                List<string> filesToCheck = [.. module
                    .GetTree(commitId: default, full: true)
                    .Select(file => Path.Combine(module.WorkingDir, file.Name))];

                _lineCounter.FindAndAnalyzeCodeFiles(_codeFilePattern, DirectoriesToIgnore, filesToCheck);
            }
        }
    }

    private void OnLineCounterUpdated(object? sender, EventArgs e)
    {
        Validates.NotNull(_lineCounter);

        // Must do this synchronously because lineCounter.LinesOfCodePerExtension might change while we are iterating over it otherwise.
        decimal[] extensionValues = new decimal[_lineCounter.LinesOfCodePerExtension.Count];
        string[] extensionLabels = new string[_lineCounter.LinesOfCodePerExtension.Count];

        List<KeyValuePair<string, int>> linesOfCodePerExtension = [.. _lineCounter.LinesOfCodePerExtension];
        linesOfCodePerExtension.Sort((first, next) => -first.Value.CompareTo(next.Value));

        int n = 0;
        StringBuilder linesOfCodePerLanguageText = new();
        foreach ((string extension, int loc) in linesOfCodePerExtension)
        {
            double percent = (double)loc / _lineCounter.CodeLineCount;
            string line = string.Format(_linesOfCodeInFiles.Text, loc, extension, percent);
            linesOfCodePerLanguageText.AppendLine(line);
            extensionValues[n] = loc;
            extensionLabels[n] = line;
            n++;
        }

        // Sync rest to UI thread
        this.InvokeAndForget(() => UpdateUI(_lineCounter, linesOfCodePerLanguageText.ToString(), extensionValues, extensionLabels));
    }

    private void UpdateUI(LineCounter lineCounter, string linesOfCodePerLanguageText, decimal[] extensionValues,
                          string[] extensionLabels)
    {
        TotalLinesOfTestCode.Text = string.Format(_linesOfTestCode.Text, lineCounter.TestCodeLineCount);

        TestCodePie.SetValues(
            [
                lineCounter.TestCodeLineCount,
                lineCounter.CodeLineCount - lineCounter.TestCodeLineCount
            ]);

        double percentTest = (double)lineCounter.TestCodeLineCount / lineCounter.CodeLineCount;
        double percentProd = (double)(lineCounter.CodeLineCount - lineCounter.TestCodeLineCount) / lineCounter.CodeLineCount;
        TestCodePie.ToolTips =
            [
                    string.Format(_linesOfTestCodeP.Text, lineCounter.TestCodeLineCount, percentTest),
                    string.Format(_linesOfProductionCodeP.Text, lineCounter.CodeLineCount - lineCounter.TestCodeLineCount, percentProd)
                ];

        TestCodeText.Text = string.Format(_linesOfTestCodeP.Text, lineCounter.TestCodeLineCount, percentTest) + Environment.NewLine +
            string.Format(_linesOfProductionCodeP.Text, lineCounter.CodeLineCount - lineCounter.TestCodeLineCount, percentProd);

        double percentBlank = (double)lineCounter.BlankLineCount / lineCounter.TotalLineCount;
        double percentComments = (double)lineCounter.CommentLineCount / lineCounter.TotalLineCount;
        double percentCode = (double)lineCounter.CodeLineCount / lineCounter.TotalLineCount;
        double percentDesigner = (double)lineCounter.DesignerLineCount / lineCounter.TotalLineCount;
        LinesOfCodePie.SetValues(
            [
                lineCounter.BlankLineCount,
                lineCounter.CommentLineCount,
                lineCounter.CodeLineCount,
                lineCounter.DesignerLineCount
            ]);

        LinesOfCodePie.ToolTips =
            [
                    string.Format(_blankLinesP.Text, lineCounter.BlankLineCount, percentBlank),
                    string.Format(_commentLinesP.Text, lineCounter.CommentLineCount, percentComments),
                    string.Format(_linesOfCodeP.Text, lineCounter.CodeLineCount, percentCode),
                    string.Format(_linesOfDesignerFilesP.Text, lineCounter.DesignerLineCount, percentDesigner)
                ];

        LinesOfCodePerTypeText.Text = string.Join(Environment.NewLine, LinesOfCodePie.ToolTips);

        LinesOfCodePerLanguageText.Text = linesOfCodePerLanguageText;

        LinesOfCodeExtensionPie.SetValues(extensionValues);
        LinesOfCodeExtensionPie.ToolTips = extensionLabels;

        TotalLinesOfCode2.Text = TotalLinesOfCode.Text = string.Format(_linesOfCode.Text, lineCounter.CodeLineCount);
    }

    private void FormGitStatisticsShown(object sender, EventArgs e)
    {
        Initialize();

        Tabs.Visible = true;
        LoadingLabel.Visible = false;

        FormGitStatisticsSizeChanged(sender, EventArgs.Empty);
        SizeChanged += FormGitStatisticsSizeChanged;
    }

    private void TabsSelectedIndexChanged(object sender, EventArgs e)
    {
        FormGitStatisticsSizeChanged(sender, EventArgs.Empty);
    }

    private void FormGitStatistics_FormClosing(object sender, FormClosingEventArgs e)
    {
        _lineCounter?.Updated -= OnLineCounterUpdated;
    }
}
