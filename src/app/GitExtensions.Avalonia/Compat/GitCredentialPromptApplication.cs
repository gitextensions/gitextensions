using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Themes.Fluent;
using GitUI;
using GitUI.Compat;

namespace GitExtensions.Compat;

internal sealed class GitCredentialPromptApplication(string prompt) : Application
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
            desktop.MainWindow = CreatePrompt(prompt, Console.WriteLine, desktop.Shutdown);
        }

        base.OnFrameworkInitializationCompleted();
    }

    internal static Window CreatePrompt(string prompt, Action<string> writeResponse, Action<int> shutdown)
    {
        TextBox txtResponse = new()
        {
            Name = nameof(txtResponse),
            PasswordChar = IsUsernamePrompt(prompt) ? default : '\u25cf',
        };
        Button btnOK = new() { Content = TranslatedStrings.OK, IsDefault = true, MinWidth = 75 };
        Button btnCancel = new() { Content = TranslatedStrings.Cancel, IsCancel = true, MinWidth = 75 };
        Window window = new()
        {
            Title = "Git Extensions",
            Width = 420,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            CanResize = false,
            CanMinimize = false,
            CanMaximize = false,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap },
                    txtResponse,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { btnOK, btnCancel },
                    },
                },
            },
        };

        int status = 1;
        window.Opened += (_, _) => txtResponse.Focus();
        window.Closed += (_, _) => shutdown(status);
        btnCancel.Click += (_, _) => window.Close();
        btnOK.Click += (_, _) =>
        {
            // Git's askpass protocol receives the answer on stdout as one line.
            string response = txtResponse.Text ?? string.Empty;
            if (response.AsSpan().IndexOfAny('\r', '\n') < 0)
            {
                writeResponse(response);
                status = 0;
            }

            txtResponse.Clear();
            window.Close();
        };

        return window;
    }

    private static bool IsUsernamePrompt(string prompt)
        => prompt.StartsWith("Username for ", StringComparison.Ordinal) || prompt.StartsWith("Username:", StringComparison.Ordinal);
}
