using System.ComponentModel;
using GitCommands;
using GitCommands.Utils;
using GitExtUtils.GitUI;
using GitUI.Avatars;
using GitUI.Properties;
using ResourceManager;

namespace GitUI;

public sealed partial class AvatarControl : GitExtensionsControl
{
    private readonly CancellationTokenSequence _cancellationTokenSequence = new();
    private IAvatarProvider _avatarProvider = AvatarService.DefaultProvider;
    private IAvatarCacheCleaner _avatarCacheCleaner = AvatarService.CacheCleaner;

    public AvatarControl()
    {
        InitializeComponent();
        InitializeComplete();

        foreach (AvatarProvider avatarProvider in EnumHelper.GetValues<AvatarProvider>())
        {
            ToolStripMenuItem item = new()
            {
                CheckOnClick = true,
                Tag = avatarProvider,
                Checked = avatarProvider == AppSettings.AvatarProvider,
                Text = avatarProvider.GetDescription(),
            };

            item.Click += delegate
            {
                AppSettings.AvatarProvider.Value = avatarProvider;
                ClearCache();
            };

            avatarProviderToolStripMenuItem.DropDownItems.Add(item);
        }

        // The cache may also be cleared by another control, e.g. from the settings dialog
        _avatarCacheCleaner.CacheCleared += OnCacheCleared;

        foreach (AvatarFallbackType defaultImageType in EnumHelper.GetValues<AvatarFallbackType>())
        {
            ToolStripMenuItem item = new()
            {
                CheckOnClick = true,
                Tag = defaultImageType,
                Text = defaultImageType.GetDescription(),
            };

            item.Click += delegate
            {
                AppSettings.AvatarFallbackType.Value = defaultImageType;
                ClearCache();
            };

            fallbackAvatarStyleToolStripMenuItem.DropDownItems.Add(item);
        }
    }

    public void ClearCache()
    {
        ThreadHelper.FileAndForget(async () =>
                {
                    AvatarService.UpdateAvatarProvider();
                    await _avatarCacheCleaner.ClearCacheAsync();
                    await UpdateAvatarAsync();
                });
    }

    /// <summary>
    /// Clean up any resources being used.
    /// </summary>
    /// <param name="disposing">true if managed resources should be disposed; otherwise, false.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _avatarCacheCleaner.CacheCleared -= OnCacheCleared;
            _cancellationTokenSequence.Dispose();
            components?.Dispose();
        }

        base.Dispose(disposing);
    }

    [Browsable(false)]
    public string? Email { get; private set; }

    [Browsable(false)]
    public string? AuthorName { get; private set; }

    public void LoadImage(string? email, string? name)
    {
        if (string.IsNullOrEmpty(email))
        {
            RefreshImage(Images.User80);
            return;
        }

        Email = email;
        AuthorName = name;
        ThreadHelper.FileAndForget(UpdateAvatarAsync);
    }

    private void OnCacheCleared(object? sender, EventArgs e)
        => ThreadHelper.FileAndForget(UpdateAvatarAsync);

    private void RefreshImage(Image? image)
    {
        _avatarImage.Image = image ?? Images.User80;
        _avatarImage.Refresh();
    }

    private async Task UpdateAvatarAsync()
    {
        await this.SwitchToMainThreadAsync();

        // resize our control (I'm not using AutoSize for a reason)
        Size size = new(AppSettings.AuthorImageSizeInCommitInfo, AppSettings.AuthorImageSizeInCommitInfo);

        DpiUtil.Scale(ref size);

        Size = _avatarImage.Size = size;

        string? email = Email;

        if (!AppSettings.ShowAuthorAvatarInCommitInfo || string.IsNullOrWhiteSpace(email))
        {
            RefreshImage(Images.User80);
            return;
        }

        CancellationToken token = _cancellationTokenSequence.Next();
        Image? image = await _avatarProvider.GetAvatarAsync(email, AuthorName, Math.Max(size.Width, size.Height));

        if (!token.IsCancellationRequested)
        {
            await this.SwitchToMainThreadAsync();

            RefreshImage(image);
        }
    }

    private void OnClearCacheClick(object sender, EventArgs e)
    {
        ClearCache();
    }

    private void OnRegisterGravatarClick(object sender, EventArgs e)
    {
        OsShellUtil.OpenUrlInDefaultBrowser(@"https://www.gravatar.com");
    }

    private void OnDefaultImageDropDownOpening(object sender, EventArgs e)
    {
        UpdateMenuItemSelection(fallbackAvatarStyleToolStripMenuItem.DropDownItems, AppSettings.AvatarFallbackType.Value);
    }

    private void avatarProviderToolStripMenuItem_DropDownOpening(object sender, EventArgs e)
    {
        UpdateMenuItemSelection(avatarProviderToolStripMenuItem.DropDownItems, AppSettings.AvatarProvider.Value);
    }

    private static void UpdateMenuItemSelection<T>(ToolStripItemCollection toolStripItems, T currentValue)
    {
        foreach (ToolStripMenuItem item in toolStripItems)
        {
            item.Checked = Equals((T)item.Tag!, currentValue);
        }
    }

    internal TestAccessor GetTestAccessor() => new(this);

    internal readonly struct TestAccessor(AvatarControl control)
    {
        public ToolStripItemCollection AvatarFallbackMenuItems => control.fallbackAvatarStyleToolStripMenuItem.DropDownItems;
        public ToolStripItemCollection AvatarProviderMenuItems => control.avatarProviderToolStripMenuItem.DropDownItems;
        public readonly void OpenAvatarFallbackMenu() => control.OnDefaultImageDropDownOpening(control, EventArgs.Empty);
        public readonly void OpenAvatarProviderMenu() => control.avatarProviderToolStripMenuItem_DropDownOpening(control, EventArgs.Empty);
    }
}
