#include "pch.h"

#include "ShellMenuConfig.h"

namespace
{
    constexpr const wchar_t* RegKeyGitExtensions = L"SOFTWARE\\GitExtensions";
    constexpr const wchar_t* RegValueMenuItems = L"CascadeShellMenuItems";
    constexpr wchar_t NotInMenu = L'2';
}

// static
ShellMenuConfig ShellMenuConfig::Load()
{
    ShellMenuConfig config;

    std::array<wchar_t, 64> value{};
    if (DWORD size = sizeof(value);
        RegGetValueW(HKEY_CURRENT_USER, RegKeyGitExtensions, RegValueMenuItems,
            RRF_RT_REG_SZ, nullptr, value.data(), &size) == ERROR_SUCCESS)
        config.m_menuItems = value.data();

    return config;
}

bool ShellMenuConfig::IsEnabled(
    const GitExCommand command) const
{
    const auto index = static_cast<size_t>(std::to_underlying(command));
    return index >= m_menuItems.size() || m_menuItems[index] != NotInMenu;
}
