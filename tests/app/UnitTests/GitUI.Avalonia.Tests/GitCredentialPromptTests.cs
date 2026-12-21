using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using GitExtensions.Compat;
using GitUI;
using NSubstitute;

namespace GitExtensionsTests;

[TestFixture]
public sealed class GitCredentialPromptTests
{
    [AvaloniaTest]
    [TestCase(false)]
    [TestCase(true)]
    public void Storage_consent_should_require_an_explicit_yes(bool accept)
    {
        List<string> answers = [];
        Window window = GitCredentialPromptApplication.CreatePrompt("Save in the sandbox keyring?", answers.Add, _ => { }, storageConsent: true);
        try
        {
            window.Show();
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<TextBox>().Should().BeEmpty();
            Button[] buttons = window.GetVisualDescendants().OfType<Button>().Where(button => button.Content is string).ToArray();
            buttons.Single(button => button.IsDefault).Content.Should().Be(TranslatedStrings.No);
            if (accept)
            {
                buttons.Single(button => Equals(button.Content, TranslatedStrings.Yes)).Focus();
            }

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
            answers.Should().Equal(accept ? "yes" : "no");
        }
        finally
        {
            window.Close();
        }
    }

    [Test]
    public Task Askpass_should_follow_platform_theme_changes()
        => DedicatedHeadlessTestSession.RunAsync(() =>
        {
            GitCredentialPromptApplication app = Application.Current.Should().BeOfType<GitCredentialPromptApplication>().Which;
            Window window = GitCredentialPromptApplication.CreatePrompt("Username for example.invalid", _ => { }, _ => { });
            try
            {
                window.Show();
                IPlatformSettings settings = app.PlatformSettings!;
                foreach (PlatformThemeVariant variant in new[] { PlatformThemeVariant.Light, PlatformThemeVariant.Dark, PlatformThemeVariant.Light })
                {
                    PlatformColorValues colors = new() { ThemeVariant = variant };
                    settings.GetColorValues().Returns(colors);
                    settings.ColorValuesChanged += Raise.Event<EventHandler<PlatformColorValues>>(settings, colors);
                    Dispatcher.UIThread.RunJobs();
                    ThemeVariant expected = variant == PlatformThemeVariant.Light ? ThemeVariant.Light : ThemeVariant.Dark;
                    app.ActualThemeVariant.Should().Be(expected);
                    window.ActualThemeVariant.Should().Be(expected);
                    window.GetVisualDescendants().OfType<TextBox>().Single().ActualThemeVariant.Should().Be(expected);
                }
            }
            finally
            {
                window.Close();
            }

            return Task.CompletedTask;
        }, () => AppBuilder.Configure(() => new GitCredentialPromptApplication("Username for example.invalid"))
            .UseHeadless(new AvaloniaHeadlessPlatformOptions())
            .AfterPlatformServicesSetup(_ =>
            {
                // The headless backend has no desktop preference switch. Replace its settings in this isolated session.
                IPlatformSettings settings = Substitute.For<IPlatformSettings>();
                settings.GetColorValues().Returns(new PlatformColorValues());
                Type locator = typeof(AvaloniaLocator);
                object current = locator.GetProperty("CurrentMutable")!.GetValue(null)!;
                IPlatformSettings original = (IPlatformSettings)locator.GetMethod("GetService")!.Invoke(current, [typeof(IPlatformSettings)])!;
                settings.HotkeyConfiguration.Returns(original.HotkeyConfiguration);
                object binding = locator.GetMethod("Bind")!.MakeGenericMethod(typeof(IPlatformSettings)).Invoke(current, null)!;
                binding.GetType().GetMethod("ToConstant")!.MakeGenericMethod(typeof(IPlatformSettings)).Invoke(binding, [settings]);
            }));

    [AvaloniaTest]
    [TestCase("Username for 'https://example.invalid': ", false, false)]
    [TestCase("Password for 'https://fixture@example.invalid': ", true, false)]
    [TestCase("Password for 'https://fixture@example.invalid': ", true, true)]
    public void Askpass_should_report_only_an_accepted_response(string prompt, bool masked, bool cancel)
    {
        using MemoryStream response = new();
        List<int> statuses = [];
        Window window = GitCredentialPromptApplication.CreatePrompt(
            prompt, answer => GitCredentialPromptApplication.TestAccessor.WriteResponse(response, answer), statuses.Add);
        try
        {
            window.Show();
            window.UpdateLayout();
            TextBox txtResponse = window.GetVisualDescendants().OfType<TextBox>().Single();
            (txtResponse.PasswordChar != default).Should().Be(masked);
            txtResponse.Text = "šifra-密码";

            if (cancel)
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                response.ToArray().Should().BeEmpty();
                statuses.Should().Equal(1);
            }
            else
            {
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
                response.ToArray().Should().Equal("šifra-密码\n"u8.ToArray());
                statuses.Should().Equal(0);
            }
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTest]
    [TestCase("(yes/no)", true)]
    [TestCase("(yes/no)", false)]
    [TestCase("(yes/no/[fingerprint])", true)]
    [TestCase("(yes/no/[fingerprint])", false)]
    public void Askpass_should_offer_SSH_confirmation_and_write_its_answer(string question, bool accept)
    {
        using MemoryStream response = new();
        List<int> statuses = [];
        Window window = GitCredentialPromptApplication.CreatePrompt($"Continue connecting {question}? ",
            answer => GitCredentialPromptApplication.TestAccessor.WriteResponse(response, answer), statuses.Add);
        try
        {
            window.Show();
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<TextBox>().Should().BeEmpty();
            string label = accept ? TranslatedStrings.Yes : TranslatedStrings.No;
            Button button = window.GetVisualDescendants().OfType<Button>().Single(item => Equals(item.Content, label));
            Point point = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);

            response.ToArray().Should().Equal((accept ? "yes\n"u8 : "no\n"u8).ToArray());
            statuses.Should().Equal(0);
        }
        finally
        {
            window.Close();
        }
    }
}
