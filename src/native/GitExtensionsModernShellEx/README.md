# Modern Git Extensions shell extension

## Overview
This shell extension implements `IExplorerCommand` to provide Git Extensions commands in the Windows 11 context menu of Windows Explorer.
It consists of
- `GitExtensionsModernShellEx.dll`, the COM server, which also provides the functions to (un)register the package,
- `GitExtensionsModernShellEx.msix`, a sparse package ("external location"), which Windows needs in order to show the menu. The DLL is not part of the package, but stays in the installation directory.

It is used on 64-bit Windows 11 (build 22000 or later). The legacy extension (`GitExtensionsShellEx`) is used on older versions of Windows and as fallback.

## Menu content
The menu follows the settings of the current user in `HKCU\SOFTWARE\GitExtensions`:
- `CascadeShellMenuItems`: which commands are shown. The Windows 11 context menu does not support entries at top level, so all of them are in the _Git Extensions_ submenu.
- `AlwaysShowAllCommands`: do not hide commands which do not fit the selection.

Unlike in the legacy extension, holding <kbd>Shift</kbd> does not show all commands.

## Building
The extension is built together with the other native projects. It needs the Visual Studio C++ tools and a Windows SDK.

```powershell
dotnet build src\native\build.proj -c Release
```

The DLL and the package are placed in `artifacts\<Configuration>\publish\GitExtensions`.

## Signing
Windows only installs the package if it is signed with a trusted certificate, whose subject equals the `Publisher` in `Package.appxmanifest`.

Local builds sign the package automatically using `SignMsixWithDevCert.ps1`:
- It creates a self-signed certificate `%APPDATA%\GitExtensions\GitExtensions\dev.pfx` (password `gitextensions`), or reuses the existing one.
- It adds the certificate to the store _Local Machine \ Trusted People_, asking for elevation if necessary.

CI builds (`ContinuousIntegrationBuild` or `CI` is `true`) skip this step. Release packages need to be signed with the release certificate.

To install a locally built setup on another computer, import `dev.cer` (next to `dev.pfx`) there into _Local Machine \ Trusted People_ first. The current user store is not sufficient.

## Registration
The package is registered per user.

### By the setup
On Windows 11 the setup provisions the package for all users and registers it for the installing user (see `SetupActions.cpp`).
Uninstalling removes it for all users, upgrades keep it.

A failure does not abort the setup. To check the result, create a log with `msiexec /i <setup>.msi /l*v <file>` and search it for `ModernShellEx:`.

Other users may need to sign out and in once until the menu appears.

### By the application
_Settings > Shell extension_ and the settings checklist (un)register the extension for the current user.
If the registration fails, the legacy extension is registered instead.

### Manually
For a local build:

```powershell
Add-AppxPackage -Path <directory>\GitExtensionsModernShellEx.msix -ExternalLocation <directory>
```

```powershell
Get-AppxPackage GitExtensions.ModernShellEx | Remove-AppxPackage
```

## Changing the package
- Windows does not replace an installed package by a different one with the same version, so increase `Version` in `Package.appxmanifest` when changing the manifest.
- The package family name depends on `Name` and `Publisher`. It is repeated in `SetupActions.cpp` and `ModernShellExtensionManager.cs`.
- The class ID in the manifest must match the one in `ModernShellEx.cpp`.

## Troubleshooting
- Certificate or signing errors: verify that the certificate is in _Local Machine \ Trusted People_.
- Deployment errors are logged in the event log _Applications and Services Logs > Microsoft > Windows > AppXDeploymentServer_.
- The DLL is loaded by `dllhost.exe` and may stay locked for a while after the menu has been used.
