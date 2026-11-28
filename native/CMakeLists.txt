cmake_minimum_required(VERSION 3.23)
project(KsaDlssNative LANGUAGES CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "KsaDlssNative requires a 64-bit Windows target.")
endif()

set(KSA_VULKAN_SDK "${CMAKE_CURRENT_LIST_DIR}/../.deps/VulkanSDK-1.4.363.1" CACHE PATH "LunarG Vulkan SDK")
set(KSA_DLSS_SDK "${CMAKE_CURRENT_LIST_DIR}/../.deps/DLSS-310.9.16" CACHE PATH "NVIDIA DLSS SDK")
set(KSA_STREAMLINE_SDK "${CMAKE_CURRENT_LIST_DIR}/../.deps/Streamline-2.14.16" CACHE PATH "NVIDIA Streamline SDK")

foreach(required_file IN ITEMS
    "${KSA_VULKAN_SDK}/Include/vulkan/vulkan.h"
    "${KSA_VULKAN_SDK}/Lib/vulkan-1.lib"
    "${KSA_DLSS_SDK}/include/nvsdk_ngx_vk.h"
    "${KSA_DLSS_SDK}/lib/Windows_x86_64/x64/nvsdk_ngx_s.lib"
    "${KSA_DLSS_SDK}/lib/Windows_x86_64/rel/nvngx_dlss.dll"
    "${KSA_STREAMLINE_SDK}/include/sl_dlss_g.h"
    "${KSA_STREAMLINE_SDK}/lib/x64/sl.interposer.lib"
    "${KSA_STREAMLINE_SDK}/bin/x64/sl.dlss_g.dll"
)
    if(NOT EXISTS "${required_file}")
        message(FATAL_ERROR "Missing SDK file: ${required_file}\nRun setup.ps1 to prepare the project dependencies.")
    endif()
endforeach()

add_library(KsaDlssNative SHARED bridge.cpp)
target_compile_features(KsaDlssNative PRIVATE cxx_std_17)
target_include_directories(KsaDlssNative SYSTEM PRIVATE
    "${KSA_VULKAN_SDK}/Include"
    "${KSA_DLSS_SDK}/include"
    "${KSA_STREAMLINE_SDK}/include"
)
set_target_properties(KsaDlssNative PROPERTIES
    MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>"
)
if(MSVC)
    target_compile_options(KsaDlssNative PRIVATE /W4)
endif()
target_link_libraries(KsaDlssNative PRIVATE "${KSA_DLSS_SDK}/lib/Windows_x86_64/x64/nvsdk_ngx_s.lib" "${KSA_VULKAN_SDK}/Lib/vulkan-1.lib")

add_library(KsaFrameGen SHARED framegen.cpp)
target_compile_features(KsaFrameGen PRIVATE cxx_std_17)
target_include_directories(KsaFrameGen SYSTEM PRIVATE "${KSA_VULKAN_SDK}/Include" "${KSA_STREAMLINE_SDK}/include")
target_link_libraries(KsaFrameGen PRIVATE "${KSA_STREAMLINE_SDK}/lib/x64/sl.interposer.lib" "${KSA_VULKAN_SDK}/Lib/vulkan-1.lib")
