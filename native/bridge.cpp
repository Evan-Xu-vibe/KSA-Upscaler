#include <cstdint>
#include <vulkan/vulkan.h>
#include <nvsdk_ngx_helpers_vk.h>
#include <nvsdk_ngx_helpers.h>

#define EXPORT extern "C" __declspec(dllexport)
namespace {
constexpr char project[] = "ca834516-b4e6-4409-b4d9-a90f6b39cdff";
NVSDK_NGX_Parameter* params{};
NVSDK_NGX_Handle* feature{};
VkDevice activeDevice{};
NVSDK_NGX_PerfQuality_Value quality = NVSDK_NGX_PerfQuality_Value_MaxQuality;
unsigned renderPreset = NVSDK_NGX_DLSS_Hint_Render_Preset_M;
}
EXPORT uint32_t KsaDlss_GetAbiVersion() noexcept { return 5; }
EXPORT void KsaDlss_SetPreset(int preset) {
    switch (preset) {
        case NVSDK_NGX_DLSS_Hint_Render_Preset_Default:
        case NVSDK_NGX_DLSS_Hint_Render_Preset_J:
        case NVSDK_NGX_DLSS_Hint_Render_Preset_K:
        case NVSDK_NGX_DLSS_Hint_Render_Preset_L:
        case NVSDK_NGX_DLSS_Hint_Render_Preset_M:
            renderPreset = static_cast<unsigned>(preset);
            break;
        default:
            renderPreset = NVSDK_NGX_DLSS_Hint_Render_Preset_Default;
            break;
    }
}

EXPORT NVSDK_NGX_Result KsaDlss_Extensions(VkInstance instance, VkPhysicalDevice gpu, const wchar_t* path,
    const wchar_t* cache, uint32_t* count, VkExtensionProperties** names) {
    NVSDK_NGX_FeatureCommonInfo common{};
    common.PathListInfo = {&path, 1};
    NVSDK_NGX_FeatureDiscoveryInfo info{};
    info.SDKVersion = NVSDK_NGX_Version_API;
    info.FeatureID = NVSDK_NGX_Feature_SuperSampling;
    info.Identifier.IdentifierType = NVSDK_NGX_Application_Identifier_Type_Project_Id;
    info.Identifier.v.ProjectDesc = {project, NVSDK_NGX_ENGINE_TYPE_CUSTOM, "KSA"};
    info.ApplicationDataPath = cache;
    info.FeatureInfo = &common;
    return gpu ? NVSDK_NGX_VULKAN_GetFeatureDeviceExtensionRequirements(instance, gpu, &info, count, names)
               : NVSDK_NGX_VULKAN_GetFeatureInstanceExtensionRequirements(&info, count, names);
}
EXPORT void KsaDlss_ResetFeature() {
    if (feature) NVSDK_NGX_VULKAN_ReleaseFeature(feature);
    feature = nullptr;
}
EXPORT void KsaDlss_Close() {
    KsaDlss_ResetFeature();
    if (params) NVSDK_NGX_VULKAN_DestroyParameters(params);
    if (activeDevice) NVSDK_NGX_VULKAN_Shutdown1(activeDevice);
    feature = nullptr; params = nullptr; activeDevice = nullptr;
}
EXPORT NVSDK_NGX_Result KsaDlss_Recommend(int mode, unsigned width, unsigned height, unsigned* rw, unsigned* rh) {
    if (!params) return NVSDK_NGX_Result_FAIL_InvalidParameter;
    if (mode != NVSDK_NGX_PerfQuality_Value_MaxPerf &&
        mode != NVSDK_NGX_PerfQuality_Value_Balanced &&
        mode != NVSDK_NGX_PerfQuality_Value_MaxQuality &&
        mode != NVSDK_NGX_PerfQuality_Value_UltraPerformance &&
        mode != NVSDK_NGX_PerfQuality_Value_DLAA) {
        return NVSDK_NGX_Result_FAIL_InvalidParameter;
    }
    unsigned maxW, maxH, minW, minH; float sharpness;
    return NGX_DLSS_GET_OPTIMAL_SETTINGS(params, width, height, static_cast<NVSDK_NGX_PerfQuality_Value>(mode),
        rw, rh, &maxW, &maxH, &minW, &minH, &sharpness);
}
EXPORT NVSDK_NGX_Result KsaDlss_Open(VkInstance instance, VkPhysicalDevice gpu, VkDevice device,
    const wchar_t* path, const wchar_t* cache, unsigned width, unsigned height, int mode, unsigned* rw, unsigned* rh) {
    if (activeDevice == device && params) {
        quality = static_cast<NVSDK_NGX_PerfQuality_Value>(mode);
        return KsaDlss_Recommend(mode, width, height, rw, rh);
    }
    if (activeDevice) KsaDlss_Close();
    NVSDK_NGX_FeatureCommonInfo common{};
    common.PathListInfo = {&path, 1};
    auto r = NVSDK_NGX_VULKAN_Init_with_ProjectID(project, NVSDK_NGX_ENGINE_TYPE_CUSTOM, "KSA", cache,
        instance, gpu, device, vkGetInstanceProcAddr, vkGetDeviceProcAddr, &common);
    if (NVSDK_NGX_FAILED(r)) return r;
    activeDevice = device;
    r = NVSDK_NGX_VULKAN_GetCapabilityParameters(&params);
    if (NVSDK_NGX_FAILED(r)) return r;
    int available{};
    r = params->Get(NVSDK_NGX_Parameter_SuperSampling_Available, &available);
    if (NVSDK_NGX_FAILED(r) || !available) return NVSDK_NGX_Result_FAIL_FeatureNotSupported;
    quality = static_cast<NVSDK_NGX_PerfQuality_Value>(mode);
    return KsaDlss_Recommend(mode, width, height, rw, rh);
}
struct Image { VkImage image; VkImageView view; VkFormat format; unsigned width, height; };
EXPORT NVSDK_NGX_Result KsaDlss_Evaluate(VkCommandBuffer cmd, const Image* images, int reset, float jx, float jy) {
    if (!feature) {
        NVSDK_NGX_DLSS_Create_Params create{};
        create.Feature = {images[0].width, images[0].height, images[3].width, images[3].height, quality};
        create.InFeatureCreateFlags = NVSDK_NGX_DLSS_Feature_Flags_IsHDR | NVSDK_NGX_DLSS_Feature_Flags_DepthInverted |
            NVSDK_NGX_DLSS_Feature_Flags_MVLowRes | NVSDK_NGX_DLSS_Feature_Flags_AutoExposure | NVSDK_NGX_DLSS_Feature_Flags_MVJittered;
        const char* hint = NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Quality;
        switch (quality) {
            case NVSDK_NGX_PerfQuality_Value_DLAA: hint = NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_DLAA; break;
            case NVSDK_NGX_PerfQuality_Value_MaxQuality: hint = NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Quality; break;
            case NVSDK_NGX_PerfQuality_Value_Balanced: hint = NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Balanced; break;
            case NVSDK_NGX_PerfQuality_Value_MaxPerf: hint = NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_Performance; break;
            case NVSDK_NGX_PerfQuality_Value_UltraPerformance: hint = NVSDK_NGX_Parameter_DLSS_Hint_Render_Preset_UltraPerformance; break;
            default: break;
        }
        params->Set(hint, renderPreset);
        auto r = NGX_VULKAN_CREATE_DLSS_EXT1(activeDevice, cmd, 1, 1, &feature, params, &create);
        if (NVSDK_NGX_FAILED(r)) return r;
        reset = 1;
    }
    NVSDK_NGX_Resource_VK resources[4];
    for (unsigned i = 0; i < 4; ++i) {
        const auto& s = images[i];
        VkImageSubresourceRange range{VkImageAspectFlags(i == 1 ? VK_IMAGE_ASPECT_DEPTH_BIT : VK_IMAGE_ASPECT_COLOR_BIT), 0, 1, 0, 1};
        resources[i] = NVSDK_NGX_Create_ImageView_Resource_VK(s.view, s.image, range, s.format, s.width, s.height, i == 3);
    }
    NVSDK_NGX_VK_DLSS_Eval_Params eval{};
    eval.Feature.pInColor = &resources[0]; eval.pInDepth = &resources[1];
    eval.pInMotionVectors = &resources[2]; eval.Feature.pInOutput = &resources[3];
    eval.InRenderSubrectDimensions = {images[0].width, images[0].height};
    eval.InMVScaleX = eval.InMVScaleY = eval.InPreExposure = eval.InExposureScale = 1.f;
    eval.InReset = reset; eval.InJitterOffsetX = jx; eval.InJitterOffsetY = jy;
    return NGX_VULKAN_EVALUATE_DLSS_EXT(cmd, feature, params, &eval);
}
