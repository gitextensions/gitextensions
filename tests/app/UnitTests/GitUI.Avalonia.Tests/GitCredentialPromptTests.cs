using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.NUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using GitExtensions.Compat;
using GitUI;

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
