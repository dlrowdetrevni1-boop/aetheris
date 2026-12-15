#pragma once
#include <stdint.h>

#ifdef DLROW_CORE_EXPORTS
#define DLROW_API __declspec(dllexport)
#else
#define DLROW_API __declspec(dllimport)
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct DlrowResult {
    int32_t code;
    uint32_t win32_error;
    int32_t ntstatus;
} DlrowResult;

DLROW_API uint32_t DlrowCore_GetAbiVersion(void);
DLROW_API DlrowResult DlrowCore_SetServiceStartType(const wchar_t* service_name, uint32_t start_type);
DLROW_API DlrowResult DlrowCore_StopService(const wchar_t* service_name);
DLROW_API DlrowResult DlrowCore_QueryService(const wchar_t* service_name, uint32_t* start_type, uint32_t* state);
DLROW_API DlrowResult DlrowCore_SetTimerResolution(uint32_t desired_100ns, int32_t enable, uint32_t* current_100ns);
DLROW_API DlrowResult DlrowCore_QueryTimerResolution(uint32_t* minimum_100ns, uint32_t* maximum_100ns, uint32_t* current_100ns);
DLROW_API DlrowResult DlrowCore_GetActivePowerScheme(wchar_t* guid_buffer, uint32_t guid_buffer_count);
DLROW_API DlrowResult DlrowCore_SetActivePowerScheme(const wchar_t* guid_text);
DLROW_API int32_t DlrowCore_StartKernelLatencyTrace(void);
DLROW_API int32_t DlrowCore_StopKernelLatencyTrace(void);

#ifdef __cplusplus
}
#endif
