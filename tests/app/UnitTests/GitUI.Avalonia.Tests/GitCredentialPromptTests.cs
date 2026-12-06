using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using GitExtensions.Compat;

namespace GitExtensionsTests;

[TestFixture]
public sealed class GitCredentialPromptTests
{
    [AvaloniaTest]
    [TestCase("Username for 'https://example.invalid': ", false, false)]
    [TestCase("Password for 'https://fixture@example.invalid': ", true, false)]
    [TestCase("Password for 'https://fixture@example.invalid': ", true, true)]
    public void Askpass_should_report_only_an_accepted_response(string prompt, bool masked, bool cancel)
    {
        List<string> responses = [];
        List<int> statuses = [];
        Window window = GitCredentialPromptApplication.CreatePrompt(prompt, responses.Add, statuses.Add);
        try
        {
            window.Show();
            window.UpdateLayout();
            TextBox txtResponse = window.GetVisualDescendants().OfType<TextBox>().Single();
            (txtResponse.PasswordChar != default).Should().Be(masked);
            txtResponse.Text = "fixture-response";

            if (cancel)
            {
                window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, keySymbol: null);
                responses.Should().BeEmpty();
                statuses.Should().Equal(1);
            }
            else
            {
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, keySymbol: null);
                responses.Should().Equal("fixture-response");
                statuses.Should().Equal(0);
            }
        }
        finally
        {
            window.Close();
        }
    }
}
