using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GitUI.CommandsDialogs.RepoHosting;
using GitUI.SpellChecker;

namespace GitExtensionsTests;

// parity-scaffolding: Exercises the named native controls and joins the form's owned work.
internal static class CreatePullRequestFormTestSupport
{
    public static Accessor GetTestAccessor(this CreatePullRequestForm form) => new(form);

    internal readonly struct Accessor(CreatePullRequestForm form)
    {
        public ComboBox TargetRepositories => form.FindControl<ComboBox>("_pullReqTargetsCB")!;

        public ComboBox SourceBranches => form.FindControl<ComboBox>("_yourBranchesCB")!;

        public ComboBox TargetBranches => form.FindControl<ComboBox>("_remoteBranchesCB")!;

        public string Title
        {
            get => TitleTextBox.Text ?? string.Empty;
            set => TitleTextBox.Text = value;
        }

        public string Body
        {
            get => BodyTextBox.Text;
            set => BodyTextBox.Text = value;
        }

        public bool CreateEnabled => CreateButton.IsEnabled;

        private TextBox TitleTextBox => form.FindControl<TextBox>("_titleTB")!;

        private EditNetSpell BodyTextBox => form.FindControl<EditNetSpell>("_bodyTB")!;

        private Button CreateButton => form.FindControl<Button>("_createBtn")!;

        public Task InitializeAsync(CancellationToken cancellationToken = default)
            => InitializeFormAsync(form, cancellationToken);

        public Task JoinOperationsAsync(CancellationToken cancellationToken = default)
            => RemoteLoader(form).JoinPendingOperationsAsync(cancellationToken);

        public void Create() => CreateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "InitializeAsync")]
    private static extern Task InitializeFormAsync(CreatePullRequestForm form, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_remoteLoader")]
    private static extern ref readonly AsyncLoader RemoteLoader(CreatePullRequestForm form);
}
