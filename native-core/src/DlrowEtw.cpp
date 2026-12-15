#include "DlrowCore.h"
#include <windows.h>
#include <evntrace.h>
#include <cstddef>
#include <mutex>
#include <vector>

#pragma comment(lib, "advapi32.lib")

namespace {
TRACEHANDLE g_kernelTrace = 0;
std::mutex g_kernelTraceMutex;
constexpr ULONG kLatencyFlags = EVENT_TRACE_FLAG_DPC | EVENT_TRACE_FLAG_INTERRUPT;

int32_t Win32Result(ULONG status) noexcept {
    return status == ERROR_SUCCESS ? 0 : -static_cast<int32_t>(status);
}
}

extern "C" DLROW_API int32_t DlrowCore_StartKernelLatencyTrace(void) {
    std::lock_guard<std::mutex> lock(g_kernelTraceMutex);
    if (g_kernelTrace != 0) return -static_cast<int32_t>(ERROR_ALREADY_EXISTS);

    constexpr size_t propertySize = sizeof(EVENT_TRACE_PROPERTIES) + 2 * 1024;
    std::vector<std::byte> storage(propertySize);
    auto* properties = reinterpret_cast<EVENT_TRACE_PROPERTIES*>(storage.data());

    properties->Wnode.BufferSize = static_cast<ULONG>(propertySize);
    properties->Wnode.Flags = WNODE_FLAG_TRACED_GUID;
    properties->Wnode.ClientContext = 1;
    properties->LogFileMode = EVENT_TRACE_REAL_TIME_MODE | EVENT_TRACE_SYSTEM_LOGGER_MODE;
    properties->EnableFlags = kLatencyFlags;
    properties->MinimumBuffers = 4;
    properties->MaximumBuffers = 32;
    properties->FlushTimer = 1;

    TRACEHANDLE handle = 0;
    const ULONG status = StartTraceW(&handle, KERNEL_LOGGER_NAMEW, properties);
    if (status != ERROR_SUCCESS) return Win32Result(status);

    g_kernelTrace = handle;
    return 0;
}

extern "C" DLROW_API int32_t DlrowCore_StopKernelLatencyTrace(void) {
    std::lock_guard<std::mutex> lock(g_kernelTraceMutex);
    if (g_kernelTrace == 0) return 0;

    constexpr size_t propertySize = sizeof(EVENT_TRACE_PROPERTIES) + 2 * 1024;
    std::vector<std::byte> storage(propertySize);
    auto* properties = reinterpret_cast<EVENT_TRACE_PROPERTIES*>(storage.data());
    properties->Wnode.BufferSize = static_cast<ULONG>(propertySize);

    const ULONG status = ControlTraceW(
        g_kernelTrace, KERNEL_LOGGER_NAMEW, properties, EVENT_TRACE_CONTROL_STOP);

    g_kernelTrace = 0;
    return Win32Result(status);
}
