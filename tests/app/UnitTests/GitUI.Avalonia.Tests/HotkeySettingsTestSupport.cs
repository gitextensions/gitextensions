using System.ComponentModel;
using GitUI.Hotkey;
using GitUI.ScriptsEngine;
using NSubstitute;

namespace GitExtensionsTests;

internal static class HotkeySettingsTestSupport
{
    internal static HotkeySettingsManager CreateManagerWithoutUserScripts()
    {
        IScriptsManager scriptsManager = Substitute.For<IScriptsManager>();
        scriptsManager.GetScripts().Returns(new BindingList<ScriptInfo>());
        return new HotkeySettingsManager(scriptsManager);
    }
}
