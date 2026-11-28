#include <windows.h>
#define VK_USE_PLATFORM_WIN32_KHR
#include <vulkan/vulkan.h>
#include <cstdio>
#include "sl_helpers.h"

// Query by LUID before logical-device creation. The game owns this physical device.
extern "C" __declspec(dllexport) void KsaFg_Probe(VkInstance instance, VkPhysicalDevice device, const wchar_t* plugins)
{
    VkPhysicalDeviceIDProperties id{VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_ID_PROPERTIES};
    VkPhysicalDeviceProperties2 properties{VK_STRUCTURE_TYPE_PHYSICAL_DEVICE_PROPERTIES_2, &id};
    auto loader = GetModuleHandleW(L"vulkan-1.dll");
    auto getProc = reinterpret_cast<PFN_vkGetInstanceProcAddr>(GetProcAddress(loader, "vkGetInstanceProcAddr"));
    auto query = getProc ? reinterpret_cast<PFN_vkGetPhysicalDeviceProperties2>(getProc(instance, "vkGetPhysicalDeviceProperties2")) : nullptr;
    if (!query) {
        std::puts("[KsaDlss] FG: physical device properties unavailable.");
        return;
    }
    query(device, &properties);
    if (!id.deviceLUIDValid) {
        std::puts("[KsaDlss] FG: selected device has no valid Windows adapter LUID.");
        return;
    }

    const sl::Feature features[]{sl::kFeatureDLSS_G, sl::kFeatureReflex, sl::kFeaturePCL};
    sl::Preferences pref{};
    pref.projectId = "ca834516-b4e6-4409-b4d9-a90f6b39cdff";
    pref.engineVersion = "KSA";
    pref.renderAPI = sl::RenderAPI::eVulkan;
    pref.pathsToPlugins = &plugins;
    pref.numPathsToPlugins = 1;
    pref.featuresToLoad = features;
    pref.numFeaturesToLoad = 3;
    pref.flags = sl::PreferenceFlags::eUseManualHooking;
    const auto init = slInit(pref);
    std::printf("[KsaDlss] FG: %s, slInit=%s\n", properties.properties.deviceName, sl::getResultAsStr(init));
    if (init != sl::Result::eOk) return;

    sl::AdapterInfo adapter{};
    adapter.deviceLUID = id.deviceLUID;
    adapter.deviceLUIDSizeInBytes = VK_LUID_SIZE;
    for (auto feature : features) {
        const char* name = feature == sl::kFeatureDLSS_G ? "DLSS-G" : feature == sl::kFeatureReflex ? "Reflex" : "PCL";
        sl::FeatureRequirements req{};
        auto support = slIsFeatureSupported(feature, adapter);
        auto requirements = slGetFeatureRequirements(feature, req);
        std::printf("[KsaDlss] FG: %s support=%s requirements=%s\n", name, sl::getResultAsStr(support), sl::getResultAsStr(requirements));
        if (requirements != sl::Result::eOk) continue;
        std::printf("[KsaDlss] FG: %s queues graphics=%u compute=%u opticalFlow=%u\n", name,
            req.vkNumGraphicsQueuesRequired, req.vkNumComputeQueuesRequired, req.vkNumOpticalFlowQueuesRequired);
        for (unsigned i = 0; i < req.vkNumDeviceExtensions; ++i)
            std::printf("[KsaDlss] FG: %s requires %s\n", name, req.vkDeviceExtensions[i]);
    }
    std::printf("[KsaDlss] FG: probe shutdown=%s\n", sl::getResultAsStr(slShutdown()));
    std::fflush(stdout);
}

extern "C" __declspec(dllexport) int KsaFg_Start(const wchar_t* plugins)
{
    const sl::Feature features[]{sl::kFeatureDLSS_G, sl::kFeatureReflex, sl::kFeaturePCL};
    sl::Preferences pref{};
    pref.projectId = "ca834516-b4e6-4409-b4d9-a90f6b39cdff";
    pref.engineVersion = "KSA";
    pref.renderAPI = sl::RenderAPI::eVulkan;
    pref.pathsToPlugins = &plugins;
    pref.numPathsToPlugins = 1;
    pref.featuresToLoad = features;
    pref.numFeaturesToLoad = 3;
    pref.logMessageCallback = [](sl::LogType, const char* message) { std::fprintf(stderr, "[Streamline] %s\n", message); };
    pref.flags = sl::PreferenceFlags::eUseFrameBasedResourceTagging | sl::PreferenceFlags::eDisableCLStateTracking;
    return static_cast<int>(slInit(pref));
}

extern "C" __declspec(dllexport) int KsaFg_Stop()
{
    return static_cast<int>(slShutdown());
}

extern "C" __declspec(dllexport) int KsaFg_Report(int reportMode, unsigned int* outStatus)
{
    static int previousMode = -2;
    static unsigned frames{}, presented{}, statusBits{};
    if (reportMode != previousMode) {
        frames = presented = statusBits = 0;
        previousMode = reportMode;
    }
    sl::DLSSGState state{};
    const auto result = slDLSSGGetState(sl::ViewportHandle(0), state, nullptr);
    const unsigned status = (result == sl::Result::eOk) ? static_cast<unsigned>(state.status) : 0u;
    const unsigned framePresented = (result == sl::Result::eOk && state.numFramesActuallyPresented > 0)
        ? state.numFramesActuallyPresented : 1u;
    if (outStatus) *outStatus = status;
    ++frames;
    presented += framePresented;
    statusBits |= status;
    if (frames == 120) {
        char label[16];
        if (reportMode == 0) std::snprintf(label, sizeof(label), "off");
        else if (reportMode == -1) std::snprintf(label, sizeof(label), "dynamic");
        else std::snprintf(label, sizeof(label), "%dx", reportMode);
        std::printf("[KsaDlss] FG window mode=%s renders=%u presented=%u status=%u lastResult=%s\n",
            label, frames, presented, statusBits, sl::getResultAsStr(result));
        std::fflush(stdout);
        frames = presented = statusBits = 0;
    }
    return static_cast<int>(framePresented);
}
extern "C" __declspec(dllexport) VkResult KsaFg_CreateSurface(VkInstance instance, HWND window, VkSurfaceKHR* surface)
{
    VkWin32SurfaceCreateInfoKHR info{VK_STRUCTURE_TYPE_WIN32_SURFACE_CREATE_INFO_KHR};
    info.hwnd = window;
    info.hinstance = GetModuleHandleW(nullptr);
    auto create = reinterpret_cast<PFN_vkCreateWin32SurfaceKHR>(vkGetInstanceProcAddr(instance, "vkCreateWin32SurfaceKHR"));
    return create ? create(instance, &info, nullptr, surface) : VK_ERROR_EXTENSION_NOT_PRESENT;
}

namespace {
sl::FrameToken* frameToken{};
bool reflexConfigured{};
}

extern "C" __declspec(dllexport) int KsaFg_BeginFrame()
{
    frameToken = nullptr;
    if (!reflexConfigured) {
        sl::ReflexOptions options{};
        options.mode = sl::ReflexMode::eLowLatency;
        const auto result = slReflexSetOptions(options);
        if (result != sl::Result::eOk) return static_cast<int>(result);
        reflexConfigured = true;
    }
    auto result = slGetNewFrameToken(frameToken);
    if (result == sl::Result::eOk) result = slReflexSleep(*frameToken);
    if (result == sl::Result::eOk) result = slPCLSetMarker(sl::PCLMarker::eSimulationStart, *frameToken);
    if (result != sl::Result::eOk) frameToken = nullptr;
    return static_cast<int>(result);
}

extern "C" __declspec(dllexport) int KsaFg_Mark(sl::PCLMarker marker)
{
    if (!frameToken) return static_cast<int>(sl::Result::eErrorMissingInputParameter);
    return static_cast<int>(slPCLSetMarker(marker, *frameToken));
}

struct FrameImage {
    void* image;
    void* view;
    uint32_t format, width, height, layout, usage, flags, levels, layers;
};

extern "C" __declspec(dllexport) int KsaFg_Tag(VkCommandBuffer command, unsigned kind, const FrameImage* image)
{
    if (!frameToken || kind > 2) return static_cast<int>(sl::Result::eErrorMissingInputParameter);
    sl::Resource resource(sl::ResourceType::eTex2d, image->image, nullptr, image->view, image->layout);
    resource.nativeFormat = image->format;
    resource.width = image->width;
    resource.height = image->height;
    resource.usage = image->usage;
    resource.flags = image->flags;
    resource.mipLevels = image->levels;
    resource.arrayLayers = image->layers;
    constexpr sl::BufferType types[]{sl::kBufferTypeDepth, sl::kBufferTypeMotionVectors, sl::kBufferTypeHUDLessColor};
    sl::ResourceTag tag(&resource, types[kind], kind == 2 ? sl::ResourceLifecycle::eValidUntilPresent : sl::ResourceLifecycle::eOnlyValidNow);
    return static_cast<int>(slSetTagForFrame(*frameToken, sl::ViewportHandle(0), &tag, 1, command));
}

struct CameraFrame {
    sl::float4x4 projection, inverseProjection, clipToPrevious, previousToClip;
    sl::float3 position, right, up, forward;
    sl::float2 jitter, motionScale;
    float nearPlane, farPlane, fov, aspect;
    int reset;
};

extern "C" __declspec(dllexport) int KsaFg_Constants(const CameraFrame* frame)
{
    if (!frameToken) return static_cast<int>(sl::Result::eErrorMissingInputParameter);
    sl::Constants c{};
    c.cameraViewToClip = frame->projection;
    c.clipToCameraView = frame->inverseProjection;
    c.clipToPrevClip = frame->clipToPrevious;
    c.prevClipToClip = frame->previousToClip;
    c.cameraPos = frame->position;
    c.cameraRight = frame->right;
    c.cameraUp = frame->up;
    c.cameraFwd = frame->forward;
    c.cameraPinholeOffset = {0, 0};
    c.jitterOffset = frame->jitter;
    c.mvecScale = frame->motionScale;
    c.cameraNear = frame->nearPlane;
    c.cameraFar = frame->farPlane;
    c.cameraFOV = frame->fov;
    c.cameraAspectRatio = frame->aspect;
    c.depthInverted = c.cameraMotionIncluded = c.motionVectorsJittered = sl::eTrue;
    c.motionVectors3D = sl::eFalse;
    c.reset = frame->reset ? sl::eTrue : sl::eFalse;
    return static_cast<int>(slSetConstants(c, *frameToken, sl::ViewportHandle(0)));
}

extern "C" __declspec(dllexport) int KsaFg_Capabilities(int* maxFramesToGenerate, int* dynamicSupported)
{
    sl::DLSSGState state{};
    const auto result = slDLSSGGetState(sl::ViewportHandle(0), state, nullptr);
    if (result != sl::Result::eOk) return static_cast<int>(result);
    if (maxFramesToGenerate) *maxFramesToGenerate = static_cast<int>(state.numFramesToGenerateMax);
    if (dynamicSupported) *dynamicSupported = (state.bIsDynamicMFGSupported == sl::Boolean::eTrue) ? 1 : 0;
    return 0;
}

extern "C" __declspec(dllexport) int KsaFg_Configure(int mode, int numFrames, float dynamicTargetFps)
{
    sl::DLSSGState state{};
    const auto stateResult = slDLSSGGetState(sl::ViewportHandle(0), state, nullptr);
    const unsigned maxFrames = (stateResult == sl::Result::eOk && state.numFramesToGenerateMax >= 1)
        ? state.numFramesToGenerateMax : 1u;

    sl::DLSSGOptions options{};
    if (mode == 2) {
        options.mode = sl::DLSSGMode::eDynamic;
        options.numFramesToGenerate = maxFrames;
        options.dynamicTargetFrameRate = dynamicTargetFps > 0.0f ? dynamicTargetFps : 0.0f;
    } else if (mode == 1) {
        options.mode = sl::DLSSGMode::eOn;
        const unsigned clamped = numFrames < 1 ? 1u : (static_cast<unsigned>(numFrames) > maxFrames ? maxFrames : static_cast<unsigned>(numFrames));
        options.numFramesToGenerate = clamped;
    } else {
        options.mode = sl::DLSSGMode::eOff;
        options.numFramesToGenerate = 1;
    }
    return static_cast<int>(slDLSSGSetOptions(sl::ViewportHandle(0), options));
}
