using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using GitCommands;
using GitCommands.Git;
using GitExtensions.Extensibility.Translations;
using GitExtensions.Platform;
using GitExtensions.Platform.Credentials;
using GitExtensions.Platform.Git;
using ResourceManager;
using WinFormsShims = GitExtensions.Shims.WinForms;

namespace GitUI.Compat;

/// <summary>
///  Offers host Git only inside Flatpak, using the existing Git command setting.
/// </summary>
public static class FlatpakHostGit
{
    private static Func<bool> _isFlatpak = static () => AppPlatform.IsFlatpak;
    private static Func<string> _launcherPath = static () => FlatpakGit.LauncherPath;
    private static Func<string> _bundledPath = static () => FlatpakGit.BundledPath;

    public static string LauncherPath => _launcherPath();

    public static void InitializeEnvironment()
    {
        GitProcessEnvironment.ApplyCredentialSettings(CredentialStorageSettings.UseBuiltInStorage.Value);

        if (!_isFlatpak())
        {
            return;
        }

        using HostGitMessages messages = HostGitMessages.GetTranslated();
        FlatpakGit.InitializeEnvironment(messages.HostGit);
        FlatpakGit.SetSelection(IsLauncher(AppSettings.GitCommandValue));
    }

    public static Task NotifyIfFallingBackAsync()
        => NotifyIfFallingBackAsync(AppSettings.GitCommandValue);

    private static async Task NotifyIfFallingBackAsync(string? selectedCommand)
    {
        if (!_isFlatpak() || !IsLauncher(selectedCommand))
        {
            return;
        }

        using HostGitMessages messages = HostGitMessages.GetTranslated();
        string? message = await FlatpakGit.GetFallbackMessageAsync(messages.HostGit);
        if (message is not null)
        {
            MessageBoxes.Show(owner: null, message, TranslatedStrings.Warning,
                WinFormsShims.MessageBoxButtons.OK, WinFormsShims.MessageBoxIcon.Warning);
        }
    }

    internal static CredentialOptions? Attach(Control owner, TextBox command)
    {
        if (Design.IsDesignMode || !_isFlatpak())
        {
            return null;
        }

        Grid grid = command.Parent as Grid ?? throw new InvalidOperationException("The Git command must belong to its paths grid.");
        using HostGitMessages messages = HostGitMessages.GetTranslated();
        const string optionName = "_NO_TRANSLATE_chkUseHostGit";
        CheckBox option = new()
        {
            Name = optionName,
            Content = messages.UseHostGit,
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(3, 2),
            IsChecked = IsLauncher(command.Text),
        };
        int lastTabIndex = grid.GetLogicalDescendants().OfType<Control>().Where(control => control.Focusable)
            .Select(KeyboardNavigation.GetTabIndex).DefaultIfEmpty(0).Max();
        int optionTabIndex = lastTabIndex == int.MaxValue ? lastTabIndex : lastTabIndex + 1;
        KeyboardNavigation.SetTabIndex(option, optionTabIndex);
        CredentialOptions.AddRow(grid, option);
        InputAccessibility.Apply(option);
        TextBlock hostAccess = CredentialOptions.CreateNote("_NO_TRANSLATE_lblHostAccess",
            string.Format(messages.HostAccessMissing, FlatpakGit.ApplicationId));
        hostAccess.IsVisible = false;
        CredentialOptions.AddRow(grid, hostAccess);
        CredentialOptions credentials = new(owner, grid, messages, optionTabIndex, messages.HostCredentialHelpers,
            messages.SandboxKeyring, messages.CredentialsNote, CredentialStorageSettings.UseBuiltInStorage,
            builtIn => CredentialStorageSettings.GetStatusAsync(builtIn, messages.CredentialStatus),
            CredentialStorageSettings.ForgetBuiltInCredentialsAsync, LibSecretCredentialStore.HasSandboxCredentialsAsync);
        bool synchronizing = false;
        option.IsCheckedChanged += (_, _) =>
        {
            if (synchronizing)
            {
                return;
            }

            if (option.IsChecked == true)
            {
                InitializeEnvironment();
                FlatpakGit.SetSelection(true);
                command.Text = LauncherPath;
                owner.InvokeAndForget(() => NotifyIfFallingBackAsync(command.Text));
            }
            else
            {
                FlatpakGit.SetSelection(false);
                if (IsLauncher(command.Text))
                {
                    command.Text = _bundledPath();
                }
            }
        };
        command.TextChanged += (_, _) =>
        {
            synchronizing = true;
            option.IsChecked = IsLauncher(command.Text);
            FlatpakGit.SetSelection(IsLauncher(AppSettings.GitCommandValue));
            synchronizing = false;
        };
        owner.InvokeAndForget(async () =>
        {
            if (await CredentialStorageSettings.HasHostAccessAsync())
            {
                return;
            }

            // Without the host-command permission the wrappers use the bundled Git and the
            // built-in storage; leave only a way back from a host choice made earlier.
            option.IsEnabled = option.IsChecked == true;
            hostAccess.IsVisible = true;
            credentials.DisableHostCredentials();
        });
        return credentials;
    }

    private static bool IsLauncher(string? command)
        => string.Equals(command, LauncherPath, StringComparison.Ordinal);

    // parity-scaffolding: substitutes only package/platform and host-service answers for settings wiring tests.
    internal static class TestAccessor
    {
        internal static Func<bool> IsFlatpak
        {
            get => _isFlatpak;
            set => _isFlatpak = value;
        }

        internal static Func<string> LauncherPath
        {
            get => _launcherPath;
            set => _launcherPath = value;
        }

        internal static Func<string> BundledPath
        {
            get => _bundledPath;
            set => _bundledPath = value;
        }
    }
}

internal sealed class HostGitMessages : ITranslate
{
    private readonly TranslationString _useHostGit = new("Use Git installed on the host");
    private readonly TranslationString _missing = new("Host Git was not found. Using the bundled Git.");
    private readonly TranslationString _old = new("Host Git is older than the required version ({0}). Using the bundled Git.");
    private readonly TranslationString _unavailable = new("Host Git is not available in this Flatpak installation. Using the bundled Git.");
    private readonly TranslationString _hostAccessMissing = new("Needs host access. Grant it with: flatpak override --user --talk-name=org.freedesktop.Flatpak {0}");
    private readonly TranslationString _credentials = new("Credentials:");
    private readonly TranslationString _hostCredentialHelpers = new("Host credential helpers");
    private readonly TranslationString _sandboxKeyring = new("Built-in storage (sandbox keyring)");
    private readonly TranslationString _systemKeyring = new("Built-in storage (system keyring)");
    private readonly TranslationString _gitCredentialHelpers = new("Git's own credential helpers");
    private readonly TranslationString _libSecretMissing = new("The system keyring library (libsecret) is not installed; credentials are not saved.");
    private readonly TranslationString _credentialsNote = new("Host Git and host credential helpers run outside the sandbox. If no host helper is available, Git Extensions can read existing sandbox credentials and asks before saving new ones.");
    private readonly TranslationString _noHostCredentialHelper = new("No credential helper is configured on the host. Git Extensions asks before saving in the sandbox keyring.");
    private readonly TranslationString _hostCredentialsUnavailable = new("Host credential helpers cannot be reached. Git Extensions asks before saving in the sandbox keyring.");
    private readonly TranslationString _keyringUnavailable = new("The keyring is unavailable. Credentials are not saved.");
    private readonly TranslationString _forgetCredentials = new("Forget saved credentials");
    private readonly TranslationString _forgetCredentialsQuestion = new("Erase every credential saved in the built-in storage? Credentials kept by host helpers are not affected.");
    private readonly TranslationString _forgetCredentialsFailed = new("The saved credentials could not be erased.");

    internal string UseHostGit => _useHostGit.Text;
    internal string Missing => _missing.Text;
    internal string Old => string.Format(_old.Text, GitVersion.LastSupportedVersion);
    internal string Unavailable => _unavailable.Text;
    internal string HostAccessMissing => _hostAccessMissing.Text;
    internal string Credentials => _credentials.Text;
    internal string HostCredentialHelpers => _hostCredentialHelpers.Text;
    internal string SandboxKeyring => _sandboxKeyring.Text;
    internal string SystemKeyring => _systemKeyring.Text;
    internal string GitCredentialHelpers => _gitCredentialHelpers.Text;
    internal string LibSecretMissing => _libSecretMissing.Text;
    internal string CredentialsNote => _credentialsNote.Text;
    internal string NoHostCredentialHelper => _noHostCredentialHelper.Text;
    internal string HostCredentialsUnavailable => _hostCredentialsUnavailable.Text;
    internal string KeyringUnavailable => _keyringUnavailable.Text;
    internal string ForgetCredentials => _forgetCredentials.Text;
    internal string ForgetCredentialsQuestion => _forgetCredentialsQuestion.Text;
    internal string ForgetCredentialsFailed => _forgetCredentialsFailed.Text;

    internal CredentialStatusMessages CredentialStatus => new(NoHostCredentialHelper, HostCredentialsUnavailable, LibSecretMissing, KeyringUnavailable);

    internal FlatpakGitMessages HostGit => new(Missing, Old, Unavailable);

    internal static HostGitMessages GetTranslated()
    {
        HostGitMessages messages = new();
        Translator.Translate(messages, AppSettings.CurrentTranslation);
        return messages;
    }

    public void AddTranslationItems(ITranslation translation)
        => TranslationUtils.AddTranslationItemsFromFields(nameof(HostGitMessages), this, translation);

    public void TranslateItems(ITranslation translation)
        => TranslationUtils.TranslateItemsFromFields(nameof(HostGitMessages), this, translation);

    public void Dispose()
        => GC.SuppressFinalize(this);
}
