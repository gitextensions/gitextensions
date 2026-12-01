using Avalonia.Headless.NUnit;
using GitUI.UserManual;

namespace GitExtensionsTests;

[TestFixture]
public sealed class UserManualTests
{
    [AvaloniaTest]
    [TestCase(true, false, "rewrite-history", true)]
    [TestCase(true, false, "", true)]
    [TestCase(false, false, "rewrite-history", false)]
    [TestCase(true, true, "rewrite-history", false)]
    public void Help_should_select_a_launchable_manual_preserving_the_section(bool installed, bool useLinuxPortal, string anchor, bool expectLocal)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"Git Extensions help #{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            string indexPath = Path.Combine(directory, "index.html");
            if (installed)
            {
                File.WriteAllText(indexPath, "<!doctype html><title>Manual</title>");
            }

            const string section = "modify_history";
            IProvideUserManual manual = UserManual.For(section, anchor, directory, useLinuxPortal);
            Uri uri = new(manual.GetUrl());
            uri.IsFile.Should().Be(expectLocal);
            uri.Fragment.Should().Be(anchor.Length == 0 ? string.Empty : $"#{anchor}");
            if (expectLocal)
            {
                uri.LocalPath.Should().Be(indexPath);
                uri.AbsoluteUri.Should().Contain("%20").And.Contain("%23");
            }
            else
            {
                uri.AbsoluteUri.Should().Be(new StandardHtmlUserManual(section, anchor).GetUrl());
            }
        }
        finally
        {
            TestDirectory.Delete(directory);
        }
    }
}
