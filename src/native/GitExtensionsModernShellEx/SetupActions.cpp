// Custom actions of the installer (see setup/installer/Product.wxs).
// They are not used by the shell extension itself.

#include "pch.h"

#include <Msi.h>
#include <MsiQuery.h>
#include <thread>

#include <winrt/base.h>
#include <winrt/windows.foundation.collections.h>
#include <winrt/windows.applicationmodel.h>
#include <winrt/windows.management.deployment.h>

using namespace winrt::Windows::Foundation;
using namespace winrt::Windows::Management::Deployment;

STDAPI RegisterExtension(const wchar_t* packagePath, const wchar_t* externalLocation);
STDAPI_(const wchar_t*) GetLastRegistrationError();

namespace
{
    // Must match ModernShellExtensionManager.PackageFamilyName
    constexpr const wchar_t* PackageFamilyName = L"GitExtensions.ModernShellEx_wbnnev551gwxy";
    constexpr const wchar_t* PackageFileName = L"GitExtensionsModernShellEx.msix";

    void Log(const MSIHANDLE install, const std::wstring& message)
    {
        PMSIHANDLE record = MsiCreateRecord(1);
        const std::wstring text = L"ModernShellEx: " + message;
        MsiRecordSetStringW(record, 0, text.c_str());
        MsiProcessMessage(install, INSTALLMESSAGE_INFO, record);
    }

    // Deferred actions can only read the property "CustomActionData"
    std::wstring GetCustomActionData(const MSIHANDLE install)
    {
        std::array<wchar_t, 1> empty{};
        DWORD length = 0;
        if (MsiGetPropertyW(install, L"CustomActionData", empty.data(), &length) != ERROR_MORE_DATA)
            return {};

        std::wstring value(++length, L'\0');
        if (MsiGetPropertyW(install, L"CustomActionData", value.data(), &length) != ERROR_SUCCESS)
            return {};

        value.resize(length);
        return value;
    }

    std::wstring ToFileUri(const std::wstring& path)
    {
        std::array<wchar_t, 2084> uri{};
        auto length = static_cast<DWORD>(uri.size());
        winrt::check_hresult(UrlCreateFromPathW(path.c_str(), uri.data(), &length, 0));
        return uri.data();
    }

    // Runs the action on an own thread in order to control its COM apartment
    template <typename Action>
    UINT Run(const MSIHANDLE install, Action action)
    {
        UINT result = ERROR_INSTALL_FAILURE;
        std::thread worker([install, &action, &result]
        {
            try
            {
                winrt::init_apartment(winrt::apartment_type::multi_threaded);
                action();
                result = ERROR_SUCCESS;
            }
            catch (const winrt::hresult_error& e)
            {
                Log(install, std::format(L"{} (0x{:08X})",
                    std::wstring_view(e.message()), static_cast<unsigned int>(e.code())));
            }
            catch (const std::exception& e)
            {
                Log(install, std::wstring(winrt::to_hstring(e.what())));
            }
        });
        worker.join();
        return result;
    }
}

// Elevated: stages the package and registers it for all users at their next logon
extern "C" UINT __stdcall ProvisionForAllUsers(const MSIHANDLE install)
{
    const std::wstring installDir = GetCustomActionData(install);
    return Run(install, [install, &installDir]
    {
        const PackageManager packageManager;
        const StagePackageOptions options;
        options.ExternalLocationUri(Uri(ToFileUri(installDir)));

        try
        {
            packageManager.StagePackageByUriAsync(
                Uri(ToFileUri(installDir + PackageFileName)), options).get();
        }
        catch (const winrt::hresult_error& e)
        {
            // The package may already be staged, so try to provision it nevertheless
            Log(install, L"staging failed: " + std::wstring(e.message()));
        }

        packageManager.ProvisionPackageForAllUsersAsync(PackageFamilyName).get();
        Log(install, L"package provisioned");
    });
}

// Impersonated: registers the package for the installing user right away
extern "C" UINT __stdcall RegisterForCurrentUser(const MSIHANDLE install)
{
    const std::wstring installDir = GetCustomActionData(install);
    return Run(install, [install, &installDir]
    {
        const HRESULT result = RegisterExtension(
            ToFileUri(installDir + PackageFileName).c_str(), ToFileUri(installDir).c_str());
        if (FAILED(result))
        {
            Log(install, GetLastRegistrationError());
            winrt::check_hresult(result);
        }

        Log(install, L"package registered");
    });
}

// Elevated: removes the package for all users
extern "C" UINT __stdcall DeprovisionForAllUsers(const MSIHANDLE install)
{
    return Run(install, [install]
    {
        const PackageManager packageManager;
        try
        {
            packageManager.DeprovisionPackageForAllUsersAsync(PackageFamilyName).get();
        }
        catch (const winrt::hresult_error& e)
        {
            // Fails if the package has only been registered by single users
            Log(install, L"deprovisioning failed: " + std::wstring(e.message()));
        }

        for (const auto& package : packageManager.FindPackages(PackageFamilyName))
        {
            packageManager.RemovePackageAsync(
                package.Id().FullName(), RemovalOptions::RemoveForAllUsers).get();
        }

        Log(install, L"package removed");
    });
}
