using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using GitUI;
using GitUI.Compat;

namespace GitExtensions.Compat;

internal sealed class GitCredentialPromptApplication(string prompt, Action<string>? consent = null) : Application
{
    public const string Command = "--git-askpass";

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        LinuxWindowChrome.Install(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            desktop.MainWindow = CreatePrompt(prompt, consent ?? (response => WriteResponse(Console.OpenStandardOutput(), response)),
                desktop.Shutdown, storageConsent: consent is not null);
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static Window CreatePrompt(string prompt, Action<string> writeResponse, Action<int> shutdown, bool storageConsent = false)
    {
        bool isConfirmation = storageConsent || prompt.Contains("(yes/no", StringComparison.OrdinalIgnoreCase);
        TextBox txtResponse = new()
        {
            Name = nameof(txtResponse),
            PasswordChar = IsUsernamePrompt(prompt) ? default : '\u25cf',
        };
        Button btnOK = new() { Content = isConfirmation ? TranslatedStrings.Yes : TranslatedStrings.OK, IsDefault = !storageConsent, MinWidth = 75 };
        Button btnCancel = new() { Content = isConfirmation ? TranslatedStrings.No : TranslatedStrings.Cancel, IsDefault = storageConsent, IsCancel = !isConfirmation || storageConsent, MinWidth = 75 };
        StackPanel panel = new()
        {
            Margin = new Thickness(16),
            Spacing = 12,
            Children = { new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap } },
        };
        if (!isConfirmation)
        {
            panel.Children.Add(txtResponse);
        }

        panel.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Children = { btnOK, btnCancel },
        });
        Window window = new()
        {
            Title = "Git Extensions",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            CanResize = false,
            CanMinimize = false,
            CanMaximize = false,
            Content = panel,
        };

        int status = 1;
        window.Opened += (_, _) =>
        {
            if (isConfirmation)
            {
                (storageConsent ? btnCancel : btnOK).Focus();
            }
            else
            {
                txtResponse.Focus();
            }
        };
        window.Closed += (_, _) => shutdown(status);
        btnCancel.Click += (_, _) =>
        {
            if (isConfirmation)
            {
                Respond("no");
            }
            else
            {
                window.Close();
            }
        };
        btnOK.Click += (_, _) => Respond(isConfirmation ? "yes" : txtResponse.Text ?? string.Empty);

        return window;

        void Respond(string response)
        {
            // Git's askpass protocol receives the answer on stdout as one line.
            if (response.AsSpan().IndexOfAny('\r', '\n') < 0)
            {
                writeResponse(response);
                status = 0;
            }

            txtResponse.Clear();
            window.Close();
        }
    }

    private static bool IsUsernamePrompt(string prompt)
        => prompt.StartsWith("Username for ", StringComparison.Ordinal) || prompt.StartsWith("Username:", StringComparison.Ordinal);

    private static void WriteResponse(Stream output, string response)
    {
        // The console code page can corrupt a password before Git receives it.
        using StreamWriter writer = new(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        writer.NewLine = "\n";
        writer.WriteLine(response);
    }

    internal static class TestAccessor
    {
        internal static void WriteResponse(Stream output, string response)
            => GitCredentialPromptApplication.WriteResponse(output, response);
    }
}
