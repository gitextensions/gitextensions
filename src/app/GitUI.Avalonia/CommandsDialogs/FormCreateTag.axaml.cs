using Avalonia;
using Avalonia.Controls;
using GitCommands.Git;
using GitCommands.Git.Extensions;
using GitCommands.Git.Tag;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtensions.Shims.WinForms;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using GitUIPluginInterfaces;
using ResourceManager;

namespace GitUI.CommandsDialogs;

public sealed partial class FormCreateTag : GitModuleForm
{
    private readonly TranslationString _messageCaption = new("Tag");
    private readonly TranslationString _noRevisionSelected = new("Select 1 revision to create the tag on.");
    private readonly TranslationString _pushToCaption = new("Push tag to '{0}'");
    private static readonly TranslationString _trsLightweight = new("Lightweight tag");
    private static readonly TranslationString _trsAnnotated = new("Annotated tag");
    private static readonly TranslationString _trsSignDefault = new("Sign with default GPG");
    private static readonly TranslationString _trsSignSpecificKey = new("Sign with specific GPG");

    private readonly IGitTagController? _gitTagController;
    private string _currentRemote = "";

    // The native Git and script dialogs can dispatch another Create while a tag is being made.
    private bool _createInProgress;
    private bool _closed;

    public FormCreateTag()
    {
        InitializeComponent();
        WireEvents();
        PopulateAnnotationOptions();
        InitializeComplete();
    }

    public FormCreateTag(IGitUICommands commands, ObjectId objectId)
        : base(commands, enablePositionRestore: false)
    {
        InitializeComponent();
        WireEvents();
        PopulateAnnotationOptions();

        commitPickerSmallControl1.UICommandsSource = this;
        AcceptButton = Ok;

        InitializeComplete();

        if (objectId.IsArtificial)
        {
            objectId = default;
        }

        if (objectId.IsZero)
        {
            objectId = Module.GetCurrentCheckout();
        }

        if (!objectId.IsZero)
        {
            commitPickerSmallControl1.SetSelectedCommitHash(objectId.ToString());
        }

        _gitTagController = new GitTagController(commands);
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        FormCreateTag_Load(this, e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
    }

    // Avalonia gives the tag textbox a focus scope by the time the window opens.
    private void FormCreateTag_Load(object sender, EventArgs e)
    {
        textBoxTagName.Focus();
        _currentRemote = Module.GetCurrentRemote();
        if (string.IsNullOrEmpty(_currentRemote))
        {
            _currentRemote = "origin";
        }

        pushTag.Content = string.Format(_pushToCaption.Text, _currentRemote);
    }

    private void OkClick(object? sender, EventArgs e)
    {
        if (_closed || _createInProgress || !TryGetUICommands(out IGitUICommands? commands))
        {
            return;
        }

        IGitModule module = commands.Module;
        _createInProgress = true;
        try
        {
            bool pushRequested = pushTag.IsChecked == true;
            string tagName = CreateTag();
            if (string.IsNullOrEmpty(tagName) || !OwnsCreation())
            {
                return;
            }

            if (pushRequested)
            {
                PushTag(tagName);
            }

            if (OwnsCreation())
            {
                DialogResult = DialogResult.OK;
            }
        }
        catch (Exception ex)
        {
            if (OwnsCreation())
            {
                MessageBoxes.Show(this, ex.Message, TranslatedStrings.Error, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
        finally
        {
            _createInProgress = false;
        }

        // The native create process can return to a different repository while the Tag window remains open.
        bool OwnsCreation() => !_closed && TryGetUICommands(out IGitUICommands? current)
            && ReferenceEquals(commands, current) && ReferenceEquals(module, current.Module);
    }

    private string CreateTag()
    {
        ObjectId objectId = commitPickerSmallControl1.SelectedObjectId;
        if (objectId.IsZero)
        {
            MessageBoxes.Show(this, _noRevisionSelected.Text, _messageCaption.Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return "";
        }

        GitCreateTagArgs createTagArgs = new(
            textBoxTagName.Text ?? string.Empty,
            objectId,
            GetSelectedOperation(annotate.SelectedIndex),
            tagMessage.Text ?? string.Empty,
            textBoxGpgKey.Text ?? string.Empty,
            ForceTag.IsChecked == true);
        IGitTagController gitTagController = _gitTagController
            ?? throw new InvalidOperationException($"{nameof(FormCreateTag)} was constructed incorrectly.");
        return gitTagController.CreateTag(createTagArgs, this)
            ? createTagArgs.TagName
            : "";
    }

    private void PushTag(string tagName)
    {
        IGitUICommands commands = UICommands;
        IGitModule module = commands.Module;
        string remote = _currentRemote;
        ArgumentString pushCommand = Commands.PushTag(remote, tagName, false);
        bool success = ScriptsRunner.RunEventScripts(ScriptEvent.BeforePush, this);
        if (!success || _closed || !ReferenceEquals(Module, module))
        {
            return;
        }

        bool remotePushSucceeded = false;
        using FormRemoteProcess form = new(commands, pushCommand)
        {
            Remote = remote,
            Text = string.Format(_pushToCaption.Text, remote),

            // The Avalonia progress dialog can close before the command reports its exit status.
            HandleOnExitCallback = (ref bool isError, FormProcess _) =>
            {
                remotePushSucceeded = !isError;
                return false;
            }
        };
        form.ShowDialog(this);

        if (remotePushSucceeded && !_closed && ReferenceEquals(Module, module)
            && !module.InTheMiddleOfAction() && !form.ErrorOccurred())
        {
            ScriptsRunner.RunEventScripts(ScriptEvent.AfterPush, this);
        }
    }

    private void AnnotateDropDownChanged(object? sender, EventArgs e)
    {
        if (annotate.SelectedIndex < 0)
        {
            return;
        }

        TagOperation tagOperation = GetSelectedOperation(annotate.SelectedIndex);
        bool usesSpecificKey = tagOperation == TagOperation.SignWithSpecificKey;
        textBoxGpgKey.IsEnabled = usesSpecificKey;
        keyIdLbl.IsEnabled = usesSpecificKey;

        bool providesMessage = tagOperation.CanProvideMessage();
        tagMessage.IsEnabled = providesMessage;
        tagMessage.BorderThickness = providesMessage ? new Thickness(1) : new Thickness(0);
    }

    private static TagOperation GetSelectedOperation(int dropdownSelection)
    {
        return dropdownSelection switch
        {
            0 => TagOperation.Lightweight,
            1 => TagOperation.Annotate,
            2 => TagOperation.SignWithDefaultKey,
            3 => TagOperation.SignWithSpecificKey,
            _ => throw new NotSupportedException("Invalid dropdownSelection"),
        };
    }

    private void PopulateAnnotationOptions()
    {
        int selectedIndex = Math.Max(annotate.SelectedIndex, 0);
        annotate.ItemsSource = new[]
        {
            _trsLightweight.Text,
            _trsAnnotated.Text,
            _trsSignDefault.Text,
            _trsSignSpecificKey.Text,
        };
        annotate.SelectedIndex = selectedIndex;
    }

    private void WireEvents()
    {
        Ok.Click += OkClick;
        annotate.SelectionChanged += AnnotateDropDownChanged;
    }

    public override void TranslateItems(GitExtensions.Extensibility.Translations.ITranslation translation)
    {
        base.TranslateItems(translation);
        PopulateAnnotationOptions();
    }
}
