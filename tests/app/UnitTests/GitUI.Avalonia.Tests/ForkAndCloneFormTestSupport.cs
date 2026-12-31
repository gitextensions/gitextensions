using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using GitExtensions.Extensibility.Plugins;
using GitUI;
using GitUI.CommandsDialogs.RepoHosting;
using GitUI.UserControls;

namespace GitExtensionsTests;

// parity-scaffolding: Drives the native repository search and clone controls.
internal static class ForkAndCloneFormTestSupport
{
    public static Accessor GetTestAccessor(this ForkAndCloneForm form) => new(form);

    internal readonly struct Accessor(ForkAndCloneForm form)
    {
        public ListBox MyRepositories => form.FindControl<ListBox>("myReposLV")!;

        public ListBox SearchResults => form.FindControl<ListBox>("searchResultsLV")!;

        public string Destination
        {
            get => DestinationTextBox.Text ?? string.Empty;
            set => DestinationTextBox.Text = value;
        }

        public string CreateDirectory
        {
            get => CreateDirectoryTextBox.Text ?? string.Empty;
            set => CreateDirectoryTextBox.Text = value;
        }

        public string UpstreamRemoteName
        {
            get => UpstreamRemote.Text ?? string.Empty;
            set => UpstreamRemote.Text = value;
        }

        public string CloneInfo => form.FindControl<TextBlock>("cloneInfoText")!.Text ?? string.Empty;

        public string Description => form.FindControl<TextBox>("searchResultItemDescription")!.Text ?? string.Empty;

        public string HelpText => ((TextBlock)form.FindControl<Label>("helpTextLbl")!.Content!).Text ?? string.Empty;

        public bool CloneEnabled => form.FindControl<Button>("cloneBtn")!.IsEnabled;

        public bool ForkEnabled => form.FindControl<Button>("forkBtn")!.IsEnabled;

        public bool SearchEnabled => form.FindControl<Button>("searchBtn")!.IsEnabled;

        public bool GetFromUserEnabled => form.FindControl<Button>("getFromUserBtn")!.IsEnabled;

        public GitProtocol? SelectedProtocol
        {
            get => Protocol.SelectedItem is GitProtocol protocol ? protocol : null;
            set => Protocol.SelectedItem = value;
        }

        public bool IsMyRepositoriesTabSelected => ReferenceEquals(Tabs.SelectedItem, form.FindControl<TabItem>("myReposPage"));

        public IReadOnlyList<string> MyRepositoryNames
            => [.. MyRepositories.Items.Cast<HostedRepositoryRow>().Select(row => row.Name)];

        public IReadOnlyList<string> SearchResultNames
            => [.. SearchResults.Items.Cast<HostedRepositoryRow>().Select(row => row.Name)];

        public string? TargetDirectory
        {
            get
            {
                string destination = Destination.Trim();
                return destination.Length == 0 ? null : Path.Combine(destination, CreateDirectory);
            }
        }

        public int? Depth => GetDepth(form);

        private TextBox DestinationTextBox => form.FindControl<TextBox>("destinationTB")!;

        private TextBox CreateDirectoryTextBox => form.FindControl<TextBox>("createDirTB")!;

        private ComboBox UpstreamRemote => form.FindControl<ComboBox>("addUpstreamRemoteAsCB")!;

        private ComboBox Protocol => form.FindControl<ComboBox>("ProtocolDropdownList")!;

        private TabControl Tabs => form.FindControl<TabControl>("tabControl")!;

        public void SetDepth(decimal value) => form.FindControl<NumericUpDown>("depthUpDown")!.Value = value;

        public void SelectMyRepository(int index) => MyRepositories.SelectedIndex = index;

        public void SelectSearchResult(int index)
        {
            Tabs.SelectedItem = form.FindControl<TabItem>("searchReposPage")!;
            SearchResults.SelectedIndex = index;
        }

        public Task LoadMyRepositoriesAsync(CancellationToken cancellationToken = default)
            => LoadMyReposAsync(form, cancellationToken);

        public Task SearchAsync(string search, bool byUser, CancellationToken cancellationToken = default)
            => SearchCoreAsync(form, search, byUser, cancellationToken);

        public Task JoinOperationsAsync(CancellationToken cancellationToken = default)
            => Operations(form).JoinPendingOperationsAsync(cancellationToken);

        public void StartSearch(string search, bool byUser)
        {
            form.FindControl<TextBox>("searchTB")!.Text = search;
            Click(byUser ? "getFromUserBtn" : "searchBtn");
        }

        public void ForkSelectedRepository() => Click("forkBtn");

        public void BrowseForCloneDirectory()
            => form.FindControl<FolderBrowserButton>("browseForCloneToDirbtn")!
                .FindControl<Button>("buttonBrowse")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        public void CloneSelectedRepository() => Click("cloneBtn");

        public string? GetTargetDirectoryWithValidation() => GetTargetDirectory(form);

        public (bool Destination, bool CreateDirectory) ValidatePaths()
        {
            CancelEventArgs destinationEvent = new();
            CancelEventArgs createDirectoryEvent = new();
            ValidateDestination(form, DestinationTextBox, destinationEvent);
            ValidateCreateDirectory(form, CreateDirectoryTextBox, createDirectoryEvent);
            return (destinationEvent.Cancel, createDirectoryEvent.Cancel);
        }

        private void Click(string name)
            => form.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_operations")]
    private static extern ref readonly TaskManager Operations(ForkAndCloneForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "LoadMyReposAsync")]
    private static extern Task LoadMyReposAsync(ForkAndCloneForm form, CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "SearchAsync")]
    private static extern Task SearchCoreAsync(
        ForkAndCloneForm form,
        string search,
        bool byUser,
        CancellationToken cancellationToken);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetDepth")]
    private static extern int? GetDepth(ForkAndCloneForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "GetTargetDir")]
    private static extern string? GetTargetDirectory(ForkAndCloneForm form);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "_destinationTB_Validating")]
    private static extern void ValidateDestination(ForkAndCloneForm form, object? sender, CancelEventArgs args);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "_createDirTB_Validating")]
    private static extern void ValidateCreateDirectory(ForkAndCloneForm form, object? sender, CancelEventArgs args);
}
