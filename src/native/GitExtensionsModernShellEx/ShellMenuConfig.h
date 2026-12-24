#pragma once

#include "pch.h"
#include "CommandInfo.h"

/// <summary>
///  Reads which commands the user wants to see in the shell context menu.
/// </summary>
/// <remarks>
///  Uses the setting shared with the legacy shell extension,
///  HKEY_CURRENT_USER\SOFTWARE\GitExtensions, value CascadeShellMenuItems.
///  It holds one character per <see cref="GitExCommand"/> in declaration order:
///    '0' = top level, '1' = sub-menu, '2' = not shown.
///
///  The value AlwaysShowAllCommands ("true"/"false") of the same key disables
///  hiding of commands which do not fit the selection.
///
///  The modern context menu only supports a single top level entry per application,
///  so '0' is treated like '1'.
/// </remarks>
class ShellMenuConfig
{
public:
    /// <summary>Loads the configuration from the registry. Commands are shown by default.</summary>
    static ShellMenuConfig Load();

    /// <summary>Returns <see langword="true"/> if the command should be displayed.</summary>
    bool IsEnabled(GitExCommand command) const;

    /// <summary>Returns the conditions under which a command is displayed.</summary>
    CommandFlags EffectiveFlags(CommandFlags flags) const;

private:
    std::wstring m_menuItems;
    bool m_alwaysShowAllCommands{ false };
};
