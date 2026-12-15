#include "DlrowCore.h"
#include "win32_raii.hpp"

#include <windows.h>
#include <objbase.h>
#include <powrprof.h>
using NTSTATUS = LONG;

extern "C" NTSTATUS NTAPI NtSetTimerResolution(
    ULONG desired_resolution, BOOLEAN set_resolution, PULONG actual_resolution);
extern "C" NTSTATUS NTAPI NtQueryTimerResolution(
    PULONG minimum_resolution, PULONG maximum_resolution, PULONG actual_resolution);
extern "C" ULONG NTAPI RtlNtStatusToDosError(NTSTATUS status);
#include <string>
#include <algorithm>

#pragma comment(lib, "advapi32.lib")
#pragma comment(lib, "powrprof.lib")
#pragma comment(lib, "ntdll.lib")

namespace {

DlrowResult result_ok() noexcept { return {0, ERROR_SUCCESS, 0}; }

DlrowResult result_win32(DWORD error) noexcept {
    return {-1, error, 0};
}

bool valid_text(const wchar_t* value) noexcept {
    return value != nullptr && *value != L'\0';
}

} // namespace

extern "C" DLROW_API uint32_t DlrowCore_GetAbiVersion(void) {
    return 0x00010000u;
}

extern "C" DLROW_API DlrowResult DlrowCore_SetServiceStartType(
    const wchar_t* service_name, uint32_t start_type) {
    if (!valid_text(service_name) || start_type > SERVICE_DISABLED)
        return result_win32(ERROR_INVALID_PARAMETER);

    dlrow::service_handle scm(OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT));
    if (!scm) return result_win32(GetLastError());

    dlrow::service_handle service(OpenServiceW(
        scm.value, service_name, SERVICE_CHANGE_CONFIG | SERVICE_QUERY_STATUS));
    if (!service) return result_win32(GetLastError());

    if (!ChangeServiceConfigW(service.value, SERVICE_NO_CHANGE, start_type,
                              SERVICE_NO_CHANGE, nullptr, nullptr, nullptr,
                              nullptr, nullptr, nullptr, nullptr)) {
        return result_win32(GetLastError());
    }

    return result_ok();
}

extern "C" DLROW_API DlrowResult DlrowCore_StopService(const wchar_t* service_name) {
    if (!valid_text(service_name)) return result_win32(ERROR_INVALID_PARAMETER);

    dlrow::service_handle scm(OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT));
    if (!scm) return result_win32(GetLastError());

    dlrow::service_handle service(OpenServiceW(
        scm.value, service_name, SERVICE_STOP | SERVICE_QUERY_STATUS));
    if (!service) return result_win32(GetLastError());

    SERVICE_STATUS status{};
    if (!ControlService(service.value, SERVICE_CONTROL_STOP, &status)) {
        const auto error = GetLastError();
        if (error == ERROR_SERVICE_NOT_ACTIVE || status.dwCurrentState == SERVICE_STOPPED)
            return result_ok();
        return result_win32(error);
    }

    return result_ok();
}

extern "C" DLROW_API DlrowResult DlrowCore_QueryService(
    const wchar_t* service_name, uint32_t* start_type, uint32_t* state) {
    if (!valid_text(service_name) || !start_type || !state)
        return result_win32(ERROR_INVALID_PARAMETER);

    *start_type = 0;
    *state = 0;

    dlrow::service_handle scm(OpenSCManagerW(nullptr, nullptr, SC_MANAGER_CONNECT));
    if (!scm) return result_win32(GetLastError());

    dlrow::service_handle service(OpenServiceW(
        scm.value, service_name, SERVICE_QUERY_CONFIG | SERVICE_QUERY_STATUS));
    if (!service) return result_win32(GetLastError());

    DWORD needed = 0;
    QueryServiceConfigW(service.value, nullptr, 0, &needed);
    if (GetLastError() != ERROR_INSUFFICIENT_BUFFER) return result_win32(GetLastError());

    std::wstring buffer(needed / sizeof(wchar_t) + 1, L'\0');
    auto* config = reinterpret_cast<QUERY_SERVICE_CONFIGW*>(buffer.data());
    if (!QueryServiceConfigW(service.value, config, needed, &needed))
        return result_win32(GetLastError());

    SERVICE_STATUS_PROCESS status{};
    DWORD returned = 0;
    if (!QueryServiceStatusEx(service.value, SC_STATUS_PROCESS_INFO,
                              reinterpret_cast<LPBYTE>(&status), sizeof(status), &returned))
        return result_win32(GetLastError());

    *start_type = config->dwStartType;
    *state = status.dwCurrentState;
    return result_ok();
}
extern "C" DLROW_API DlrowResult DlrowCore_SetTimerResolution(
    uint32_t desired_100ns, int32_t enable, uint32_t* current_100ns) {
    if (!current_100ns || (enable != 0 && desired_100ns == 0))
        return result_win32(ERROR_INVALID_PARAMETER);

    ULONG current = 0;
    const NTSTATUS status = NtSetTimerResolution(
        desired_100ns, enable != 0 ? TRUE : FALSE, &current);

    *current_100ns = current;
    if (status < 0) return { -2, RtlNtStatusToDosError(status), static_cast<int32_t>(status) };
    return result_ok();
}

extern "C" DLROW_API DlrowResult DlrowCore_QueryTimerResolution(
    uint32_t* minimum_100ns, uint32_t* maximum_100ns, uint32_t* current_100ns) {
    if (!minimum_100ns || !maximum_100ns || !current_100ns)
        return result_win32(ERROR_INVALID_PARAMETER);

    ULONG minimum = 0;
    ULONG maximum = 0;
    ULONG current = 0;
    // NtQueryTimerResolution returns maximum interval first, then minimum interval.
    const NTSTATUS status = NtQueryTimerResolution(&maximum, &minimum, &current);

    if (status < 0) return { -2, RtlNtStatusToDosError(status), static_cast<int32_t>(status) };
    *minimum_100ns = static_cast<uint32_t>(minimum);
    *maximum_100ns = static_cast<uint32_t>(maximum);
    *current_100ns = static_cast<uint32_t>(current);
    return result_ok();
}

extern "C" DLROW_API DlrowResult DlrowCore_GetActivePowerScheme(
    wchar_t* guid_buffer, uint32_t guid_buffer_count) {
    if (!guid_buffer || guid_buffer_count < 39)
        return result_win32(ERROR_INSUFFICIENT_BUFFER);

    GUID* guid = nullptr;
    const auto status = PowerGetActiveScheme(nullptr, &guid);
    if (status != ERROR_SUCCESS) return result_win32(status);
    if (!guid) return result_win32(ERROR_NOT_FOUND);

    const int written = StringFromGUID2(*guid, guid_buffer, static_cast<int>(guid_buffer_count));
    LocalFree(guid);
    if (written == 0)
        return result_win32(ERROR_INSUFFICIENT_BUFFER);

    return result_ok();
}

extern "C" DLROW_API DlrowResult DlrowCore_SetActivePowerScheme(
    const wchar_t* guid_text) {
    if (!valid_text(guid_text)) return result_win32(ERROR_INVALID_PARAMETER);

    GUID guid{};
    if (CLSIDFromString(guid_text, &guid) != S_OK)
        return result_win32(ERROR_INVALID_PARAMETER);

    const auto status = PowerSetActiveScheme(nullptr, &guid);
    return status == ERROR_SUCCESS ? result_ok() : result_win32(status);
}
