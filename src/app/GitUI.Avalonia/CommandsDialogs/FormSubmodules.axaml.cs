using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Threading;
using GitCommands;
using GitCommands.Config;
using GitCommands.Git;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Configurations;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitExtUtils;
using GitExtUtils.GitUI;
using GitUI.CommandsDialogs.SubmodulesDialog;
using GitUI.Compat;
using GitUI.HelperDialogs;
using Microsoft.VisualStudio.Threading;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

// The WinForms BindingSource and DataGridView become one explicitly populated ListBox.
public partial class FormSubmodules : GitModuleForm
{
    private readonly SplitterManager _splitterManager = new(new AppSettingsPath("FormSubmodules"));
    private readonly TranslationString _removeSelectedSubmodule = new("Are you sure you want remove the selected submodule?");
    private readonly TranslationString _removeSelectedSubmoduleCaption = new("Remove");

    // Avalonia list changes are published through the owning dispatcher.
    private readonly ObservableCollection<IGitSubmoduleInfo> _modules = [];
    private readonly CancellationTokenSequence _loadSequence = new();
    private bool _splitterRegistered;

    // Native child dialogs can dispatch another operation before the current one returns.
    private bool _submoduleOperationInProgress;

    public FormSubmodules()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FormSubmodules(IGitUICommands commands)
        : base(commands, enablePositionRestore: true)
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    private void WireControls()
    {
        Pull.Icon = Properties.Images.Pull.AdaptLightness();
        Submodules.ItemTemplate = new FuncDataTemplate<IGitSubmoduleInfo>(
            (submodule, _) =>
            {
                Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,100") };
                TextBlock name = new() { Text = submodule?.Name ?? string.Empty, Margin = new Avalonia.Thickness(6, 2) };
                TextBlock status = new() { Text = submodule?.Status ?? string.Empty, Margin = new Avalonia.Thickness(6, 2) };
                Grid.SetColumn(status, 1);
                row.Children.Add(name);
                row.Children.Add(status);
                return row;
            },
            supportsRecycling: false);

        AddSubmodule.Click += AddSubmoduleClick;
        Submodules.ItemsSource = _modules;
        Submodules.SelectionChanged += (_, _) => UpdateDetails();
        SynchronizeSubmodule.Click += SynchronizeSubmoduleClick;
        UpdateSubmodule.Click += UpdateSubmoduleClick;
        RemoveSubmodule.Click += RemoveSubmoduleClick;
        Pull.Click += Pull_Click;
        UpdateDetails();
    }

    protected override void OnLoad(EventArgs e)
    {
        if (TryGetUICommands(out _))
        {
            _splitterManager.AddSplitter(splitContainer1, nameof(splitContainer1), FixedPanel.Panel1);
            _splitterManager.RestoreSplitters();
            _splitterRegistered = true;
        }

        base.OnLoad(e);
    }

    protected override void OnFormClosing(WindowClosingEventArgs e)
    {
        if (_splitterRegistered)
        {
            _splitterManager.SaveSplitters();
        }

        base.OnFormClosing(e);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (TryGetUICommands(out _))
        {
            FormSubmodulesShown(this, e);
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        Cursor = null;
        _loadSequence.Dispose();
        base.OnClosed(e);
    }

    private void AddSubmoduleClick(object? sender, EventArgs e)
    {
        RunSubmoduleOperation((commands, _) =>
        {
            using FormAddSubmodule formAddSubmodule = new(commands);
            formAddSubmodule.ShowDialog(this);
        });
    }

    private void FormSubmodulesShown(object sender, EventArgs e)
    {
        Initialize();
    }

    private void Initialize()
    {
        if (!IsVisible)
        {
            return;
        }

        string? oldLocalPath = (Submodules.SelectedItem as IGitSubmoduleInfo)?.LocalPath;
        CancellationToken cancellationToken = _loadSequence.Next();
        Cursor = new Cursor(StandardCursorType.Wait);
        _modules.Clear();
        IGitModule module = Module;

        ThreadHelper.FileAndForget(async () =>
        {
            IGitSubmoduleInfo? automaticSelection = null;
            try
            {
                await TaskScheduler.Default.SwitchTo(alwaysYield: true);
                foreach (IGitSubmoduleInfo submodule in module.GetSubmodulesInfo().WhereNotNull())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await Dispatcher.UIThread.InvokeAsync(() =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        IGitSubmoduleInfo? selection = Submodules.SelectedItem as IGitSubmoduleInfo;
                        _modules.Add(submodule);

                        // A selection made while the native list fills takes precedence over the remembered row.
                        if (selection is null || (submodule.LocalPath == oldLocalPath && ReferenceEquals(selection, automaticSelection)))
                        {
                            automaticSelection = submodule;
                            Submodules.SelectedItem = submodule;
                        }
                    }, DispatcherPriority.Normal, cancellationToken);

                    // The next enumeration step must stay off the view dispatcher.
                    await TaskScheduler.Default.SwitchTo(alwaysYield: true);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            finally
            {
                await this.SwitchToMainThreadAsync();
                if (!cancellationToken.IsCancellationRequested)
                {
                    Cursor = null;
                }
            }
        });
    }

    private void UpdateDetails()
    {
        IGitSubmoduleInfo? submodule = Submodules.SelectedItem as IGitSubmoduleInfo;
        SubModuleName.Text = submodule?.Name ?? string.Empty;
        SubModuleRemotePath.Text = submodule?.RemotePath ?? string.Empty;
        SubModuleLocalPath.Text = submodule?.LocalPath ?? string.Empty;
        SubModuleCommit.Text = submodule?.CurrentCommitId.ToString() ?? string.Empty;
        SubModuleBranch.Text = submodule?.Branch ?? string.Empty;
        SubModuleStatus.Text = submodule?.Status ?? string.Empty;
        Pull.IsEnabled = submodule is not null;
        RemoveSubmodule.IsEnabled = submodule is not null;
    }

    private void SynchronizeSubmoduleClick(object? sender, EventArgs e)
    {
        RunSubmoduleOperation((commands, module) =>
        {
            using (WaitCursorScope.Enter())
            {
                FormProcess.ShowDialog(this, commands, arguments: Commands.SubmoduleSync(SubModuleLocalPath.Text), module.WorkingDir, input: null, useDialogSettings: true);
            }
        });
    }

    private void UpdateSubmoduleClick(object? sender, EventArgs e)
    {
        RunSubmoduleOperation((commands, module) =>
        {
            using (WaitCursorScope.Enter())
            {
                FormProcess.ShowDialog(this, commands, arguments: Commands.SubmoduleUpdate(SubModuleLocalPath.Text), module.WorkingDir, input: null, useDialogSettings: true);
            }
        });
    }

    private void RemoveSubmoduleClick(object? sender, EventArgs e)
    {
        // The native confirmation can dispatch a selection update. Keep the row that was confirmed.
        if (_submoduleOperationInProgress || !IsVisible || Submodules.SelectedItem is not IGitSubmoduleInfo submodule)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        _submoduleOperationInProgress = true;
        try
        {
            if (MessageBoxes.Show(
                    this,
                    _removeSelectedSubmodule.Text,
                    _removeSelectedSubmoduleCaption.Text,
                    WinFormsShims.MessageBoxButtons.YesNo,
                    WinFormsShims.MessageBoxIcon.Warning) != WinFormsShims.DialogResult.Yes
                || !IsVisible || !ReferenceEquals(commands, UICommands) || !ReferenceEquals(module, Module))
            {
                return;
            }

            if (RemoveConfirmedSubmodule(module, submodule)
                && IsVisible && ReferenceEquals(commands, UICommands) && ReferenceEquals(module, Module))
            {
                Initialize();
            }
        }
        finally
        {
            _submoduleOperationInProgress = false;
        }
    }

    // The native confirmation hands its captured repository and row to the synchronous Git operation.
    private bool RemoveConfirmedSubmodule(IGitModule module, IGitSubmoduleInfo submodule)
    {
        using (WaitCursorScope.Enter())
        {
            string localPath = submodule.LocalPath;
            string name = submodule.Name;
            ISubmodulesConfigFile submoduleConfigFile;
            try
            {
                // Git rejects unfinished config sections that the shared config editor can skip.
                ExecutionResult validation = module.GitExecutable.Execute("config --file .gitmodules --list", throwOnErrorExit: false);
                if (!validation.ExitedSuccessfully)
                {
                    throw new GitConfigurationException(Path.Join(module.WorkingDir, ".gitmodules"), validation.StandardError, innerException: null);
                }

                submoduleConfigFile = module.GetSubmodulesConfigFile();
            }
            catch (GitConfigurationException ex)
            {
                MessageBoxes.ShowGitConfigurationExceptionMessage(this, ex);
                return false;
            }

            module.UnstageFile(localPath);
            submoduleConfigFile.RemoveConfigSection("submodule \"" + name + "\"");
            if (submoduleConfigFile.ConfigSections.Count > 0)
            {
                submoduleConfigFile.Save();
                module.StageFile(".gitmodules");
            }
            else
            {
                module.UnstageFile(".gitmodules");
            }

            module.RemoveConfigSection("submodule", name);
            return true;
        }
    }

    private void Pull_Click(object? sender, EventArgs e)
    {
        if (Submodules.SelectedItem is not IGitSubmoduleInfo submodule)
        {
            return;
        }

        RunSubmoduleOperation((commands, module) =>
        {
            IGitModule submoduleModule = module.GetSubmodule(submodule.LocalPath);
            commands.WithGitModule(submoduleModule).StartPullDialog(this);
        });
    }

    // The native modal can return after the original manager has closed or changed.
    private void RunSubmoduleOperation(Action<IGitUICommands, IGitModule> operation)
    {
        if (!IsVisible || _submoduleOperationInProgress)
        {
            return;
        }

        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        _submoduleOperationInProgress = true;
        try
        {
            operation(commands, module);
            if (IsVisible && ReferenceEquals(commands, UICommands) && ReferenceEquals(module, Module))
            {
                Initialize();
            }
        }
        finally
        {
            _submoduleOperationInProgress = false;
        }
    }

    public override void AddTranslationItems(ITranslation translation)
    {
        base.AddTranslationItems(translation);
        translation.AddTranslationItem(nameof(FormSubmodules), nameof(nameDataGridViewTextBoxColumn), "HeaderText", "Name");
        translation.AddTranslationItem(nameof(FormSubmodules), nameof(Status), "HeaderText", "Status");
    }

    public override void TranslateItems(ITranslation translation)
    {
        base.TranslateItems(translation);
        TranslateHeader(translation, nameDataGridViewTextBoxColumn, nameof(nameDataGridViewTextBoxColumn), "Name");
        TranslateHeader(translation, Status, nameof(Status), "Status");
    }

    private static void TranslateHeader(ITranslation translation, Border header, string fieldName, string defaultText)
    {
        string? text = translation.TranslateItem(nameof(FormSubmodules), fieldName, "HeaderText", () => defaultText);
        if (!string.IsNullOrEmpty(text) && header.Child is TextBlock textBlock)
        {
            textBlock.Text = text;
        }
    }
}
