using System.IO.Abstractions;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitCommands;
using GitExtensions.Extensibility.Git;
using GitExtensions.Extensibility.Translations;
using GitUI;
using GitUI.Avatars;
using GitUI.CommitInfo;
using GitUI.UserControls.RevisionGrid.Columns;
using GitUIPluginInterfaces;
using Microsoft.VisualStudio.Threading;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class AvatarTests
{
    private static AvatarControl CreateAvatarControl(IAvatarProvider provider, IAvatarCacheCleaner cleaner, Action<Func<Task>>? scheduleUpdate = null)
    {
        AvatarControl control = new();
        GetAvatarProvider(control) = provider;
        GetCacheCleaner(control) = cleaner;
        if (scheduleUpdate is not null)
        {
            GetScheduleUpdate(control) = scheduleUpdate;
        }

        return control;
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_avatarProvider")]
    private static extern ref IAvatarProvider GetAvatarProvider(AvatarControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_avatarCacheCleaner")]
    private static extern ref IAvatarCacheCleaner GetCacheCleaner(AvatarControl control);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_scheduleUpdate")]
    private static extern ref Action<Func<Task>> GetScheduleUpdate(AvatarControl control);

    [SetUp]
    public void SetUp()
    {
        ThreadHelper.JoinableTaskContext = new JoinableTaskContext();
    }

    [AvaloniaTest]
    public async Task GithubAvatarProvider_should_preserve_user_identity_and_reject_unrequested_identicons()
    {
        IAvatarDownloader downloader = Substitute.For<IAvatarDownloader>();
        GithubAvatarProvider github = new(downloader, onlySupplyNoReply: true);
        const string user = "123+some-user@users.noreply.github.com";
        const string address = "user+tag@example.com";
        InitialsAvatarProvider initials = new();
        byte[] large = (await initials.GetAvatarAsync(user, "Example", 420))!;
        byte[] small = (await initials.GetAvatarAsync(user, "Example", 32))!;
        AvatarImage.GetPixelSize(large).Should().Be(new PixelSize(420, 420));
        (await github.GetAvatarAsync(address, null, 32)).Should().BeNull();
        await downloader.DidNotReceiveWithAnyArgs().DownloadImageAsync(null);

        Uri account = new("https://avatars.githubusercontent.com/some-user?s=32");
        Uri requested = new("https://avatars.githubusercontent.com/some-user?s=420");
        Uri regular = new("https://avatars.githubusercontent.com/u/e?email=user%2btag%40example.com&s=32");
        downloader.DownloadImageAsync(account).Returns(Task.FromResult<byte[]?>(large), Task.FromResult<byte[]?>(small));
        downloader.DownloadImageAsync(requested).Returns(Task.FromResult<byte[]?>(large));
        downloader.DownloadImageAsync(regular).Returns(Task.FromResult<byte[]?>(small));
        (await github.GetAvatarAsync(user, null, 32)).Should().BeNull();
        (await github.GetAvatarAsync(user, null, 32)).Should().BeSameAs(small);
        (await github.GetAvatarAsync(user, null, 420)).Should().BeSameAs(large);
        (await new GithubAvatarProvider(downloader).GetAvatarAsync(address, null, 32)).Should().BeSameAs(small);
    }

    [Test]
    public async Task GithubAvatarProvider_should_allow_fallback_for_missing_canceled_and_rate_limited_downloads()
    {
        const string address = "user@users.noreply.github.com";
        IAvatarDownloader downloader = Substitute.For<IAvatarDownloader>();
        IAvatarProvider fallback = Substitute.For<IAvatarProvider>();
        byte[] image = [1, 2, 3];
        fallback.GetAvatarAsync(address, null, 32).Returns(Task.FromResult<byte[]?>(image));
        Uri account = new("https://avatars.githubusercontent.com/user?s=32");
        downloader.DownloadImageAsync(account).Returns(
            Task.FromResult<byte[]?>(null),
            Task.FromCanceled<byte[]?>(new CancellationToken(canceled: true)),
            Task.FromException<byte[]?>(new HttpRequestException("Rate limited", null, HttpStatusCode.TooManyRequests)));
        ChainedAvatarProvider chain = new(new GithubAvatarProvider(downloader), fallback);

        for (int request = 0; request < 3; request++)
        {
            (await chain.GetAvatarAsync(address, null, 32)).Should().BeSameAs(image);
        }

        await downloader.Received(3).DownloadImageAsync(account);
        await fallback.Received(3).GetAvatarAsync(address, null, 32);
    }

    [AvaloniaTest]
    public async Task GravatarProvider_should_hash_normalized_addresses_during_concurrent_requests()
    {
        const string expectedHash = "b4c9a289323b21a01c3e940f150eb9b8c542587f1abfd8f0e1cc1ffc5e475514";
        IAvatarDownloader downloader = Substitute.For<IAvatarDownloader>();
        downloader.DownloadImageAsync(Arg.Any<Uri>()).Returns(Task.FromResult<byte[]?>([42]));
        using GravatarProvider provider = new(downloader, AvatarFallbackType.Identicon, forceFallback: true);
        Task<byte[]?>[] requests = [.. Enumerable.Range(16, 24).Select(size => Task.Run(
            () => provider.GetAvatarAsync("  User@Example.com  ", name: null, imageSize: size)))];

        byte[]?[] results = await Task.WhenAll(requests);

        results.Should().OnlyContain(result => result != null && result.SequenceEqual(new byte[] { 42 }));
        foreach (int size in Enumerable.Range(16, requests.Length))
        {
            await downloader.Received(1).DownloadImageAsync(
                new Uri($"https://www.gravatar.com/avatar/{expectedHash}?r=g&d=identicon&f=y&s={size}"));
        }
    }

    [AvaloniaTest]
    public async Task InitialsAvatarProvider_should_return_encoded_bitmap_at_requested_size()
    {
        InitialsAvatarProvider provider = new();

        byte[]? imageData = await provider.GetAvatarAsync("nikola@example.com", "Nikola Begovic", 32);

        provider.GetInitialsAndColorIndex("nikola@example.com", "Nikola Begovic").initials.Should().Be("NB");
        imageData.Should().NotBeNullOrEmpty();
        AvatarImage.GetPixelSize(imageData).Should().Be(new PixelSize(32, 32));
    }

    [AvaloniaTest]
    public async Task InitialsAvatarProvider_should_render_the_same_avatar_from_a_background_request()
    {
        InitialsAvatarProvider provider = new();
        byte[] expected = (await provider.GetAvatarAsync(
            "nikola@example.com",
            "Nikola Begovic",
            20))!;

        Task<byte[]?> backgroundRequest = Task.Run(
            () => provider.GetAvatarAsync("nikola@example.com", "Nikola Begovic", 20));
        await WaitUntilAsync(() => backgroundRequest.IsCompleted);

        byte[]? actual = await backgroundRequest;
        actual.Should().Equal(expected);
    }

    [Test]
    public async Task AvatarMemoryCache_should_request_inner_only_once()
    {
        byte[] imageData = [1, 2, 3];
        IAvatarProvider inner = Substitute.For<IAvatarProvider>();
        inner.GetAvatarAsync("author@example.com", "Author", 20).Returns(Task.FromResult<byte[]?>(imageData));
        AvatarMemoryCache cache = new(inner, capacity: 3);

        byte[]? first = await cache.GetAvatarAsync("author@example.com", "Author", 20);
        byte[]? second = await cache.GetAvatarAsync("author@example.com", "Author", 20);

        first.Should().BeSameAs(imageData);
        second.Should().BeSameAs(imageData);
        _ = inner.Received(1).GetAvatarAsync("author@example.com", "Author", 20);
    }

    [Test]
    public async Task ChainedAvatarProvider_should_try_only_the_providers_before_the_first_hit()
    {
        byte[] image = [1, 2, 3];
        IAvatarProvider missing = Substitute.For<IAvatarProvider>();
        IAvatarProvider failing = Substitute.For<IAvatarProvider>();
        IAvatarProvider hit = Substitute.For<IAvatarProvider>();
        IAvatarProvider unused = Substitute.For<IAvatarProvider>();
        missing.GetAvatarAsync("author@example.com", null, 32).Returns(Task.FromResult<byte[]?>(null));
        failing.GetAvatarAsync("author@example.com", null, 32).Returns(Task.FromException<byte[]?>(new IOException()));
        hit.GetAvatarAsync("author@example.com", null, 32).Returns(Task.FromResult<byte[]?>(image));
        hit.PerformsIo.Returns(true);
        ChainedAvatarProvider chain = new(missing, failing, hit, unused);

        chain.PerformsIo.Should().BeTrue();
        (await chain.GetAvatarAsync("author@example.com", null, 32)).Should().BeSameAs(image);
        await missing.Received(1).GetAvatarAsync("author@example.com", null, 32);
        await failing.Received(1).GetAvatarAsync("author@example.com", null, 32);
        await unused.DidNotReceiveWithAnyArgs().GetAvatarAsync(default!, default, default);
        (await new ChainedAvatarProvider().GetAvatarAsync("author@example.com", null, 32)).Should().BeNull();
    }

    [Test]
    public async Task HotSwapAvatarProvider_should_follow_replacements_and_allow_an_empty_provider()
    {
        IAvatarProvider first = Substitute.For<IAvatarProvider>();
        IAvatarProvider second = Substitute.For<IAvatarProvider>();
        byte[] firstImage = [1];
        byte[] secondImage = [2];
        first.GetAvatarAsync("author@example.com", null, 32).Returns(Task.FromResult<byte[]?>(firstImage));
        second.PerformsIo.Returns(true);
        second.GetAvatarAsync("author@example.com", null, 32).Returns(Task.FromResult<byte[]?>(secondImage));
        HotSwapAvatarProvider provider = new() { Provider = first };

        provider.PerformsIo.Should().BeFalse();
        (await provider.GetAvatarAsync("author@example.com", null, 32)).Should().BeSameAs(firstImage);

        provider.Provider = second;
        provider.PerformsIo.Should().BeTrue();
        (await provider.GetAvatarAsync("author@example.com", null, 32)).Should().BeSameAs(secondImage);

        provider.Provider = null;
        provider.PerformsIo.Should().BeFalse();
        (await provider.GetAvatarAsync("author@example.com", null, 32)).Should().BeNull();

        second.GetAvatarAsync("author@example.com", null, 32).Returns<Task<byte[]?>>(_ => throw new IOException());
        provider.Provider = second;
        (await provider.GetAvatarAsync("author@example.com", null, 32)).Should().BeNull();
    }

    [Test]
    public async Task CustomAvatarProvider_should_expand_normalized_values_and_try_templates_in_order()
    {
        IAvatarDownloader downloader = Substitute.For<IAvatarDownloader>();
        Uri missing = new("https://first.example/image?name=Jane+Doe&size=32");
        Uri found = new("https://second.example/image?email=author%40example.com&size=32");
        byte[] image = [1, 2, 3];
        downloader.DownloadImageAsync(missing).Returns(Task.FromResult<byte[]?>(null));
        downloader.DownloadImageAsync(found).Returns(Task.FromResult<byte[]?>(image));
        IAvatarProvider provider = CustomAvatarProvider.ParseTemplateString(
            "https://first.example/image?name={name}&size={imagesize}; <unknown>; https://second.example/image?email={email}&size={imagesize}",
            downloader);

        (await provider.GetAvatarAsync("  Author@Example.com  ", "Jane Doe", 32)).Should().BeSameAs(image);

        Received.InOrder(() =>
        {
            _ = downloader.DownloadImageAsync(missing);
            _ = downloader.DownloadImageAsync(found);
        });
    }

    [AvaloniaTest]
    [TestCase(0, 64, false)]
    [TestCase(32, 32, true)]
    [TestCase(600, 512, false)]
    public async Task SafetynetAvatarProvider_should_bound_requests_and_cover_misses_and_exceptions(int requested, int expected, bool fail)
    {
        IAvatarProvider inner = Substitute.For<IAvatarProvider>();
        inner.GetAvatarAsync("author@example.com", null, expected).Returns(fail
            ? Task.FromException<byte[]?>(new IOException())
            : Task.FromResult<byte[]?>(null));
        SafetynetAvatarProvider provider = new(inner);

        byte[]? image = await provider.GetAvatarAsync("author@example.com", null, requested);

        await inner.Received(1).GetAvatarAsync("author@example.com", null, expected);
        AvatarImage.GetPixelSize(image).Should().Be(new PixelSize(1, 1));
    }

    [AvaloniaTest]
    public async Task StaticImageAvatarProvider_should_reuse_original_and_resized_images()
    {
        InitialsAvatarProvider initials = new();
        byte[] original = (await initials.GetAvatarAsync("author@example.com", "Author", 32))!;
        StaticImageAvatarProvider provider = new(original);

        (await provider.GetAvatarAsync("author@example.com", "Author", 32)).Should().BeSameAs(original);

        Task<byte[]?> resize = Task.Run(() => provider.GetAvatarAsync("author@example.com", "Author", 16));
        await WaitUntilAsync(() => resize.IsCompleted);
        byte[]? resized = await resize;
        AvatarImage.GetPixelSize(resized).Should().Be(new PixelSize(16, 16));
        (await provider.GetAvatarAsync("other@example.com", "Other", 16)).Should().BeSameAs(resized);
        provider.PerformsIo.Should().BeFalse();
    }

    [AvaloniaTest]
    [TestCase("fresh")]
    [TestCase("expired")]
    [TestCase("invalid")]
    [TestCase("local provider")]
    public async Task FileSystemAvatarCache_should_refresh_only_images_that_need_io(string cacheEntry)
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AvatarProvider.Value = AvatarProvider.Default;
        IFileSystem files = Substitute.For<IFileSystem>();
        IFileInfo file = Substitute.For<IFileInfo>();
        IFileInfoFactory fileFactory = Substitute.For<IFileInfoFactory>();
        IFile content = Substitute.For<IFile>();
        IDirectory folders = Substitute.For<IDirectory>();
        string path = Path.Join(AppSettings.AvatarImageCachePath, "author@example.com.32px.png");
        files.FileInfo.Returns(fileFactory);
        files.File.Returns(content);
        files.Directory.Returns(folders);
        fileFactory.New(path).Returns(file);
        file.Exists.Returns(true);
        file.LastWriteTime.Returns(cacheEntry == "expired" ? DateTime.Now.AddYears(-30) : DateTime.Now);
        InitialsAvatarProvider initials = new();
        byte[] cached = (await initials.GetAvatarAsync("author@example.com", "Author", 32))!;
        byte[] refreshed = (await initials.GetAvatarAsync("author@example.com", "Another Author", 32))!;
        content.ReadAllBytes(path).Returns(cacheEntry == "invalid" ? [1] : cached);
        IAvatarProvider inner = Substitute.For<IAvatarProvider>();
        inner.PerformsIo.Returns(cacheEntry != "local provider");
        inner.GetAvatarAsync("author@example.com", "Author", 32).Returns(Task.FromResult<byte[]?>(refreshed));
        FileSystemAvatarCache cache = new(inner, files);

        byte[]? result = await cache.GetAvatarAsync("author@example.com", "Author", 32);

        bool needsRefresh = cacheEntry is "expired" or "invalid";
        result.Should().BeSameAs(cacheEntry == "fresh" ? cached : refreshed);
        content.Received(cacheEntry is "fresh" or "invalid" ? 1 : 0).ReadAllBytes(path);
        content.Received(cacheEntry == "expired" ? 1 : 0).Delete(path);
        content.Received(needsRefresh ? 1 : 0).WriteAllBytes(path, refreshed);
        await inner.Received(cacheEntry == "fresh" ? 0 : 1).GetAvatarAsync("author@example.com", "Author", 32);
    }

    [AvaloniaTest]
    [TestCase(true, true)]
    [TestCase(true, false)]
    [TestCase(false, false)]
    public async Task AvatarDownloader_should_cache_valid_responses_and_reject_unusable_bodies(bool success, bool isImage)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        InitialsAvatarProvider initials = new();
        byte[] body = isImage ? (await initials.GetAvatarAsync("avatar@example.com", "Avatar", 16))! : "invalid image"u8.ToArray();
        using TcpListener listener = new(IPAddress.Loopback, 0);
        listener.Start();
        Uri uri = new($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/avatar-{Guid.NewGuid():N}");
        Task response = RespondAsync();
        AvatarDownloader downloader = new();

        byte[]? first = await downloader.DownloadImageAsync(uri).WaitAsync(timeout.Token);
        await response;
        byte[]? second = await downloader.DownloadImageAsync(uri).WaitAsync(timeout.Token);

        if (isImage)
        {
            first.Should().Equal(body);
            second.Should().BeSameAs(first);
        }
        else
        {
            first.Should().BeNull();
            second.Should().BeNull();
        }

        listener.Pending().Should().BeFalse();

        async Task RespondAsync()
        {
            using TcpClient client = await listener.AcceptTcpClientAsync(timeout.Token);
            await using NetworkStream stream = client.GetStream();
            using StreamReader reader = new(stream, leaveOpen: true);
            string? line = await reader.ReadLineAsync(timeout.Token);
            while (!string.IsNullOrEmpty(line))
            {
                line = await reader.ReadLineAsync(timeout.Token);
            }

            string status = success ? "200 OK" : "404 Not Found";
            byte[] headers = Encoding.ASCII.GetBytes(
                $"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(headers, timeout.Token);
            await stream.WriteAsync(body, timeout.Token);
        }
    }

    [AvaloniaTest]
    public async Task AvatarService_should_use_the_configured_provider_and_fallback_in_order()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.CustomAvatarTemplate.Value = "https://custom.example/avatar/{imagesize}";
        IAvatarDownloader downloader = Substitute.For<IAvatarDownloader>();
        Uri github = new("https://avatars.githubusercontent.com/example?s=32");
        Uri custom = new("https://custom.example/avatar/32");
        byte[] image = [1, 2, 3];
        downloader.DownloadImageAsync(github).Returns(Task.FromResult<byte[]?>(null));
        downloader.DownloadImageAsync(Arg.Is<Uri>(uri => uri.Host == "www.gravatar.com"))
            .Returns(Task.FromResult<byte[]?>(null));
        downloader.DownloadImageAsync(Arg.Is<Uri>(uri => uri.Host == "www.gravatar.com" && uri.Query.Contains("f=y", StringComparison.Ordinal)))
            .Returns(Task.FromResult<byte[]?>(image));
        downloader.DownloadImageAsync(custom).Returns(Task.FromResult<byte[]?>(image));

        IAvatarProvider defaultProvider = AvatarService.CreateAvatarProvider(AvatarProvider.Default, AvatarFallbackType.Identicon, downloader)!;
        (await defaultProvider.GetAvatarAsync("example@users.noreply.github.com", "Example", 32)).Should().BeSameAs(image);
        Received.InOrder(() =>
        {
            _ = downloader.DownloadImageAsync(github);
            _ = downloader.DownloadImageAsync(Arg.Is<Uri>(uri => uri.Host == "www.gravatar.com" && !uri.Query.Contains("f=y", StringComparison.Ordinal)));
            _ = downloader.DownloadImageAsync(Arg.Is<Uri>(uri => uri.Host == "www.gravatar.com" && uri.Query.Contains("f=y", StringComparison.Ordinal)));
        });

        downloader.ClearReceivedCalls();
        IAvatarProvider customProvider = AvatarService.CreateAvatarProvider(AvatarProvider.Custom, AvatarFallbackType.AuthorInitials, downloader)!;
        (await customProvider.GetAvatarAsync("author@example.com", "Author", 32)).Should().BeSameAs(image);
        await downloader.Received(1).DownloadImageAsync(custom);

        downloader.ClearReceivedCalls();
        IAvatarProvider localProvider = AvatarService.CreateAvatarProvider(AvatarProvider.None, null, downloader)!;
        AvatarImage.GetPixelSize(await localProvider.GetAvatarAsync("author@example.com", "Author", 32)).Should().Be(new PixelSize(32, 32));
        await downloader.DidNotReceiveWithAnyArgs().DownloadImageAsync(null);
    }

    [AvaloniaTest]
    public async Task AvatarColumnProvider_should_render_provider_bytes()
    {
        InitialsAvatarProvider initials = new();
        byte[] imageData = (await initials.GetAvatarAsync("author@example.com", "Author", 20))
            ?? throw new InvalidOperationException("The initials provider returned no image.");
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        provider.GetAvatarAsync("author@example.com", "Author", 20).Returns(Task.FromResult<byte[]?>(imageData));
        IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
        RevisionGridControl grid = new();
        AvatarColumnProvider column = new(grid, provider, cleaner);
        Image cell = (Image)column.CreateCell();
        GitRevision revision = CreateRevision();

        column.UpdateCell(cell, revision);
        await WaitUntilAsync(() => cell.Source is Bitmap);

        _ = provider.Received(1).GetAvatarAsync("author@example.com", "Author", 20);
        AvatarImage.GetPixelSize(imageData).Should().Be(new PixelSize(20, 20));
    }

    [AvaloniaTest]
    public void AvatarColumnProvider_should_start_at_the_Designer_width_and_follow_the_runtime_row_height()
    {
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
        RevisionGridControl grid = new();
        AvatarColumnProvider column = new(grid, provider, cleaner);

        column.Column.Width.Value.Should().Be(32);

        column.ApplyRowHeight(26);

        column.Column.Width.Value.Should().Be(26);
    }

    [AvaloniaTest]
    public async Task AvatarColumnProvider_should_request_the_runtime_cell_image_size()
    {
        byte[] imageData = (await new InitialsAvatarProvider().GetAvatarAsync(
            "author@example.com",
            "Author",
            22))!;
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        provider.GetAvatarAsync("author@example.com", "Author", 22)
            .Returns(Task.FromResult<byte[]?>(imageData));
        AvatarColumnProvider column = new(
            new RevisionGridControl(),
            provider,
            Substitute.For<IAvatarCacheCleaner>());
        Image cell = (Image)column.CreateCell();

        column.ApplyRowHeight(26);
        column.UpdateCell(cell, CreateRevision());
        await WaitUntilAsync(() => cell.Source is Bitmap);

        _ = provider.Received(1).GetAvatarAsync("author@example.com", "Author", 22);
    }

    [AvaloniaTest]
    public async Task Avatar_cell_should_retain_a_resolved_image_when_reattached_for_the_same_author()
    {
        byte[] imageData = (await new InitialsAvatarProvider().GetAvatarAsync(
            "author@example.com",
            "Author",
            20))!;
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        provider.GetAvatarAsync("author@example.com", "Author", 20)
            .Returns(Task.FromResult<byte[]?>(imageData));
        AvatarColumnProvider.AvatarCell cell = new(provider);
        Window window = new() { Content = cell };
        window.Show();
        try
        {
            cell.Load("author@example.com", "Author", cacheVersion: 0);
            await WaitUntilAsync(() => cell.Source is Bitmap);
            Bitmap resolved = (Bitmap)cell.Source!;

            window.Content = null;
            Dispatcher.UIThread.RunJobs();
            cell.Source.Should().BeSameAs(resolved);

            window.Content = cell;
            Dispatcher.UIThread.RunJobs();
            cell.Load("author@example.com", "Author", cacheVersion: 0);

            cell.Source.Should().BeSameAs(resolved);
            _ = provider.Received(1).GetAvatarAsync("author@example.com", "Author", 20);
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public async Task AvatarMemoryCache_should_leave_handed_out_bytes_usable_after_clearing()
    {
        byte[] imageData = [1, 2, 3];
        IAvatarProvider inner = Substitute.For<IAvatarProvider>();
        inner.GetAvatarAsync("author@example.com", "Author", 20).Returns(Task.FromResult<byte[]?>(imageData));
        AvatarMemoryCache cache = new(inner);

        byte[]? handedOut = await cache.GetAvatarAsync("author@example.com", "Author", 20);
        await cache.ClearCacheAsync();

        handedOut.Should().BeSameAs(imageData);
        handedOut.Should().Equal(1, 2, 3);
        (await cache.GetAvatarAsync("author@example.com", "Author", 20)).Should().BeSameAs(imageData);
        _ = inner.Received(2).GetAvatarAsync("author@example.com", "Author", 20);
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void avatarProviderToolStripMenuItem_DropDownOpening_should_select_current_provider()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AvatarProvider.Value = AvatarProvider.Custom;
        AvatarControl control = new();
        try
        {
            AvatarControl.TestAccessor accessor = control.GetTestAccessor();
            accessor.OpenAvatarProviderMenu();

            accessor.AvatarProviderMenuItems.OfType<MenuItem>()
                .Single(item => item.IsChecked).Tag.Should().Be(AvatarProvider.Custom);
        }
        finally
        {
            ((IDisposable)control).Dispose();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public void OnDefaultImageDropDownOpening_should_select_current_fallback_style()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AvatarFallbackType.Value = AvatarFallbackType.Wavatar;
        AvatarControl control = new();
        try
        {
            AvatarControl.TestAccessor accessor = control.GetTestAccessor();
            accessor.OpenAvatarFallbackMenu();

            accessor.AvatarFallbackMenuItems.OfType<MenuItem>()
                .Single(item => item.IsChecked).Tag.Should().Be(AvatarFallbackType.Wavatar);
        }
        finally
        {
            ((IDisposable)control).Dispose();
        }
    }

    [AvaloniaTest]
    [NonParallelizable]
    public async Task Avatar_menu_input_should_reopen_the_selected_provider_and_fallback_and_refresh_the_image()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.AvatarProvider.Value = AvatarProvider.Default;
        AppSettings.AvatarFallbackType.Value = AvatarFallbackType.AuthorInitials;
        AppSettings.ShowAuthorAvatarInCommitInfo.Value = true;
        const string email = "author@example.test";
        const string author = "Fixture Author";
        const string providerMenuName = "avatarProviderToolStripMenuItem";
        const string fallbackMenuName = "fallbackAvatarStyleToolStripMenuItem";
        byte[] bytes = (await new InitialsAvatarProvider().GetAvatarAsync(email, author, AppSettings.AuthorImageSizeInCommitInfo))!;
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        provider.GetAvatarAsync(email, author, AppSettings.AuthorImageSizeInCommitInfo).Returns(Task.FromResult<byte[]?>(bytes));
        IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
        cleaner.ClearCacheAsync().Returns(_ =>
        {
            cleaner.CacheCleared += Raise.Event();
            return Task.CompletedTask;
        });

        try
        {
            AvatarControl control = CreateAvatarControl(provider, cleaner);
            Window window = new() { Content = control, Width = 420, Height = 330 };
            window.Show();
            try
            {
                Image image = control.FindControl<Image>("_avatarImage")!;
                control.LoadImage(email, author);
                await WaitUntilAsync(() => image.Source is Bitmap bitmap && !ReferenceEquals(bitmap, GitUI.Properties.Images.User80));
                object? first = image.Source;
                ContextMenu menu = await OpenMenuAsync(window, image);
                MenuItem providerChoice = await OpenSubmenuAsync(menu, providerMenuName);
                FindChoice(providerChoice, AvatarProvider.Default).IsChecked.Should().BeTrue();
                Click(FindChoice(providerChoice, AvatarProvider.None), MouseButton.Left);
                await WaitUntilAsync(() => !menu.IsOpen && !ReferenceEquals(image.Source, first));
                AppSettings.AvatarProvider.Value.Should().Be(AvatarProvider.None);

                menu = await OpenMenuAsync(window, image);
                MenuItem fallbackChoice = await OpenSubmenuAsync(menu, fallbackMenuName);
                FindChoice(fallbackChoice, AvatarFallbackType.AuthorInitials).IsChecked.Should().BeTrue();
                Click(FindChoice(fallbackChoice, AvatarFallbackType.Retro), MouseButton.Left);
                await WaitUntilAsync(() => !menu.IsOpen && AppSettings.AvatarFallbackType.Value == AvatarFallbackType.Retro);

                menu = await OpenMenuAsync(window, image);
                Click(menu.Items.OfType<MenuItem>().Single(item => item.Name == "clearImagecacheToolStripMenuItem"), MouseButton.Left);
                await WaitUntilAsync(() => !menu.IsOpen && cleaner.ReceivedCalls().Count(call => call.GetMethodInfo().Name == nameof(IAvatarCacheCleaner.ClearCacheAsync)) == 3);
            }
            finally
            {
                window.Close();
                ((IDisposable)control).Dispose();
            }

            AvatarControl reopenedControl = CreateAvatarControl(provider, cleaner);
            Window reopened = new() { Content = reopenedControl, Width = 420, Height = 330 };
            reopened.Show();
            try
            {
                Image image = reopenedControl.FindControl<Image>("_avatarImage")!;
                ContextMenu menu = await OpenMenuAsync(reopened, image);
                MenuItem providerChoice = await OpenSubmenuAsync(menu, providerMenuName);
                FindChoice(providerChoice, AvatarProvider.None).IsChecked.Should().BeTrue();
                FindChoice(providerChoice, AvatarProvider.Default).IsChecked.Should().BeFalse();
                reopened.PressKey(Key.Escape, PhysicalKey.Escape);
                reopened.PressKey(Key.Escape, PhysicalKey.Escape);
                await WaitUntilAsync(() => !menu.IsOpen);

                menu = await OpenMenuAsync(reopened, image);
                MenuItem fallbackChoice = await OpenSubmenuAsync(menu, fallbackMenuName);
                FindChoice(fallbackChoice, AvatarFallbackType.Retro).IsChecked.Should().BeTrue();
                FindChoice(fallbackChoice, AvatarFallbackType.AuthorInitials).IsChecked.Should().BeFalse();
            }
            finally
            {
                reopened.Close();
                ((IDisposable)reopenedControl).Dispose();
            }
        }
        finally
        {
            settings.Dispose();
            AvatarService.UpdateAvatarProvider();
        }

        return;

        static void Click(Control control, MouseButton button)
        {
            TopLevel top = TopLevel.GetTopLevel(control)!;
            Point point = control.TranslatePoint(new Rect(control.Bounds.Size).Center, top)!.Value;
            top.MouseDown(point, button);
            top.MouseUp(point, button);
        }

        static MenuItem FindChoice(MenuItem parent, object choice)
            => parent.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, choice));

        static async Task<ContextMenu> OpenMenuAsync(Window window, Image image)
        {
            ContextMenu menu = image.ContextMenu!;
            using WriteableBitmap? frame = window.CaptureRenderedFrame();
            Click(image, MouseButton.Right);
            await WaitUntilAsync(() => menu.IsOpen);
            return menu;
        }

        static async Task<MenuItem> OpenSubmenuAsync(ContextMenu menu, string name)
        {
            MenuItem entry = menu.Items.OfType<MenuItem>().Single(item => item.Name == name);
            await WaitUntilAsync(() => TopLevel.GetTopLevel(entry) is not null && entry.Bounds.Width > 0);
            Click(entry, MouseButton.Left);
            await WaitUntilAsync(() => entry.IsSubMenuOpen && entry.Items.OfType<MenuItem>().All(item => item.Bounds.Width > 0));
            return entry;
        }
    }

    [AvaloniaTest]
    public async Task AvatarControl_should_refresh_external_cache_clear_without_blanking_the_current_image()
    {
        bool originalShowAvatar = AppSettings.ShowAuthorAvatarInCommitInfo;
        Window window = new();
        try
        {
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = true;
            byte[] firstImage = (await new InitialsAvatarProvider().GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo))!;
            byte[] secondImage = (await new InitialsAvatarProvider().GetAvatarAsync("author@example.com", "Changed Author", AppSettings.AuthorImageSizeInCommitInfo))!;
            TaskCompletionSource<byte[]?> refreshed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            IAvatarProvider provider = Substitute.For<IAvatarProvider>();
            provider.GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo)
                .Returns(Task.FromResult<byte[]?>(firstImage), refreshed.Task);
            IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
            AvatarControl control = CreateAvatarControl(provider, cleaner);
            window.Content = control;
            window.Show();
            control.LoadImage("author@example.com", "Author");
            await WaitUntilAsync(() => control.FindControl<Image>("_avatarImage")!.Source is Bitmap bitmap
                && !ReferenceEquals(bitmap, GitUI.Properties.Images.User80));
            Bitmap previous = (Bitmap)control.FindControl<Image>("_avatarImage")!.Source!;

            cleaner.CacheCleared += Raise.Event();
            await WaitUntilAsync(() => provider.ReceivedCalls().Count() == 2);

            control.FindControl<Image>("_avatarImage")!.Source.Should().BeSameAs(previous);
            using MemoryStream retained = new();
            ((Action)(() => previous.Save(retained, PngBitmapEncoderOptions.Default))).Should().NotThrow();
            refreshed.SetResult(secondImage);
            await WaitUntilAsync(() => control.FindControl<Image>("_avatarImage")!.Source is Bitmap bitmap
                && !ReferenceEquals(bitmap, previous));
        }
        finally
        {
            window.Close();
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = originalShowAvatar;
        }
    }

    [AvaloniaTest]
    public async Task AvatarControl_should_unsubscribe_while_detached_and_refresh_once_when_reattached()
    {
        bool originalShowAvatar = AppSettings.ShowAuthorAvatarInCommitInfo;
        Window window = new();
        try
        {
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = true;
            byte[] imageData = (await new InitialsAvatarProvider().GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo))!;
            IAvatarProvider provider = Substitute.For<IAvatarProvider>();
            provider.GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo).Returns(Task.FromResult<byte[]?>(imageData));
            IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
            AvatarControl control = CreateAvatarControl(provider, cleaner);
            window.Content = control;
            window.Show();
            control.LoadImage("author@example.com", "Author");
            await WaitUntilAsync(() => control.FindControl<Image>("_avatarImage")!.Source is Bitmap bitmap
                && !ReferenceEquals(bitmap, GitUI.Properties.Images.User80));
            Bitmap previous = (Bitmap)control.FindControl<Image>("_avatarImage")!.Source!;

            window.Content = null;
            cleaner.CacheCleared += Raise.Event();
            Dispatcher.UIThread.RunJobs();

            _ = provider.Received(1).GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo);
            control.FindControl<Image>("_avatarImage")!.Source.Should().BeSameAs(previous);
            window.Content = control;
            await WaitUntilAsync(() => control.FindControl<Image>("_avatarImage")!.Source is Bitmap bitmap
                && !ReferenceEquals(bitmap, previous));
            _ = provider.Received(2).GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo);

            window.Content = null;
            window.Content = control;
            await WaitUntilAsync(() => provider.ReceivedCalls().Count() == 3);
            cleaner.CacheCleared += Raise.Event();
            await WaitUntilAsync(() => provider.ReceivedCalls().Count() == 4);
            _ = provider.Received(4).GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo);
        }
        finally
        {
            window.Close();
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = originalShowAvatar;
        }
    }

    [AvaloniaTest]
    public async Task AvatarControl_should_refresh_its_own_clear_once_through_the_shared_event()
    {
        bool originalShowAvatar = AppSettings.ShowAuthorAvatarInCommitInfo;
        Window window = new();
        try
        {
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = true;
            byte[] imageData = (await new InitialsAvatarProvider().GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo))!;
            IAvatarProvider provider = Substitute.For<IAvatarProvider>();
            provider.GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo).Returns(Task.FromResult<byte[]?>(imageData));
            IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
            cleaner.ClearCacheAsync().Returns(_ =>
            {
                cleaner.CacheCleared += Raise.Event();
                return Task.CompletedTask;
            });
            AvatarControl control = CreateAvatarControl(provider, cleaner);
            window.Content = control;
            window.Show();
            control.LoadImage("author@example.com", "Author");
            await WaitUntilAsync(() => control.FindControl<Image>("_avatarImage")!.Source is Bitmap bitmap
                && !ReferenceEquals(bitmap, GitUI.Properties.Images.User80));

            control.ClearCache();
            await WaitUntilAsync(() => provider.ReceivedCalls().Count() == 2);
            Dispatcher.UIThread.RunJobs();

            _ = cleaner.Received(1).ClearCacheAsync();
            _ = provider.Received(2).GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo);
        }
        finally
        {
            window.Close();
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = originalShowAvatar;
        }
    }

    [AvaloniaTest]
    public async Task AvatarControl_should_cancel_pending_refresh_and_unsubscribe_when_disposed()
    {
        using AppSettingsTestScope settings = new();
        AppSettings.ShowAuthorAvatarInCommitInfo.Value = true;
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
        Queue<Func<Task>> workers = new();
        AvatarControl control = CreateAvatarControl(provider, cleaner, workers.Enqueue);
        Window window = new() { Content = control };
        try
        {
            window.Show();
            control.LoadImage("author@example.com", "Author");
            workers.Should().ContainSingle();
            Func<Task> pending = workers.Dequeue();

            ((IDisposable)control).Dispose();

            await pending.Should().ThrowAsync<OperationCanceledException>();
            cleaner.CacheCleared += Raise.Event();
            workers.Should().BeEmpty();
            provider.ReceivedCalls().Should().BeEmpty();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    public async Task AvatarControl_should_cancel_a_refresh_detached_before_its_worker_starts()
    {
        bool originalShowAvatar = AppSettings.ShowAuthorAvatarInCommitInfo;
        Window window = new();
        try
        {
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = true;
            byte[] imageData = (await new InitialsAvatarProvider().GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo))!;
            IAvatarProvider provider = Substitute.For<IAvatarProvider>();
            provider.GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo).Returns(Task.FromResult<byte[]?>(imageData));
            IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
            Queue<Func<Task>> workers = new();
            AvatarControl control = CreateAvatarControl(provider, cleaner, workers.Enqueue);
            window.Content = control;
            window.Show();
            control.LoadImage("author@example.com", "Author");
            await workers.Dequeue()();
            Bitmap previous = (Bitmap)control.FindControl<Image>("_avatarImage")!.Source!;

            cleaner.CacheCleared += Raise.Event();
            workers.Should().HaveCount(1);
            window.Content = null;
            Func<Task> detachedWorker = workers.Dequeue();

            await detachedWorker.Should().ThrowAsync<OperationCanceledException>();

            _ = provider.Received(1).GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo);
            control.FindControl<Image>("_avatarImage")!.Source.Should().BeSameAs(previous);
            cleaner.CacheCleared += Raise.Event();
            workers.Should().BeEmpty();

            window.Content = control;
            workers.Should().HaveCount(1);
            await workers.Dequeue()();
            _ = provider.Received(2).GetAvatarAsync("author@example.com", "Author", AppSettings.AuthorImageSizeInCommitInfo);
            control.FindControl<Image>("_avatarImage")!.Source.Should().NotBeSameAs(previous);
        }
        finally
        {
            window.Close();
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = originalShowAvatar;
        }
    }

    [AvaloniaTest]
    public async Task Avatar_cell_should_ignore_a_late_result_from_a_recycled_row()
    {
        byte[] firstImageData = (await new InitialsAvatarProvider().GetAvatarAsync(
            "first@example.com",
            "First Author",
            20))!;
        byte[] secondImageData = (await new InitialsAvatarProvider().GetAvatarAsync(
            "second@example.com",
            "Second Author",
            20))!;
        TaskCompletionSource<byte[]?> firstResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<byte[]?> secondResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        provider.GetAvatarAsync("first@example.com", "First Author", 20).Returns(firstResult.Task);
        provider.GetAvatarAsync("second@example.com", "Second Author", 20).Returns(secondResult.Task);
        AvatarColumnProvider.AvatarCell cell = new(provider);

        cell.Load("first@example.com", "First Author", cacheVersion: 0);
        Task<byte[]?> firstLoad = cell.LastLoadTask
            ?? throw new AssertionException("The first pending provider request must retain its presentation task.");
        firstLoad.IsCompleted.Should().BeFalse();
        cell.Load("second@example.com", "Second Author", cacheVersion: 0);
        Task<byte[]?> secondLoad = cell.LastLoadTask
            ?? throw new AssertionException("The recycled row must retain its own pending presentation task.");
        secondLoad.IsCompleted.Should().BeFalse();
        secondResult.SetResult(secondImageData);
        await WaitUntilAsync(() => secondLoad.IsCompleted);
        await secondLoad;
        Bitmap second = cell.Source.Should().BeOfType<Bitmap>().Which;
        second.Should().NotBeSameAs(GitUI.Properties.Images.User80,
            "the placeholder is also a bitmap and must not be mistaken for the completed second request");

        firstResult.SetResult(firstImageData);
        await WaitUntilAsync(() => firstLoad.IsCompleted);
        await firstLoad;

        cell.Source.Should().BeSameAs(second);
    }

    [AvaloniaTest]
    public async Task Avatar_cell_should_dispose_the_bitmap_replaced_for_a_different_author()
    {
        InitialsAvatarProvider initials = new();
        byte[] firstImageData = (await initials.GetAvatarAsync(
            "first@example.com",
            "First Author",
            20))!;
        byte[] secondImageData = (await initials.GetAvatarAsync(
            "second@example.com",
            "Second Author",
            20))!;
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        provider.GetAvatarAsync("first@example.com", "First Author", 20)
            .Returns(Task.FromResult<byte[]?>(firstImageData));
        provider.GetAvatarAsync("second@example.com", "Second Author", 20)
            .Returns(Task.FromResult<byte[]?>(secondImageData));
        AvatarColumnProvider.AvatarCell cell = new(provider);

        cell.Load("first@example.com", "First Author", cacheVersion: 0);
        await WaitUntilAsync(() => cell.Source is Bitmap);
        Bitmap replaced = (Bitmap)cell.Source!;

        cell.Load("second@example.com", "Second Author", cacheVersion: 0);
        await WaitUntilAsync(() => cell.Source is Bitmap bitmap && !ReferenceEquals(bitmap, replaced));

        using MemoryStream output = new();
        Action saveReplaced = () => replaced.Save(output, PngBitmapEncoderOptions.Default);
        saveReplaced.Should().Throw<ObjectDisposedException>();
    }

    [AvaloniaTest]
    public async Task Avatar_cache_clear_should_refresh_without_blanking_the_resolved_image()
    {
        byte[] firstImageData = (await new InitialsAvatarProvider().GetAvatarAsync(
            "author@example.com",
            "Author",
            20))!;
        byte[] refreshedImageData = (await new InitialsAvatarProvider().GetAvatarAsync(
            "author@example.com",
            "Changed Author",
            20))!;
        TaskCompletionSource<byte[]?> refreshedResult = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IAvatarProvider provider = Substitute.For<IAvatarProvider>();
        provider.GetAvatarAsync("author@example.com", "Author", 20)
            .Returns(Task.FromResult<byte[]?>(firstImageData), refreshedResult.Task);
        IAvatarCacheCleaner cleaner = Substitute.For<IAvatarCacheCleaner>();
        RevisionGridControl grid = new();
        AvatarColumnProvider column = new(grid, provider, cleaner);
        AvatarColumnProvider.AvatarCell cell = (AvatarColumnProvider.AvatarCell)column.CreateCell();
        GitRevision revision = CreateRevision();

        column.UpdateCell(cell, revision);
        await WaitUntilAsync(() => cell.Source is Bitmap);
        Bitmap first = (Bitmap)cell.Source!;

        cleaner.CacheCleared += Raise.Event();
        column.UpdateCell(cell, revision);

        cell.Source.Should().BeSameAs(first);
        _ = provider.Received(2).GetAvatarAsync("author@example.com", "Author", 20);

        refreshedResult.SetResult(refreshedImageData);
        await WaitUntilAsync(() => cell.Source is Bitmap bitmap && !ReferenceEquals(bitmap, first));
    }

    [AvaloniaTest]
    public async Task AvatarService_should_render_configured_author_initials_instead_of_the_safety_image()
    {
        AvatarProvider originalProvider = AppSettings.AvatarProvider;
        AvatarFallbackType originalFallback = AppSettings.AvatarFallbackType;
        try
        {
            AppSettings.AvatarProvider.Value = AvatarProvider.None;
            AppSettings.AvatarFallbackType.Value = AvatarFallbackType.AuthorInitials;
            AvatarService.UpdateAvatarProvider();
            await AvatarService.CacheCleaner.ClearCacheAsync();
            byte[] expected = (await new InitialsAvatarProvider().GetAvatarAsync(
                "nikola@example.com",
                "Nikola Begovic",
                20))!;

            byte[]? actual = await AvatarService.DefaultProvider.GetAvatarAsync(
                "nikola@example.com",
                "Nikola Begovic",
                20);

            actual.Should().Equal(expected);
        }
        finally
        {
            AppSettings.AvatarProvider.Value = originalProvider;
            AppSettings.AvatarFallbackType.Value = originalFallback;
            AvatarService.UpdateAvatarProvider();
            await AvatarService.CacheCleaner.ClearCacheAsync();
        }
    }

    [AvaloniaTest]
    public async Task CommitInfo_should_show_avatar_when_enabled()
    {
        bool originalShowAvatar = AppSettings.ShowAuthorAvatarInCommitInfo;
        AvatarProvider originalProvider = AppSettings.AvatarProvider;
        AvatarFallbackType originalFallback = AppSettings.AvatarFallbackType;
        try
        {
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = true;
            AppSettings.AvatarProvider.Value = AvatarProvider.None;
            AppSettings.AvatarFallbackType.Value = AvatarFallbackType.AuthorInitials;
            AvatarService.UpdateAvatarProvider();
            await AvatarService.CacheCleaner.ClearCacheAsync();

            CommitInfo control = new() { Revision = CreateRevision() };
            AvatarControl avatar = control.GetNativeTestSupport().Avatar;

            await WaitUntilAsync(() => avatar.FindControl<Image>("_avatarImage")!.Source is Bitmap);

            avatar.IsVisible.Should().BeTrue();
            avatar.FindControl<Image>("_avatarImage")!.Source.Should().BeOfType<Bitmap>();
        }
        finally
        {
            AppSettings.ShowAuthorAvatarInCommitInfo.Value = originalShowAvatar;
            AppSettings.AvatarProvider.Value = originalProvider;
            AppSettings.AvatarFallbackType.Value = originalFallback;
            AvatarService.UpdateAvatarProvider();
        }
    }

    [AvaloniaTest]
    public void AvatarControl_should_preserve_original_translation_keys()
    {
        ITranslation translation = Substitute.For<ITranslation>();
        AvatarControl control = new();

        control.AddTranslationItems(translation);

        translation.Received(1).AddTranslationItem(nameof(AvatarControl), "clearImagecacheToolStripMenuItem", "Text", "Clear image cache");
        translation.Received(1).AddTranslationItem(nameof(AvatarControl), "avatarProviderToolStripMenuItem", "Text", "Avatar provider");
        translation.Received(1).AddTranslationItem(nameof(AvatarControl), "registerGravatarToolStripMenuItem", "Text", "Register at gravatar.com");
    }

    private static GitRevision CreateRevision()
        => new(ObjectId.Parse("1234567890abcdef1234567890abcdef12345678"))
        {
            Subject = "Avatar revision",
            Author = "Author",
            AuthorEmail = "author@example.com",
            Committer = "Committer",
            CommitterEmail = "committer@example.com",
        };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 100; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition())
            {
                return;
            }

            await Task.Delay(10);
        }

        throw new TimeoutException("The avatar operation did not complete.");
    }
}
