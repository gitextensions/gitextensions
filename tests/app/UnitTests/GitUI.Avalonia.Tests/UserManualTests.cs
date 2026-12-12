using Avalonia.Headless.NUnit;
using GitUI.UserManual;

namespace GitExtensionsTests;

[TestFixture]
public sealed class UserManualTests
{
    [AvaloniaTest]
    [TestCase(true, true)]
    [TestCase(false, true)]
    [TestCase(false, false)]
    [TestCase(false, null)]
    public void Help_should_resolve_the_application_manual_then_the_configured_installation(bool packaged, bool? installed)
    {
        string directory = Path.Combine(Path.GetTempPath(), $"Git Extensions help #{Guid.NewGuid():N}");
        string application = Path.Combine(directory, "portable application");
        string configured = Path.Combine(directory, "configured installation");
        string applicationHelp = Path.Combine(application, "help");
        string configuredHelp = Path.Combine(configured, "help");
        Directory.CreateDirectory(directory);
        try
        {
            if (packaged)
            {
                WriteManual(applicationHelp);
            }

            if (installed == true)
            {
                WriteManual(configuredHelp);
            }

            int installLookups = 0;
            string location = SingleHtmlUserManual.ResolveLocation(application, () =>
            {
                installLookups++;
                return installed is null ? null : configured;
            });
            installLookups.Should().Be(packaged ? 0 : 1);
            location.Should().Be(!packaged && installed == true ? configuredHelp : applicationHelp);
            Uri launch = new(UserManual.For("modify_history", "rewrite-history", location, useLinuxPortal: false).GetUrl());
            launch.IsFile.Should().Be(packaged || installed == true);
            launch.Fragment.Should().Be("#rewrite-history");
        }
        finally
        {
            TestDirectory.Delete(directory);
        }

        static void WriteManual(string location)
        {
            Directory.CreateDirectory(location);
            File.WriteAllText(Path.Combine(location, "index.html"), "<!doctype html><title>Manual</title>");
        }
    }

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
