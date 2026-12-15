cmake_minimum_required(VERSION 3.25)
project(dlrow_core LANGUAGES CXX)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)

add_library(dlrow-core SHARED
    src/DlrowCore.cpp
    src/DlrowEtw.cpp
)

target_include_directories(dlrow-core PRIVATE include src)
target_compile_definitions(dlrow-core PRIVATE DLROW_CORE_EXPORTS WIN32_LEAN_AND_MEAN NOMINMAX UNICODE _UNICODE)
target_compile_options(dlrow-core PRIVATE /W4 /EHsc /permissive-)

target_link_libraries(dlrow-core PRIVATE advapi32 powrprof ntdll ole32)
set_target_properties(dlrow-core PROPERTIES
    OUTPUT_NAME "dlrow-core"
    RUNTIME_OUTPUT_DIRECTORY "${CMAKE_BINARY_DIR}/bin"
)
