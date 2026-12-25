using System.Diagnostics;
using GitCommands;
using GitExtensions.Extensibility;
using GitExtensions.Extensibility.Git;
using GitExtUtils;
using GitUI.HelperDialogs;
using GitUI.ScriptsEngine;
using GitUI.UserControls;
using GitUIPluginInterfaces;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.CommandsDialogs;

public sealed partial class FormDeleteTag : GitModuleForm
{
    public FormDeleteTag()
    {
        InitializeComponent();
        WireControls();
        InitializeComplete();
    }

    public FormDeleteTag(IGitUICommands commands, string? tag)
        : base(commands, enablePositionRestore: false)
    {
        // scale up for hi DPI
        InitializeComponent();
        remotesComboboxControl1.UICommandsSource = this;
        WireControls();
        AcceptButton = Ok;
        InitializeComplete();
        Tag = tag;
    }

    protected override void OnRuntimeLoad(EventArgs e)
    {
        base.OnRuntimeLoad(e);
        FormDeleteTagLoad(this, e);
    }

    // The portable form exposes its runtime load through an override.
    private void FormDeleteTagLoad(object sender, EventArgs e)
    {
        // Avalonia uses each item for the editable text, so provide the source DisplayMember value directly.
        // The platform font can make the help row wider than the original client area.
        // Keep the Designer height and allow the original 1000-wide outer window minus its frame.
        flowLayoutPanel1.Measure(Avalonia.Size.Infinity);
        Width = Math.Clamp(Math.Ceiling(flowLayoutPanel1.DesiredSize.Width), MinWidth, MaxWidth);

        Tags.ItemsSource = Module.GetRefs(RefsFilter.Tags).Select(tag => tag.LocalName).ToArray();
        Tags.Text = Tag as string;
        remotesComboboxControl1.SelectedRemote = Module.GetCurrentRemote();
        EnableOrDisableRemotesCombobox();
    }

    private void WireControls()
    {
        Ok.Click += OkClick;
        deleteTag.IsCheckedChanged += deleteTag_CheckedChanged;
    }

    private void OkClick(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            return;
        }

        try
        {
            string tagName = Tags.Text ?? string.Empty;
            string? remote = deleteTag.IsChecked == true ? remotesComboboxControl1.SelectedRemote : null;
            IGitModule module = Module;
            module.DeleteTag(tagName);

            // The Git wait can yield to Close all before the optional remote command.
            if (remote is not null && tagName.Length != 0 && !HasClosed)
            {
                RemoveRemoteTag(tagName, remote, module);
            }

            DialogResult = WinFormsShims.DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            Trace.WriteLine(ex.Message);

            // Use the same modal error presentation as the native Create Tag dialog.
            if (IsVisible)
            {
                MessageBoxes.Show(this, ex.Message, TranslatedStrings.Error, WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
            }
        }
    }

    // A before-push script can close this window or change the repository.
    private void RemoveRemoteTag(string tagName, string remote, IGitModule module)
    {
        ArgumentString pushCommand = new GitArgumentBuilder("push")
        {
            remote.Quote(),
            $":refs/tags/{tagName}",
        };

        bool success = ScriptsRunner.RunEventScripts(ScriptEvent.BeforePush, this);
        if (!success || HasClosed || !ReferenceEquals(Module, module))
        {
            return;
        }

        bool remotePushSucceeded = false;
        using FormRemoteProcess form = new(UICommands, pushCommand)
        {
            Remote = remote,

            // The Avalonia progress dialog can close before the command reports its exit status.
            HandleOnExitCallback = (ref bool isError, FormProcess _) =>
            {
                remotePushSucceeded = !isError;
                return false;
            }
        };
        ////Remote = currentRemote,
        ////Text = string.Format(_deleteFromCaption.Text, currentRemote),
        form.ShowDialog(this);

        // Close all can arrive while the remote process runs.
        if (remotePushSucceeded && !HasClosed && !module.InTheMiddleOfAction() && !form.ErrorOccurred())
        {
            ScriptsRunner.RunEventScripts(ScriptEvent.AfterPush, this);
        }
    }

    private void deleteTag_CheckedChanged(object? sender, EventArgs e)
    {
        EnableOrDisableRemotesCombobox();
    }

    private void EnableOrDisableRemotesCombobox()
    {
        remotesComboboxControl1.IsEnabled = deleteTag.IsChecked == true;
    }
}
