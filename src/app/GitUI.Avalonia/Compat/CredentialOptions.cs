using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using GitCommands.Settings;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
///  The credential choice on the Linux Git paths page.
/// </summary>
internal sealed class CredentialOptions
{
    private readonly Control _owner;
    private readonly BooleanSetting _useBuiltInStorage;
    private readonly HostGitMessages _messages;
    private readonly Func<bool, Task<string?>> _getStatus;
    private readonly Func<Task<bool>> _forget;
    private readonly RadioButton _hostCredentials;
    private readonly RadioButton _builtInCredentials;
    private readonly Button _forgetCredentials;
    private readonly TextBlock _status;
    private int _statusRequest;

    internal CredentialOptions(
        Control owner,
        Grid grid,
        HostGitMessages messages,
        int tabIndex,
        string gitHelpers,
        string builtInStorage,
        string? note,
        BooleanSetting useBuiltInStorage,
        Func<bool, Task<string?>> getStatus,
        Func<Task<bool>> forget)
    {
        _owner = owner;
        _messages = messages;
        _useBuiltInStorage = useBuiltInStorage;
        _getStatus = getStatus;
        _forget = forget;
        TextBlock caption = new()
        {
            Name = "_NO_TRANSLATE_lblCredentials",
            Text = messages.Credentials,
            VerticalAlignment = VerticalAlignment.Center,
        };
        _hostCredentials = new()
        {
            Name = "_NO_TRANSLATE_rbHostCredentials",
            Content = gitHelpers,
            GroupName = "Credentials",
            IsChecked = true,
        };
        _builtInCredentials = new()
        {
            Name = "_NO_TRANSLATE_rbBuiltInCredentials",
            Content = builtInStorage,
            GroupName = "Credentials",
        };
        _forgetCredentials = new()
        {
            Name = "_NO_TRANSLATE_btnForgetCredentials",
            Content = messages.ForgetCredentials,
            IsVisible = false,
        };
        StackPanel choice = new()
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(3, 2),
            Children = { caption, _hostCredentials, _builtInCredentials, _forgetCredentials },
        };
        _status = CreateNote("_NO_TRANSLATE_lblCredentialStatus", string.Empty);
        AddRow(grid, choice);
        AddRow(grid, _status);
        if (!string.IsNullOrEmpty(note))
        {
            AddRow(grid, CreateNote("_NO_TRANSLATE_lblCredentialNote", note));
        }

        _status.IsVisible = false;
        foreach (Control control in new Control[] { _hostCredentials, _builtInCredentials, _forgetCredentials })
        {
            KeyboardNavigation.SetTabIndex(control, tabIndex == int.MaxValue ? tabIndex : ++tabIndex);
            InputAccessibility.Apply(control);
        }

        _builtInCredentials.IsCheckedChanged += (_, _) => UpdateStatus();
        _forgetCredentials.Click += (_, _) => _owner.InvokeAndForget(ForgetAsync);
    }

    /// <summary>
    ///  Creates a wrapped note that spans the paths grid.
    /// </summary>
    internal static TextBlock CreateNote(string name, string text)
        => new()
        {
            Name = name,
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(3, 2),
        };

    /// <summary>
    ///  Appends a control on its own row across all columns of the paths grid.
    /// </summary>
    internal static void AddRow(Grid grid, Control control)
    {
        Grid.SetRow(control, grid.RowDefinitions.Count);
        Grid.SetColumnSpan(control, 3);
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        grid.Children.Add(control);
    }

    internal void SettingsToPage()
    {
        bool builtIn = _useBuiltInStorage.Value;
        _builtInCredentials.IsChecked = builtIn;
        _hostCredentials.IsChecked = !builtIn;
        UpdateStatus();
    }

    internal void PageToSettings()
        => _useBuiltInStorage.Value = _builtInCredentials.IsChecked == true;

    /// <summary>
    ///  Keeps the host choice visible but unavailable when the host-command permission is withdrawn.
    /// </summary>
    internal void DisableHostCredentials()
    {
        _hostCredentials.IsEnabled = false;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        bool builtIn = _builtInCredentials.IsChecked == true;
        _forgetCredentials.IsVisible = builtIn;
        int request = ++_statusRequest;
        _owner.InvokeAndForget(async () =>
        {
            string? status = await _getStatus(builtIn);
            if (request != _statusRequest)
            {
                return;
            }

            _status.Text = status ?? string.Empty;
            _status.IsVisible = status is not null;
        });
    }

    private async Task ForgetAsync()
    {
        WinFormsShims.IWin32Window? owner = ApplicationForms.FindTopLevel(_owner) as WinFormsShims.IWin32Window;
        if (MessageBoxes.Show(owner, _messages.ForgetCredentialsQuestion, _messages.ForgetCredentials,
                WinFormsShims.MessageBoxButtons.YesNo, WinFormsShims.MessageBoxIcon.Question) != WinFormsShims.DialogResult.Yes)
        {
            return;
        }

        if (!await _forget())
        {
            MessageBoxes.Show(owner, _messages.ForgetCredentialsFailed, TranslatedStrings.Error,
                WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Error);
        }
    }
}
