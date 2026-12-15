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

DLROW_API int32_t DlrowCore_StartKernelLatencyTrace(void);
DLROW_API int32_t DlrowCore_StopKernelLatencyTrace(void);

#ifdef __cplusplus
}
#endif
