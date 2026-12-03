// SPDX-License-Identifier: GPL-3.0-or-later
#include "../LinuxOverlay.h"
#include <cmath>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <iostream>
#include <vector>

#define REQUIRE(expr)                                                                                                  \
    do                                                                                                                 \
    {                                                                                                                  \
        if (!(expr))                                                                                                   \
        {                                                                                                              \
            std::cerr << "FAILED at " << __FILE__ << ":" << __LINE__ << ": " << #expr << "\n";                        \
            std::exit(1);                                                                                              \
        }                                                                                                              \
    } while (false)

using namespace srvsurvey;
using namespace srvsurvey::linux_openxr;

namespace
{

struct MockRuntime
{
    XrResult enumerateExtensionsResult = XR_SUCCESS;
    std::vector<std::string> extensions = {XR_EXTX_OVERLAY_EXTENSION_NAME, XR_KHR_VULKAN_ENABLE2_EXTENSION_NAME};
    std::string runtimeName = "Monado(XRT) by Collabora et al";
    XrResult getSystemResult = XR_SUCCESS;
    uint32_t maxLayerCount = 16;
    std::vector<int64_t> swapchainFormats = {VK_FORMAT_B8G8R8A8_SRGB};
    std::deque<XrEventDataBuffer> events;

    XrVersion minVkVersion = XR_MAKE_VERSION(1, 0, 0);
    XrVersion maxVkVersion = XR_MAKE_VERSION(1, 3, 0);
    uint32_t loaderVkVersion = VK_API_VERSION_1_3;
    bool exposeEnumerateInstanceVersion = true;
    uint32_t requestedVkApiVersion = 0;

    bool sawOverlaySessionCreateInfo = false;
    uint32_t overlayPlacement = 0;
    bool sawVulkanRequirements = false;
    bool shouldRender = true;
    bool beganSession = false;
    bool endedSession = false;
    int endSessionAttempts = 0;
    bool destroyedSession = false;
    XrSessionState currentSessionState = XR_SESSION_STATE_IDLE;
    int endFrameCount = 0;
    uint32_t lastSubmittedLayerCount = 0;
    XrCompositionLayerQuad lastSubmittedQuad{};
    std::vector<XrCompositionLayerQuad> lastSubmittedQuads;
    XrSwapchainUsageFlags lastSwapchainUsageFlags = 0;
    VkImageLayout lastBarrierNewLayout = VK_IMAGE_LAYOUT_UNDEFINED;
    VkDeviceSize lastMapSize = 0;
    bool hostCoherentMemory = true;
    VkResult flushResult = VK_SUCCESS;
    VkResult waitForFencesResult = VK_SUCCESS;
    VkResult deviceWaitIdleResult = VK_SUCCESS;
    int flushCount = 0;
    int queueSubmitCount = 0;
    int failWaitAfterSubmits = 0;
    int createdSwapchains = 0;
    int destroyedSwapchains = 0;
    int destroyedSpaces = 0;
    int createdActionSets = 0;
    int destroyedActionSets = 0;
    int createdActionSpaces = 0;
    int attachActionSetsCalls = 0;
    int syncActionsCalls = 0;
    int destroyedBuffers = 0;
    int freedMemories = 0;
    int unmappedMemories = 0;
    int destroyedFences = 0;
    int destroyedCommandPools = 0;
    int destroyedDevices = 0;
    int destroyedVkInstances = 0;
    int destroyedXrInstances = 0;
    int acquireCount = 0;
    int waitCount = 0;
    int releaseCount = 0;
    int uploadedCopies = 0;
    bool failBufferAlloc = false;
    XrResult createSwapchainResult = XR_SUCCESS;
    XrResult waitSwapchainResult = XR_SUCCESS;
    std::vector<uint8_t> stagingMemory;
    XrPosef headPose{{0, 0, 0, 1}, {1.0f, 1.5f, -0.5f}};
    bool headPoseValid = true;
    XrTime nextPredictedDisplayTime = 1000;

    bool exposeActionFunctions = true;
    bool exposeLocateViews = true;
    float stereoHalfIpd = 0.032f;
    std::string rejectProfile;
    std::vector<std::string> suggestedProfiles;
    std::map<std::string, std::vector<std::string>> suggestedBindingPaths;
    std::map<XrActionSet, uint32_t> actionSetPriorities;
    std::vector<XrActionSet> lastSyncedSets;
    std::map<XrPath, std::string> pathNames;
    XrPath nextPath = 1;
    XrResult syncActionsResult = XR_SUCCESS;
    XrResult getBooleanStateResult = XR_SUCCESS;
    struct MockHandState
    {
        bool poseActive = false;
        bool poseValid = true;
        XrPosef pose{{0, 0, 0, 1}, {0, 0, 0}};
        bool selectActive = true;
        bool select = false;
        bool secondary = false;
        bool middle = false;
        std::array<bool, 6> shortcutButtons{};
        std::array<bool, 6> shortcutButtonsActive{true, true, true, true, true, true};
        float scrollX = 0;
        float scrollY = 0;
    };
    std::array<MockHandState, 2> hands{};
    XrResult endFrameResult = XR_SUCCESS;
    std::function<void()> onSyncActions;
    std::function<void()> onLocateSpace;
    std::function<void()> onEndFrame;
};

MockRuntime *gMock = nullptr;

XrResult MockEnumerateExtensions(const char *, uint32_t cap, uint32_t *out, XrExtensionProperties *props)
{
    if (XR_FAILED(gMock->enumerateExtensionsResult))
        return gMock->enumerateExtensionsResult;
    *out = static_cast<uint32_t>(gMock->extensions.size());
    if (cap == 0)
        return XR_SUCCESS;
    for (size_t i = 0; i < gMock->extensions.size() && i < cap; ++i)
    {
        props[i].type = XR_TYPE_EXTENSION_PROPERTIES;
        std::snprintf(props[i].extensionName, sizeof(props[i].extensionName), "%s", gMock->extensions[i].c_str());
        props[i].extensionVersion = 1;
    }
    return XR_SUCCESS;
}

XrResult MockCreateInstance(const XrInstanceCreateInfo *, XrInstance *out)
{
    *out = reinterpret_cast<XrInstance>(0x1001);
    return XR_SUCCESS;
}

XrResult MockDestroyInstance(XrInstance)
{
    ++gMock->destroyedXrInstances;
    return XR_SUCCESS;
}

XrResult MockGetInstanceProperties(XrInstance, XrInstanceProperties *props)
{
    std::snprintf(props->runtimeName, sizeof(props->runtimeName), "%s", gMock->runtimeName.c_str());
    return XR_SUCCESS;
}

XrResult MockGetSystem(XrInstance, const XrSystemGetInfo *, XrSystemId *out)
{
    if (gMock->getSystemResult != XR_SUCCESS)
        return gMock->getSystemResult;
    *out = 1;
    return XR_SUCCESS;
}

XrResult MockGetSystemProperties(XrInstance, XrSystemId, XrSystemProperties *props)
{
    props->graphicsProperties.maxLayerCount = gMock->maxLayerCount;
    return XR_SUCCESS;
}

XrResult MockEnumerateBlendModes(XrInstance, XrSystemId, XrViewConfigurationType, uint32_t cap, uint32_t *out,
                                 XrEnvironmentBlendMode *modes)
{
    *out = 1;
    if (cap > 0)
        modes[0] = XR_ENVIRONMENT_BLEND_MODE_OPAQUE;
    return XR_SUCCESS;
}

XrResult MockGetVulkanRequirements2(XrInstance, XrSystemId, XrGraphicsRequirementsVulkan2KHR *reqs)
{
    gMock->sawVulkanRequirements = true;
    reqs->minApiVersionSupported = gMock->minVkVersion;
    reqs->maxApiVersionSupported = gMock->maxVkVersion;
    return XR_SUCCESS;
}

XrResult MockCreateVulkanInstance(XrInstance, const XrVulkanInstanceCreateInfoKHR *info, VkInstance *out,
                                  VkResult *vkRes)
{
    if (info && info->vulkanCreateInfo && info->vulkanCreateInfo->pApplicationInfo)
        gMock->requestedVkApiVersion = info->vulkanCreateInfo->pApplicationInfo->apiVersion;
    *out = reinterpret_cast<VkInstance>(0x2001);
    *vkRes = VK_SUCCESS;
    return XR_SUCCESS;
}

XrResult MockGetVulkanDevice2(XrInstance, const XrVulkanGraphicsDeviceGetInfoKHR *, VkPhysicalDevice *out)
{
    *out = reinterpret_cast<VkPhysicalDevice>(0x2002);
    return XR_SUCCESS;
}

XrResult MockCreateVulkanDevice(XrInstance, const XrVulkanDeviceCreateInfoKHR *, VkDevice *out, VkResult *vkRes)
{
    *out = reinterpret_cast<VkDevice>(0x2003);
    *vkRes = VK_SUCCESS;
    return XR_SUCCESS;
}

XrResult MockGetVulkanRequirements1(XrInstance, XrSystemId, XrGraphicsRequirementsVulkanKHR *reqs)
{
    gMock->sawVulkanRequirements = true;
    reqs->minApiVersionSupported = gMock->minVkVersion;
    reqs->maxApiVersionSupported = gMock->maxVkVersion;
    return XR_SUCCESS;
}

XrResult MockGetVulkanInstanceExtensions(XrInstance, XrSystemId, uint32_t cap, uint32_t *out, char *buf)
{
    const char *exts = "VK_KHR_external_memory_capabilities";
    *out = static_cast<uint32_t>(std::strlen(exts) + 1);
    if (cap >= *out)
        std::memcpy(buf, exts, *out);
    return XR_SUCCESS;
}

XrResult MockGetVulkanDeviceExtensions(XrInstance, XrSystemId, uint32_t cap, uint32_t *out, char *buf)
{
    const char *exts = "VK_KHR_external_memory";
    *out = static_cast<uint32_t>(std::strlen(exts) + 1);
    if (cap >= *out)
        std::memcpy(buf, exts, *out);
    return XR_SUCCESS;
}

XrResult MockGetVulkanDevice1(XrInstance, XrSystemId, VkInstance, VkPhysicalDevice *out)
{
    *out = reinterpret_cast<VkPhysicalDevice>(0x2002);
    return XR_SUCCESS;
}

XrResult MockCreateSession(XrInstance, const XrSessionCreateInfo *info, XrSession *out)
{
    const auto *node = reinterpret_cast<const XrBaseInStructure *>(info->next);
    while (node)
    {
        if (node->type == XR_TYPE_SESSION_CREATE_INFO_OVERLAY_EXTX)
        {
            const auto *overlay = reinterpret_cast<const XrSessionCreateInfoOverlayEXTX *>(node);
            gMock->sawOverlaySessionCreateInfo = true;
            gMock->overlayPlacement = overlay->sessionLayersPlacement;
        }
        node = node->next;
    }
    *out = reinterpret_cast<XrSession>(0x1002);
    return XR_SUCCESS;
}

XrResult MockDestroySession(XrSession)
{
    gMock->destroyedSession = true;
    return XR_SUCCESS;
}

XrResult MockBeginSession(XrSession, const XrSessionBeginInfo *)
{
    gMock->beganSession = true;
    return XR_SUCCESS;
}

XrResult MockEndSession(XrSession)
{
    ++gMock->endSessionAttempts;
    if (gMock->currentSessionState != XR_SESSION_STATE_STOPPING)
        return XR_ERROR_SESSION_NOT_STOPPING;
    gMock->endedSession = true;
    return XR_SUCCESS;
}

XrResult MockPollEvent(XrInstance, XrEventDataBuffer *out)
{
    if (gMock->events.empty())
        return XR_EVENT_UNAVAILABLE;
    *out = gMock->events.front();
    gMock->events.pop_front();
    if (out->type == XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED)
        gMock->currentSessionState = reinterpret_cast<const XrEventDataSessionStateChanged *>(out)->state;
    return XR_SUCCESS;
}

XrResult MockCreateReferenceSpace(XrSession, const XrReferenceSpaceCreateInfo *info, XrSpace *out)
{
    *out = reinterpret_cast<XrSpace>(info->referenceSpaceType == XR_REFERENCE_SPACE_TYPE_LOCAL ? 0x1003 : 0x1004);
    return XR_SUCCESS;
}

XrResult MockDestroySpace(XrSpace)
{
    ++gMock->destroyedSpaces;
    return XR_SUCCESS;
}

XrResult MockLocateViews(XrSession, const XrViewLocateInfo *info, XrViewState *state, uint32_t capacity,
                         uint32_t *count, XrView *views)
{
    if (!info || !state || !count)
        return XR_ERROR_VALIDATION_FAILURE;
    *count = 2;
    state->viewStateFlags = gMock->headPoseValid
                                ? (XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT)
                                : 0;
    if (capacity < 2 || !views || !gMock->headPoseValid)
        return XR_SUCCESS;
    Pose head{{gMock->headPose.orientation.x, gMock->headPose.orientation.y, gMock->headPose.orientation.z,
               gMock->headPose.orientation.w},
              {gMock->headPose.position.x, gMock->headPose.position.y, gMock->headPose.position.z}};
    StereoEyes eyes = MakeStereoEyes(head, gMock->stereoHalfIpd);
    views[0].pose = {gMock->headPose.orientation, {eyes.left.x, eyes.left.y, eyes.left.z}};
    views[1].pose = {gMock->headPose.orientation, {eyes.right.x, eyes.right.y, eyes.right.z}};
    return XR_SUCCESS;
}

XrResult MockLocateSpace(XrSpace space, XrSpace, XrTime, XrSpaceLocation *loc)
{
    if (space == reinterpret_cast<XrSpace>(0x1010) || space == reinterpret_cast<XrSpace>(0x1011))
    {
        size_t hand = space == reinterpret_cast<XrSpace>(0x1010) ? 0 : 1;
        if (!gMock->hands[hand].poseValid)
        {
            loc->locationFlags = 0;
            return XR_SUCCESS;
        }
        loc->locationFlags = XR_SPACE_LOCATION_POSITION_VALID_BIT | XR_SPACE_LOCATION_ORIENTATION_VALID_BIT;
        loc->pose = gMock->hands[hand].pose;
        return XR_SUCCESS;
    }
    if (gMock->onLocateSpace)
        gMock->onLocateSpace();
    if (!gMock->headPoseValid)
    {
        loc->locationFlags = 0;
        return XR_SUCCESS;
    }
    loc->locationFlags = XR_SPACE_LOCATION_POSITION_VALID_BIT | XR_SPACE_LOCATION_ORIENTATION_VALID_BIT;
    loc->pose = gMock->headPose;
    return XR_SUCCESS;
}

XrResult MockCreateActionSet(XrInstance, const XrActionSetCreateInfo *info, XrActionSet *out)
{
    ++gMock->createdActionSets;
    uintptr_t handle = std::strcmp(info->actionSetName, "srvsurvey_overlay_shortcuts") == 0 ? 0x5002 : 0x5001;
    *out = reinterpret_cast<XrActionSet>(handle);
    gMock->actionSetPriorities[*out] = info->priority;
    return XR_SUCCESS;
}

XrResult MockDestroyActionSet(XrActionSet)
{
    ++gMock->destroyedActionSets;
    return XR_SUCCESS;
}

XrResult MockCreateAction(XrActionSet, const XrActionCreateInfo *info, XrAction *out)
{
    if (std::strcmp(info->actionName, "aim") == 0)
        *out = reinterpret_cast<XrAction>(0x5101);
    else if (std::strcmp(info->actionName, "select") == 0)
        *out = reinterpret_cast<XrAction>(0x5102);
    else if (std::strcmp(info->actionName, "secondary") == 0)
        *out = reinterpret_cast<XrAction>(0x5103);
    else if (std::strcmp(info->actionName, "middle") == 0)
        *out = reinterpret_cast<XrAction>(0x5104);
    else if (std::strcmp(info->actionName, "scroll") == 0)
        *out = reinterpret_cast<XrAction>(0x5105);
    else if (std::strcmp(info->actionName, "vr_face_primary") == 0)
        *out = reinterpret_cast<XrAction>(0x5200);
    else if (std::strcmp(info->actionName, "vr_face_secondary") == 0)
        *out = reinterpret_cast<XrAction>(0x5201);
    else if (std::strcmp(info->actionName, "vr_menu") == 0)
        *out = reinterpret_cast<XrAction>(0x5202);
    else if (std::strcmp(info->actionName, "vr_stick") == 0)
        *out = reinterpret_cast<XrAction>(0x5203);
    else if (std::strcmp(info->actionName, "vr_grip") == 0)
        *out = reinterpret_cast<XrAction>(0x5204);
    else if (std::strcmp(info->actionName, "vr_trigger") == 0)
        *out = reinterpret_cast<XrAction>(0x5205);
    else
        *out = reinterpret_cast<XrAction>(0x5199);
    return XR_SUCCESS;
}

XrResult MockStringToPath(XrInstance, const char *pathString, XrPath *out)
{
    for (const auto &[path, name] : gMock->pathNames)
    {
        if (name == pathString)
        {
            *out = path;
            return XR_SUCCESS;
        }
    }
    XrPath id = gMock->nextPath++;
    gMock->pathNames[id] = pathString;
    *out = id;
    return XR_SUCCESS;
}

XrResult MockSuggestInteractionProfileBindings(XrInstance, const XrInteractionProfileSuggestedBinding *suggested)
{
    auto it = gMock->pathNames.find(suggested->interactionProfile);
    std::string profile = it != gMock->pathNames.end() ? it->second : "";
    if (!gMock->rejectProfile.empty() && profile == gMock->rejectProfile)
        return XR_ERROR_PATH_UNSUPPORTED;
    gMock->suggestedProfiles.push_back(profile);
    auto &paths = gMock->suggestedBindingPaths[profile];
    paths.clear();
    for (uint32_t i = 0; i < suggested->countSuggestedBindings; ++i)
    {
        auto pathIt = gMock->pathNames.find(suggested->suggestedBindings[i].binding);
        if (pathIt != gMock->pathNames.end())
            paths.push_back(pathIt->second);
    }
    return XR_SUCCESS;
}

XrResult MockAttachSessionActionSets(XrSession, const XrSessionActionSetsAttachInfo *)
{
    ++gMock->attachActionSetsCalls;
    return XR_SUCCESS;
}

XrResult MockCreateActionSpace(XrSession, const XrActionSpaceCreateInfo *info, XrSpace *out)
{
    ++gMock->createdActionSpaces;
    auto it = gMock->pathNames.find(info->subactionPath);
    bool isLeft = it != gMock->pathNames.end() && it->second == "/user/hand/left";
    *out = reinterpret_cast<XrSpace>(isLeft ? 0x1010 : 0x1011);
    return XR_SUCCESS;
}

XrResult MockSyncActions(XrSession, const XrActionsSyncInfo *syncInfo)
{
    ++gMock->syncActionsCalls;
    gMock->lastSyncedSets.clear();
    if (syncInfo && syncInfo->activeActionSets)
    {
        for (uint32_t i = 0; i < syncInfo->countActiveActionSets; ++i)
            gMock->lastSyncedSets.push_back(syncInfo->activeActionSets[i].actionSet);
    }
    if (gMock->onSyncActions)
        gMock->onSyncActions();
    return gMock->syncActionsResult;
}

size_t ResolveHandIndex(XrPath subactionPath)
{
    auto it = gMock->pathNames.find(subactionPath);
    return (it != gMock->pathNames.end() && it->second == "/user/hand/left") ? 0 : 1;
}

XrResult MockGetActionStatePose(XrSession, const XrActionStateGetInfo *info, XrActionStatePose *state)
{
    size_t hand = ResolveHandIndex(info->subactionPath);
    state->isActive = gMock->hands[hand].poseActive ? XR_TRUE : XR_FALSE;
    return XR_SUCCESS;
}

XrResult MockGetActionStateBoolean(XrSession, const XrActionStateGetInfo *info, XrActionStateBoolean *state)
{
    if (gMock->getBooleanStateResult != XR_SUCCESS)
        return gMock->getBooleanStateResult;
    size_t hand = ResolveHandIndex(info->subactionPath);
    uintptr_t actionValue = reinterpret_cast<uintptr_t>(info->action);
    if (actionValue >= 0x5200 && actionValue <= 0x5205)
    {
        size_t idx = actionValue - 0x5200;
        state->isActive = gMock->hands[hand].shortcutButtonsActive[idx] ? XR_TRUE : XR_FALSE;
        state->currentState =
            (state->isActive == XR_TRUE && gMock->hands[hand].shortcutButtons[idx]) ? XR_TRUE : XR_FALSE;
    }
    else if (info->action == reinterpret_cast<XrAction>(0x5102))
    {
        state->isActive = gMock->hands[hand].selectActive ? XR_TRUE : XR_FALSE;
        state->currentState = gMock->hands[hand].select ? XR_TRUE : XR_FALSE;
    }
    else if (info->action == reinterpret_cast<XrAction>(0x5103))
    {
        state->isActive = XR_TRUE;
        state->currentState = gMock->hands[hand].secondary ? XR_TRUE : XR_FALSE;
    }
    else if (info->action == reinterpret_cast<XrAction>(0x5104))
    {
        state->isActive = XR_TRUE;
        state->currentState = gMock->hands[hand].middle ? XR_TRUE : XR_FALSE;
    }
    else
    {
        state->isActive = XR_FALSE;
        state->currentState = XR_FALSE;
    }
    return XR_SUCCESS;
}

XrResult MockGetActionStateVector2f(XrSession, const XrActionStateGetInfo *info, XrActionStateVector2f *state)
{
    size_t hand = ResolveHandIndex(info->subactionPath);
    state->isActive = XR_TRUE;
    state->currentState = {gMock->hands[hand].scrollX, gMock->hands[hand].scrollY};
    return XR_SUCCESS;
}

XrResult MockEnumerateSwapchainFormats(XrSession, uint32_t cap, uint32_t *out, int64_t *formats)
{
    *out = static_cast<uint32_t>(gMock->swapchainFormats.size());
    if (cap == 0)
        return XR_SUCCESS;
    for (size_t i = 0; i < gMock->swapchainFormats.size() && i < cap; ++i)
        formats[i] = gMock->swapchainFormats[i];
    return XR_SUCCESS;
}

XrResult MockCreateSwapchain(XrSession, const XrSwapchainCreateInfo *info, XrSwapchain *out)
{
    if (gMock->createSwapchainResult != XR_SUCCESS)
        return gMock->createSwapchainResult;
    if (info)
        gMock->lastSwapchainUsageFlags = info->usageFlags;
    ++gMock->createdSwapchains;
    *out = reinterpret_cast<XrSwapchain>(0x3000 + gMock->createdSwapchains);
    return XR_SUCCESS;
}

XrResult MockDestroySwapchain(XrSwapchain)
{
    ++gMock->destroyedSwapchains;
    return XR_SUCCESS;
}

XrResult MockEnumerateSwapchainImages(XrSwapchain, uint32_t cap, uint32_t *out, XrSwapchainImageBaseHeader *images)
{
    *out = 1;
    if (cap > 0)
    {
        auto *vkImg = reinterpret_cast<XrSwapchainImageVulkanKHR *>(images);
        vkImg[0].type = XR_TYPE_SWAPCHAIN_IMAGE_VULKAN_KHR;
        vkImg[0].image = reinterpret_cast<VkImage>(0x4001);
    }
    return XR_SUCCESS;
}

XrResult MockAcquireSwapchainImage(XrSwapchain, const XrSwapchainImageAcquireInfo *, uint32_t *index)
{
    ++gMock->acquireCount;
    *index = 0;
    return XR_SUCCESS;
}

XrResult MockWaitSwapchainImage(XrSwapchain, const XrSwapchainImageWaitInfo *)
{
    ++gMock->waitCount;
    return gMock->waitSwapchainResult;
}

XrResult MockReleaseSwapchainImage(XrSwapchain, const XrSwapchainImageReleaseInfo *)
{
    ++gMock->releaseCount;
    return XR_SUCCESS;
}

XrResult MockWaitFrame(XrSession, const XrFrameWaitInfo *, XrFrameState *state)
{
    state->predictedDisplayTime = gMock->nextPredictedDisplayTime;
    state->predictedDisplayPeriod = 11111111;
    state->shouldRender = gMock->shouldRender ? XR_TRUE : XR_FALSE;
    return XR_SUCCESS;
}

XrResult MockBeginFrame(XrSession, const XrFrameBeginInfo *)
{
    return XR_SUCCESS;
}

XrResult MockEndFrame(XrSession, const XrFrameEndInfo *info)
{
    ++gMock->endFrameCount;
    if (gMock->onEndFrame)
        gMock->onEndFrame();
    if (gMock->endFrameResult != XR_SUCCESS)
        return gMock->endFrameResult;
    gMock->lastSubmittedLayerCount = info->layerCount;
    gMock->lastSubmittedQuads.clear();
    for (uint32_t i = 0; i < info->layerCount; ++i)
    {
        if (info->layers[i]->type == XR_TYPE_COMPOSITION_LAYER_QUAD)
        {
            const auto &quad = *reinterpret_cast<const XrCompositionLayerQuad *>(info->layers[i]);
            if (i == 0)
                gMock->lastSubmittedQuad = quad;
            gMock->lastSubmittedQuads.push_back(quad);
        }
    }
    return XR_SUCCESS;
}

XrResult MockXrGetInstanceProcAddr(XrInstance, const char *name, PFN_xrVoidFunction *fn)
{
    auto match = [&](const char *expected, auto ptr) -> bool {
        if (std::strcmp(name, expected) == 0)
        {
            *fn = reinterpret_cast<PFN_xrVoidFunction>(ptr);
            return true;
        }
        return false;
    };
    if (match("xrEnumerateInstanceExtensionProperties", MockEnumerateExtensions) ||
        match("xrCreateInstance", MockCreateInstance) || match("xrDestroyInstance", MockDestroyInstance) ||
        match("xrGetInstanceProperties", MockGetInstanceProperties) || match("xrGetSystem", MockGetSystem) ||
        match("xrGetSystemProperties", MockGetSystemProperties) ||
        match("xrEnumerateEnvironmentBlendModes", MockEnumerateBlendModes) ||
        match("xrCreateSession", MockCreateSession) || match("xrDestroySession", MockDestroySession) ||
        match("xrBeginSession", MockBeginSession) || match("xrEndSession", MockEndSession) ||
        match("xrPollEvent", MockPollEvent) || match("xrCreateReferenceSpace", MockCreateReferenceSpace) ||
        match("xrDestroySpace", MockDestroySpace) || match("xrLocateSpace", MockLocateSpace) ||
        match("xrEnumerateSwapchainFormats", MockEnumerateSwapchainFormats) ||
        match("xrCreateSwapchain", MockCreateSwapchain) || match("xrDestroySwapchain", MockDestroySwapchain) ||
        match("xrEnumerateSwapchainImages", MockEnumerateSwapchainImages) ||
        match("xrAcquireSwapchainImage", MockAcquireSwapchainImage) ||
        match("xrWaitSwapchainImage", MockWaitSwapchainImage) ||
        match("xrReleaseSwapchainImage", MockReleaseSwapchainImage) || match("xrWaitFrame", MockWaitFrame) ||
        match("xrBeginFrame", MockBeginFrame) || match("xrEndFrame", MockEndFrame) ||
        match("xrGetVulkanGraphicsRequirements2KHR", MockGetVulkanRequirements2) ||
        match("xrCreateVulkanInstanceKHR", MockCreateVulkanInstance) ||
        match("xrGetVulkanGraphicsDevice2KHR", MockGetVulkanDevice2) ||
        match("xrCreateVulkanDeviceKHR", MockCreateVulkanDevice) ||
        match("xrGetVulkanGraphicsRequirementsKHR", MockGetVulkanRequirements1) ||
        match("xrGetVulkanInstanceExtensionsKHR", MockGetVulkanInstanceExtensions) ||
        match("xrGetVulkanDeviceExtensionsKHR", MockGetVulkanDeviceExtensions) ||
        match("xrGetVulkanGraphicsDeviceKHR", MockGetVulkanDevice1))
        return XR_SUCCESS;
    if (gMock->exposeLocateViews && match("xrLocateViews", MockLocateViews))
        return XR_SUCCESS;
    if (gMock->exposeActionFunctions &&
        (match("xrCreateActionSet", MockCreateActionSet) || match("xrDestroyActionSet", MockDestroyActionSet) ||
         match("xrCreateAction", MockCreateAction) || match("xrStringToPath", MockStringToPath) ||
         match("xrSuggestInteractionProfileBindings", MockSuggestInteractionProfileBindings) ||
         match("xrAttachSessionActionSets", MockAttachSessionActionSets) ||
         match("xrCreateActionSpace", MockCreateActionSpace) || match("xrSyncActions", MockSyncActions) ||
         match("xrGetActionStateBoolean", MockGetActionStateBoolean) ||
         match("xrGetActionStateVector2f", MockGetActionStateVector2f) ||
         match("xrGetActionStatePose", MockGetActionStatePose)))
        return XR_SUCCESS;
    *fn = nullptr;
    return XR_ERROR_FUNCTION_UNSUPPORTED;
}

VkResult MockVkEnumerateInstanceVersion(uint32_t *pApiVersion)
{
    *pApiVersion = gMock->loaderVkVersion;
    return VK_SUCCESS;
}
VkResult MockVkCreateInstance(const VkInstanceCreateInfo *info, const VkAllocationCallbacks *, VkInstance *out)
{
    if (info && info->pApplicationInfo)
        gMock->requestedVkApiVersion = info->pApplicationInfo->apiVersion;
    *out = reinterpret_cast<VkInstance>(0x2001);
    return VK_SUCCESS;
}
void MockVkDestroyInstance(VkInstance, const VkAllocationCallbacks *) { ++gMock->destroyedVkInstances; }
void MockVkGetQueueFamilyProperties(VkPhysicalDevice, uint32_t *count, VkQueueFamilyProperties *props)
{
    *count = 1;
    if (props)
    {
        props[0].queueCount = 1;
        props[0].queueFlags = VK_QUEUE_GRAPHICS_BIT | VK_QUEUE_TRANSFER_BIT;
    }
}
void MockVkGetMemoryProperties(VkPhysicalDevice, VkPhysicalDeviceMemoryProperties *props)
{
    props->memoryTypeCount = 1;
    props->memoryTypes[0].propertyFlags =
        VK_MEMORY_PROPERTY_HOST_VISIBLE_BIT | (gMock->hostCoherentMemory ? VK_MEMORY_PROPERTY_HOST_COHERENT_BIT : 0);
}
VkResult MockVkCreateDevice(VkPhysicalDevice, const VkDeviceCreateInfo *, const VkAllocationCallbacks *, VkDevice *out)
{
    *out = reinterpret_cast<VkDevice>(0x2003);
    return VK_SUCCESS;
}
void MockVkDestroyDevice(VkDevice, const VkAllocationCallbacks *) { ++gMock->destroyedDevices; }
VkResult MockVkDeviceWaitIdle(VkDevice) { return gMock->deviceWaitIdleResult; }
void MockVkGetDeviceQueue(VkDevice, uint32_t, uint32_t, VkQueue *out) { *out = reinterpret_cast<VkQueue>(0x2004); }
VkResult MockVkCreateCommandPool(VkDevice, const VkCommandPoolCreateInfo *, const VkAllocationCallbacks *,
                                 VkCommandPool *out)
{
    *out = reinterpret_cast<VkCommandPool>(0x2005);
    return VK_SUCCESS;
}
void MockVkDestroyCommandPool(VkDevice, VkCommandPool, const VkAllocationCallbacks *)
{
    ++gMock->destroyedCommandPools;
}
VkResult MockVkAllocateCommandBuffers(VkDevice, const VkCommandBufferAllocateInfo *, VkCommandBuffer *out)
{
    *out = reinterpret_cast<VkCommandBuffer>(0x2006);
    return VK_SUCCESS;
}
VkResult MockVkResetCommandBuffer(VkCommandBuffer, VkCommandBufferResetFlags) { return VK_SUCCESS; }
VkResult MockVkBeginCommandBuffer(VkCommandBuffer, const VkCommandBufferBeginInfo *) { return VK_SUCCESS; }
VkResult MockVkEndCommandBuffer(VkCommandBuffer) { return VK_SUCCESS; }
void MockVkCmdPipelineBarrier(VkCommandBuffer, VkPipelineStageFlags, VkPipelineStageFlags, VkDependencyFlags, uint32_t,
                              const VkMemoryBarrier *, uint32_t, const VkBufferMemoryBarrier *, uint32_t imageCount,
                              const VkImageMemoryBarrier *imageBarriers)
{
    if (imageCount > 0 && imageBarriers)
        gMock->lastBarrierNewLayout = imageBarriers[imageCount - 1].newLayout;
}
void MockVkCmdCopyBufferToImage(VkCommandBuffer, VkBuffer, VkImage, VkImageLayout, uint32_t, const VkBufferImageCopy *)
{
    ++gMock->uploadedCopies;
}
VkResult MockVkCreateFence(VkDevice, const VkFenceCreateInfo *, const VkAllocationCallbacks *, VkFence *out)
{
    *out = reinterpret_cast<VkFence>(0x2007);
    return VK_SUCCESS;
}
void MockVkDestroyFence(VkDevice, VkFence, const VkAllocationCallbacks *) { ++gMock->destroyedFences; }
VkResult MockVkResetFences(VkDevice, uint32_t, const VkFence *) { return VK_SUCCESS; }
VkResult MockVkWaitForFences(VkDevice, uint32_t, const VkFence *, VkBool32, uint64_t)
{
    if (gMock->failWaitAfterSubmits > 0 && gMock->queueSubmitCount >= gMock->failWaitAfterSubmits)
        return gMock->waitForFencesResult;
    if (gMock->failWaitAfterSubmits > 0)
        return VK_SUCCESS;
    return gMock->waitForFencesResult;
}
VkResult MockVkQueueSubmit(VkQueue, uint32_t, const VkSubmitInfo *, VkFence)
{
    ++gMock->queueSubmitCount;
    return VK_SUCCESS;
}
VkResult MockVkCreateBuffer(VkDevice, const VkBufferCreateInfo *info, const VkAllocationCallbacks *, VkBuffer *out)
{
    if (gMock->failBufferAlloc)
        return VK_ERROR_OUT_OF_HOST_MEMORY;
    gMock->stagingMemory.resize(static_cast<size_t>(info->size));
    *out = reinterpret_cast<VkBuffer>(0x2008);
    return VK_SUCCESS;
}
void MockVkDestroyBuffer(VkDevice, VkBuffer, const VkAllocationCallbacks *) { ++gMock->destroyedBuffers; }
void MockVkGetBufferMemoryRequirements(VkDevice, VkBuffer, VkMemoryRequirements *reqs)
{
    reqs->size = std::max<VkDeviceSize>(256, gMock->stagingMemory.size());
    reqs->alignment = 256;
    reqs->memoryTypeBits = 1;
}
VkResult MockVkAllocateMemory(VkDevice, const VkMemoryAllocateInfo *, const VkAllocationCallbacks *,
                              VkDeviceMemory *out)
{
    *out = reinterpret_cast<VkDeviceMemory>(0x2009);
    return VK_SUCCESS;
}
void MockVkFreeMemory(VkDevice, VkDeviceMemory, const VkAllocationCallbacks *) { ++gMock->freedMemories; }
VkResult MockVkBindBufferMemory(VkDevice, VkBuffer, VkDeviceMemory, VkDeviceSize) { return VK_SUCCESS; }
VkResult MockVkMapMemory(VkDevice, VkDeviceMemory, VkDeviceSize, VkDeviceSize size, VkMemoryMapFlags, void **ppData)
{
    gMock->lastMapSize = size;
    *ppData = gMock->stagingMemory.data();
    return VK_SUCCESS;
}
void MockVkUnmapMemory(VkDevice, VkDeviceMemory) { ++gMock->unmappedMemories; }
VkResult MockVkFlushMappedMemoryRanges(VkDevice, uint32_t, const VkMappedMemoryRange *)
{
    ++gMock->flushCount;
    return gMock->flushResult;
}

PFN_vkVoidFunction MockVkGetDeviceProcAddr(VkDevice, const char *name)
{
    auto match = [&](const char *expected, auto ptr) -> PFN_vkVoidFunction {
        return std::strcmp(name, expected) == 0 ? reinterpret_cast<PFN_vkVoidFunction>(ptr) : nullptr;
    };
    if (auto p = match("vkDestroyDevice", MockVkDestroyDevice)) return p;
    if (auto p = match("vkDeviceWaitIdle", MockVkDeviceWaitIdle)) return p;
    if (auto p = match("vkGetDeviceQueue", MockVkGetDeviceQueue)) return p;
    if (auto p = match("vkCreateCommandPool", MockVkCreateCommandPool)) return p;
    if (auto p = match("vkDestroyCommandPool", MockVkDestroyCommandPool)) return p;
    if (auto p = match("vkAllocateCommandBuffers", MockVkAllocateCommandBuffers)) return p;
    if (auto p = match("vkResetCommandBuffer", MockVkResetCommandBuffer)) return p;
    if (auto p = match("vkBeginCommandBuffer", MockVkBeginCommandBuffer)) return p;
    if (auto p = match("vkEndCommandBuffer", MockVkEndCommandBuffer)) return p;
    if (auto p = match("vkCmdPipelineBarrier", MockVkCmdPipelineBarrier)) return p;
    if (auto p = match("vkCmdCopyBufferToImage", MockVkCmdCopyBufferToImage)) return p;
    if (auto p = match("vkCreateFence", MockVkCreateFence)) return p;
    if (auto p = match("vkDestroyFence", MockVkDestroyFence)) return p;
    if (auto p = match("vkResetFences", MockVkResetFences)) return p;
    if (auto p = match("vkWaitForFences", MockVkWaitForFences)) return p;
    if (auto p = match("vkQueueSubmit", MockVkQueueSubmit)) return p;
    if (auto p = match("vkCreateBuffer", MockVkCreateBuffer)) return p;
    if (auto p = match("vkDestroyBuffer", MockVkDestroyBuffer)) return p;
    if (auto p = match("vkGetBufferMemoryRequirements", MockVkGetBufferMemoryRequirements)) return p;
    if (auto p = match("vkAllocateMemory", MockVkAllocateMemory)) return p;
    if (auto p = match("vkFreeMemory", MockVkFreeMemory)) return p;
    if (auto p = match("vkBindBufferMemory", MockVkBindBufferMemory)) return p;
    if (auto p = match("vkMapMemory", MockVkMapMemory)) return p;
    if (auto p = match("vkUnmapMemory", MockVkUnmapMemory)) return p;
    if (auto p = match("vkFlushMappedMemoryRanges", MockVkFlushMappedMemoryRanges)) return p;
    return nullptr;
}

PFN_vkVoidFunction MockVkGetInstanceProcAddr(VkInstance, const char *name)
{
    auto match = [&](const char *expected, auto ptr) -> PFN_vkVoidFunction {
        return std::strcmp(name, expected) == 0 ? reinterpret_cast<PFN_vkVoidFunction>(ptr) : nullptr;
    };
    if (gMock->exposeEnumerateInstanceVersion)
    {
        if (auto p = match("vkEnumerateInstanceVersion", MockVkEnumerateInstanceVersion)) return p;
    }
    if (auto p = match("vkCreateInstance", MockVkCreateInstance)) return p;
    if (auto p = match("vkDestroyInstance", MockVkDestroyInstance)) return p;
    if (auto p = match("vkGetPhysicalDeviceQueueFamilyProperties", MockVkGetQueueFamilyProperties)) return p;
    if (auto p = match("vkGetPhysicalDeviceMemoryProperties", MockVkGetMemoryProperties)) return p;
    if (auto p = match("vkCreateDevice", MockVkCreateDevice)) return p;
    if (auto p = match("vkGetDeviceProcAddr", MockVkGetDeviceProcAddr)) return p;
    return nullptr;
}

OpenXrLoader MakeMockLoader()
{
    return {MockXrGetInstanceProcAddr, MockVkGetInstanceProcAddr};
}

std::vector<uint8_t> BuildPacket(uint32_t originRevision, uint64_t id, uint32_t width, uint32_t height, float alpha)
{
    uint32_t pixelBytes = width * height * 4;
    uint32_t total = sizeof(Header) + sizeof(Descriptor) + pixelBytes;
    std::vector<uint8_t> packet(total, 0);
    Header header{};
    header.magic = Magic;
    header.version = Version;
    header.length = total;
    header.count = 1;
    header.originRevision = originRevision;
    std::memcpy(packet.data(), &header, sizeof(header));

    Descriptor d{};
    d.id = id;
    d.width = width;
    d.height = height;
    d.offset = sizeof(Header) + sizeof(Descriptor);
    d.length = pixelBytes;
    d.widthMeters = 0.8f;
    d.heightMeters = 0.4f;
    d.position[0] = 0.0f;
    d.position[1] = 0.2f;
    d.position[2] = -1.0f;
    d.orientation[3] = 1.0f;
    d.alpha = alpha;
    std::memcpy(packet.data() + sizeof(Header), &d, sizeof(d));

    for (uint32_t i = 0; i < pixelBytes; i += 4)
    {
        packet[d.offset + i] = 200;     // R
        packet[d.offset + i + 1] = 100; // G
        packet[d.offset + i + 2] = 50;  // B
        packet[d.offset + i + 3] = 250; // A
    }
    return packet;
}

std::vector<uint8_t> BuildEmptyPacket(uint32_t originRevision)
{
    std::vector<uint8_t> packet(sizeof(Header), 0);
    Header header{};
    header.magic = Magic;
    header.version = Version;
    header.length = sizeof(Header);
    header.count = 0;
    header.originRevision = originRevision;
    std::memcpy(packet.data(), &header, sizeof(header));
    return packet;
}

void PushSessionState(XrSessionState state)
{
    XrEventDataBuffer buf{XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED};
    auto *ev = reinterpret_cast<XrEventDataSessionStateChanged *>(&buf);
    ev->type = XR_TYPE_EVENT_DATA_SESSION_STATE_CHANGED;
    ev->state = state;
    gMock->events.push_back(buf);
}

void TestProbeContracts()
{
    MockRuntime mock;
    gMock = &mock;
    OpenXrLoader loader = MakeMockLoader();

    // A loader that cannot open a runtime differs from one missing overlay support.
    mock.enumerateExtensionsResult = XR_ERROR_RUNTIME_UNAVAILABLE;
    ProbeResult unavailable = ProbeOverlayRuntime(loader, "wivrn");
    REQUIRE(unavailable.status == OverlayStatus::HeadsetUnavailable);
    REQUIRE(unavailable.xrError == XR_ERROR_RUNTIME_UNAVAILABLE);
    REQUIRE(unavailable.message == "The active OpenXR runtime could not be opened. Start WiVRn or Monado and check its active runtime manifest.");
    mock.enumerateExtensionsResult = XR_SUCCESS;

    // Missing XR_EXTX_overlay
    mock.extensions = {XR_KHR_VULKAN_ENABLE2_EXTENSION_NAME};
    REQUIRE(ProbeOverlayRuntime(loader, "wivrn").status == OverlayStatus::OverlayExtensionUnsupported);

    // Missing Vulkan graphics extension
    mock.extensions = {XR_EXTX_OVERLAY_EXTENSION_NAME};
    REQUIRE(ProbeOverlayRuntime(loader, "wivrn").status == OverlayStatus::GraphicsExtensionUnsupported);

    // SteamVR rejected for Linux OpenXR overlay route
    mock.extensions = {XR_EXTX_OVERLAY_EXTENSION_NAME, XR_KHR_VULKAN_ENABLE2_EXTENSION_NAME};
    mock.runtimeName = "SteamVR/OpenXR";
    REQUIRE(ProbeOverlayRuntime(loader, "wivrn").status == OverlayStatus::WrongRuntime);

    // Headset unavailable
    mock.runtimeName = "WiVRn";
    mock.getSystemResult = XR_ERROR_FORM_FACTOR_UNAVAILABLE;
    REQUIRE(ProbeOverlayRuntime(loader, "wivrn").status == OverlayStatus::HeadsetUnavailable);

    // Ready on WiVRn / Monado
    mock.getSystemResult = XR_SUCCESS;
    REQUIRE(ProbeOverlayRuntime(loader, "wivrn").status == OverlayStatus::Ok);
    mock.runtimeName = "Monado(XRT) by Collabora et al";
    REQUIRE(ProbeOverlayRuntime(loader, "wivrn").status == OverlayStatus::Ok);
    REQUIRE(ProbeOverlayRuntime(loader, "monado").status == OverlayStatus::Ok);
}

void TestOverlaySessionLifecycleAndBgraSwizzle()
{
    MockRuntime mock;
    gMock = &mock;
    OpenXrLoader loader = MakeMockLoader();

    OverlaySession session(loader, "wivrn", false);
    ProbeResult init = session.Initialize();
    REQUIRE(init.status == OverlayStatus::Ok);
    REQUIRE(mock.sawOverlaySessionCreateInfo);
    REQUIRE(mock.overlayPlacement == 1);
    REQUIRE(mock.sawVulkanRequirements);

    PushSessionState(XR_SESSION_STATE_READY);
    REQUIRE(session.PublishPacket(BuildPacket(0, 42, 2, 1, 0.5f)));
    REQUIRE(session.StepOnce());
    REQUIRE(mock.beganSession);
    REQUIRE(mock.endFrameCount == 1);
    REQUIRE(mock.lastSubmittedLayerCount == 1);
    REQUIRE(mock.uploadedCopies == 1);
    REQUIRE((mock.lastSwapchainUsageFlags & XR_SWAPCHAIN_USAGE_COLOR_ATTACHMENT_BIT) != 0);
    REQUIRE((mock.lastSwapchainUsageFlags & XR_SWAPCHAIN_USAGE_TRANSFER_DST_BIT) != 0);
    REQUIRE(mock.lastBarrierNewLayout == VK_IMAGE_LAYOUT_COLOR_ATTACHMENT_OPTIMAL);
    REQUIRE(mock.lastMapSize == VK_WHOLE_SIZE);
    REQUIRE(mock.lastSubmittedQuad.size.width == 0.8f);
    REQUIRE(mock.lastSubmittedQuad.size.height == 0.4f);
    REQUIRE((mock.lastSubmittedQuad.layerFlags & XR_COMPOSITION_LAYER_BLEND_TEXTURE_SOURCE_ALPHA_BIT) != 0);
    REQUIRE((mock.lastSubmittedQuad.layerFlags & XR_COMPOSITION_LAYER_UNPREMULTIPLIED_ALPHA_BIT) != 0);

    // Verify BGRA swizzle + alpha scaling: source (200, 100, 50, 250) * 0.5 -> (50, 100, 200, 125).
    REQUIRE(mock.stagingMemory.size() >= 4);
    REQUIRE(mock.stagingMemory[0] == 50);
    REQUIRE(mock.stagingMemory[1] == 100);
    REQUIRE(mock.stagingMemory[2] == 200);
    REQUIRE(mock.stagingMemory[3] == 125);

    // Unchanged frame skips upload.
    REQUIRE(session.StepOnce());
    REQUIRE(mock.uploadedCopies == 1);

    // Head pose matches current origin revision and invalidates on origin reset.
    HeadPose pose = session.GetHeadPose(0);
    REQUIRE(pose.valid);
    REQUIRE(std::abs(pose.position[0]) < 1e-4f);
    REQUIRE(!session.GetHeadPose(1).valid);

    // Origin reset re-anchors on next frame.
    mock.headPose.position.x = 2.0f;
    REQUIRE(session.PublishPacket(BuildPacket(1, 42, 2, 1, 1.0f)));
    REQUIRE(session.StepOnce());
    REQUIRE(session.GetHeadPose(1).valid);

    // Removing overlay destroys swapchain cleanly.
    REQUIRE(session.PublishPacket(BuildEmptyPacket(1)));
    REQUIRE(session.StepOnce());
    REQUIRE(mock.lastSubmittedLayerCount == 0);
    REQUIRE(mock.destroyedSwapchains == 1);

    // Main session hidden suppresses quads cleanly.
    REQUIRE(session.PublishPacket(BuildPacket(1, 42, 2, 1, 1.0f)));
    XrEventDataBuffer visBuf{XR_TYPE_EVENT_DATA_MAIN_SESSION_VISIBILITY_CHANGED_EXTX};
    auto *vis = reinterpret_cast<XrEventDataMainSessionVisibilityChangedEXTX *>(&visBuf);
    vis->type = XR_TYPE_EVENT_DATA_MAIN_SESSION_VISIBILITY_CHANGED_EXTX;
    vis->visible = XR_FALSE;
    mock.events.push_back(visBuf);
    REQUIRE(session.StepOnce());
    REQUIRE(mock.lastSubmittedLayerCount == 0);

    // Session loss ends loop cleanly, invalidates head pose, and destroys session without calling xrEndSession.
    PushSessionState(XR_SESSION_STATE_LOSS_PENDING);
    REQUIRE(!session.StepOnce());
    REQUIRE(session.GetStatus().status == OverlayStatus::SessionLost);
    REQUIRE(!session.GetHeadPose(1).valid);

    session.Shutdown();
    REQUIRE(mock.destroyedSession);
    REQUIRE(mock.endSessionAttempts == 0);
    REQUIRE(!mock.endedSession);
}

void TestVulkanEnable1Fallback()
{
    MockRuntime mock;
    mock.extensions = {XR_EXTX_OVERLAY_EXTENSION_NAME, XR_KHR_VULKAN_ENABLE_EXTENSION_NAME};
    mock.swapchainFormats = {VK_FORMAT_R8G8B8A8_SRGB};
    mock.minVkVersion = XR_MAKE_VERSION(1, 2, 0);
    mock.maxVkVersion = XR_MAKE_VERSION(1, 3, 0);
    gMock = &mock;

    OverlaySession session(MakeMockLoader(), "monado", false);
    REQUIRE(session.Initialize().status == OverlayStatus::Ok);
    REQUIRE(mock.sawOverlaySessionCreateInfo);
    REQUIRE(mock.sawVulkanRequirements);
    REQUIRE(mock.requestedVkApiVersion == VK_API_VERSION_1_2);

    PushSessionState(XR_SESSION_STATE_READY);
    REQUIRE(session.PublishPacket(BuildPacket(0, 7, 1, 1, 1.0f)));
    REQUIRE(session.StepOnce());
    REQUIRE(mock.stagingMemory[0] == 200);
    REQUIRE(mock.stagingMemory[1] == 100);
    REQUIRE(mock.stagingMemory[2] == 50);
    REQUIRE(mock.stagingMemory[3] == 250);
    session.Shutdown();
}

void TestVulkanApiVersionNegotiation()
{
    // Runtime requiring Vulkan 1.2 receives 1.2 when loader supports 1.3.
    {
        MockRuntime mock;
        mock.minVkVersion = XR_MAKE_VERSION(1, 2, 0);
        mock.maxVkVersion = XR_MAKE_VERSION(1, 3, 0);
        mock.loaderVkVersion = VK_API_VERSION_1_3;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        REQUIRE(mock.requestedVkApiVersion == VK_API_VERSION_1_2);
        session.Shutdown();
    }

    // Runtime capped at Vulkan 1.0 receives 1.0 even when loader supports 1.3.
    {
        MockRuntime mock;
        mock.minVkVersion = XR_MAKE_VERSION(1, 0, 0);
        mock.maxVkVersion = XR_MAKE_VERSION(1, 0, 0);
        mock.loaderVkVersion = VK_API_VERSION_1_3;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        REQUIRE(mock.requestedVkApiVersion == VK_API_VERSION_1_0);
        session.Shutdown();
    }

    // Loader older than runtime minimum fails cleanly.
    {
        MockRuntime mock;
        mock.minVkVersion = XR_MAKE_VERSION(1, 2, 0);
        mock.maxVkVersion = XR_MAKE_VERSION(1, 3, 0);
        mock.exposeEnumerateInstanceVersion = false; // Vulkan 1.0 loader
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Error);
    }
}

void TestUnormSrgbConversionAndNonCoherentFlush()
{
    MockRuntime mock;
    mock.swapchainFormats = {VK_FORMAT_R8G8B8A8_UNORM};
    mock.hostCoherentMemory = false;
    gMock = &mock;

    OverlaySession session(MakeMockLoader(), "wivrn", false);
    REQUIRE(session.Initialize().status == OverlayStatus::Ok);

    PushSessionState(XR_SESSION_STATE_READY);
    REQUIRE(session.PublishPacket(BuildPacket(0, 99, 1, 1, 1.0f)));

    // Failed non-coherent flush must fail upload and expose Error status rather than Ok.
    mock.flushResult = VK_ERROR_OUT_OF_DEVICE_MEMORY;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.flushCount == 1);
    REQUIRE(mock.lastSubmittedLayerCount == 0);
    REQUIRE(session.GetStatus().status == OverlayStatus::Error);

    // Recover on next frame without calling xrWaitSwapchainImage a second time.
    int waitsAfterFailure = mock.waitCount;
    mock.flushResult = VK_SUCCESS;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.waitCount == waitsAfterFailure);
    REQUIRE(mock.flushCount == 2);
    REQUIRE(mock.lastMapSize == VK_WHOLE_SIZE);
    REQUIRE(mock.lastSubmittedLayerCount == 1);
    REQUIRE(session.GetStatus().status == OverlayStatus::Ok);

    // Source sRGB (200, 100, 50, 250) converts to linear (~147, ~32, ~8) while preserving alpha 250.
    REQUIRE(mock.stagingMemory.size() >= 4);
    REQUIRE(mock.stagingMemory[0] == 147);
    REQUIRE(mock.stagingMemory[1] >= 32 && mock.stagingMemory[1] <= 33);
    REQUIRE(mock.stagingMemory[2] == 8);
    REQUIRE(mock.stagingMemory[3] == 250);

    // Unchanged frame with UNORM conversion still matches and skips re-upload.
    int copiesBefore = mock.uploadedCopies;
    REQUIRE(session.PublishPacket(BuildPacket(0, 99, 1, 1, 1.0f)));
    REQUIRE(session.StepOnce());
    REQUIRE(mock.uploadedCopies == copiesBefore);
    session.Shutdown();
}

void TestReferenceSpaceChangeTimingPoseInvalidationAndOriginGate()
{
    MockRuntime mock;
    mock.nextPredictedDisplayTime = 1000;
    mock.headPose = {{0, 0, 0, 1}, {1.0f, 1.5f, -0.5f}};
    gMock = &mock;

    OverlaySession session(MakeMockLoader(), "wivrn", false);
    REQUIRE(session.Initialize().status == OverlayStatus::Ok);
    PushSessionState(XR_SESSION_STATE_READY);
    REQUIRE(session.PublishPacket(BuildPacket(0, 42, 2, 1, 1.0f)));
    REQUIRE(session.StepOnce());
    REQUIRE(session.GetHeadPose(0).valid);
    REQUIRE(std::abs(session.GetHeadPose(0).position[0]) < 1e-4f);

    // Schedule two LOCAL reference-space changes in the same event batch (t=2000 and t=4000).
    XrEventDataBuffer spaceBuf{XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING};
    auto *change = reinterpret_cast<XrEventDataReferenceSpaceChangePending *>(&spaceBuf);
    change->type = XR_TYPE_EVENT_DATA_REFERENCE_SPACE_CHANGE_PENDING;
    change->referenceSpaceType = XR_REFERENCE_SPACE_TYPE_LOCAL;
    change->changeTime = 2000;
    mock.events.push_back(spaceBuf);
    change->changeTime = 4000;
    mock.events.push_back(spaceBuf);

    // Frame at t=1500 precedes both changeTimes: must NOT re-anchor yet.
    mock.nextPredictedDisplayTime = 1500;
    mock.headPose.position.x = 3.0f;
    REQUIRE(session.StepOnce());
    HeadPose beforeChange = session.GetHeadPose(0);
    REQUIRE(beforeChange.valid);
    REQUIRE(std::abs(beforeChange.position[0] - 2.0f) < 1e-4f);

    // Frame at t=3000 crosses t=2000 (while t=4000 stays pending): must re-anchor now.
    mock.nextPredictedDisplayTime = 3000;
    REQUIRE(session.StepOnce());
    HeadPose afterFirstChange = session.GetHeadPose(0);
    REQUIRE(afterFirstChange.valid);
    REQUIRE(std::abs(afterFirstChange.position[0]) < 1e-4f);

    // Frame at t=3500 precedes t=4000: must keep the t=3000 anchor.
    mock.nextPredictedDisplayTime = 3500;
    mock.headPose.position.x = 4.5f;
    REQUIRE(session.StepOnce());
    HeadPose betweenChanges = session.GetHeadPose(0);
    REQUIRE(betweenChanges.valid);
    REQUIRE(std::abs(betweenChanges.position[0] - 1.5f) < 1e-4f);

    // Frame at t=4000 crosses the second pending change: must re-anchor again.
    mock.nextPredictedDisplayTime = 4000;
    REQUIRE(session.StepOnce());
    HeadPose afterSecondChange = session.GetHeadPose(0);
    REQUIRE(afterSecondChange.valid);
    REQUIRE(std::abs(afterSecondChange.position[0]) < 1e-4f);

    // Non-LOCAL (STAGE) reference-space change must NOT invalidate LOCAL anchor.
    change->referenceSpaceType = XR_REFERENCE_SPACE_TYPE_STAGE;
    change->changeTime = 4200;
    mock.events.push_back(spaceBuf);
    mock.nextPredictedDisplayTime = 4300;
    mock.headPose.position.x = 6.5f;
    REQUIRE(session.StepOnce());
    REQUIRE(std::abs(session.GetHeadPose(0).position[0] - 2.0f) < 1e-4f);

    // Losing tracking clears cached head pose validity.
    mock.headPoseValid = false;
    mock.nextPredictedDisplayTime = 4500;
    REQUIRE(session.StepOnce());
    REQUIRE(!session.GetHeadPose(0).valid);

    // Origin revision reset while tracking is invalid must withhold quads until valid pose re-anchors.
    REQUIRE(session.PublishPacket(BuildPacket(1, 42, 2, 1, 1.0f)));
    mock.nextPredictedDisplayTime = 5000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.lastSubmittedLayerCount == 0);
    REQUIRE(!session.GetHeadPose(1).valid);

    // Restoring tracking re-anchors to revision 1 and resumes submitting quads.
    mock.headPoseValid = true;
    mock.nextPredictedDisplayTime = 5500;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.lastSubmittedLayerCount == 1);
    REQUIRE(session.GetHeadPose(1).valid);

    // STOPPING calls xrEndSession legally and invalidates cached head pose.
    PushSessionState(XR_SESSION_STATE_STOPPING);
    REQUIRE(session.StepOnce());
    REQUIRE(mock.endSessionAttempts == 1);
    REQUIRE(mock.endedSession);
    REQUIRE(!session.GetHeadPose(1).valid);
    session.Shutdown();
}

std::vector<uint8_t> BuildTwoPanelPacket(uint32_t originRevision, uint64_t idA, uint64_t idB, float alphaA = 1.0f,
                                         float alphaB = 1.0f)
{
    uint32_t pixelBytes = 4;
    uint32_t total = sizeof(Header) + 2 * sizeof(Descriptor) + 2 * pixelBytes;
    std::vector<uint8_t> packet(total, 0);
    Header header{};
    header.magic = Magic;
    header.version = Version;
    header.length = total;
    header.count = 2;
    header.originRevision = originRevision;
    std::memcpy(packet.data(), &header, sizeof(header));

    auto writeDesc = [&](uint32_t index, uint64_t id, uint32_t offset, float alpha) {
        Descriptor d{};
        d.id = id;
        d.width = 1;
        d.height = 1;
        d.offset = offset;
        d.length = pixelBytes;
        d.widthMeters = 0.8f;
        d.heightMeters = 0.4f;
        d.position[2] = -1.0f;
        d.orientation[3] = 1.0f;
        d.alpha = alpha;
        std::memcpy(packet.data() + sizeof(Header) + index * sizeof(Descriptor), &d, sizeof(d));
        packet[offset] = 200;
        packet[offset + 1] = 100;
        packet[offset + 2] = 50;
        packet[offset + 3] = 255;
    };
    writeDesc(0, idA, sizeof(Header) + 2 * sizeof(Descriptor), alphaA);
    writeDesc(1, idB, sizeof(Header) + 2 * sizeof(Descriptor) + pixelBytes, alphaB);
    return packet;
}

void TestInFlightUploadWaitFailureSafety()
{
    // When vkWaitForFences fails AND vkDeviceWaitIdle also fails, do not destroy in-flight swapchains
    // or reuse the pending command buffer/fence for subsequent panels; stop the session cleanly.
    {
        MockRuntime mock;
        mock.waitForFencesResult = VK_ERROR_OUT_OF_HOST_MEMORY;
        mock.deviceWaitIdleResult = VK_ERROR_OUT_OF_HOST_MEMORY;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        REQUIRE(session.PublishPacket(BuildTwoPanelPacket(0, 101, 102)));

        REQUIRE(!session.StepOnce());
        REQUIRE(mock.queueSubmitCount == 1);
        REQUIRE(mock.destroyedSwapchains == 0);
        REQUIRE(mock.lastSubmittedLayerCount == 0);
        REQUIRE(session.GetStatus().status == OverlayStatus::Error);

        session.Shutdown();
        REQUIRE(mock.destroyedSwapchains == 0);
        REQUIRE(mock.destroyedBuffers == 0);
        REQUIRE(mock.freedMemories == 0);
        REQUIRE(mock.unmappedMemories == 0);
        REQUIRE(mock.destroyedFences == 0);
        REQUIRE(mock.destroyedCommandPools == 0);
        REQUIRE(mock.destroyedDevices == 0);
        REQUIRE(mock.destroyedVkInstances == 0);
        REQUIRE(mock.destroyedXrInstances == 0);
        REQUIRE(!mock.destroyedSession);
    }

    // When vkDeviceWaitIdle reports VK_ERROR_DEVICE_LOST, Vulkan considers pending work abandoned so full teardown is safe.
    {
        MockRuntime mock;
        mock.waitForFencesResult = VK_ERROR_DEVICE_LOST;
        mock.deviceWaitIdleResult = VK_ERROR_DEVICE_LOST;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        REQUIRE(session.PublishPacket(BuildPacket(0, 151, 1, 1, 1.0f)));

        REQUIRE(session.StepOnce());
        REQUIRE(mock.destroyedSwapchains == 1);
        REQUIRE(session.GetStatus().status == OverlayStatus::Error);

        session.Shutdown();
        REQUIRE(mock.destroyedBuffers == 1);
        REQUIRE(mock.freedMemories == 1);
        REQUIRE(mock.unmappedMemories == 1);
        REQUIRE(mock.destroyedFences == 1);
        REQUIRE(mock.destroyedCommandPools == 1);
        REQUIRE(mock.destroyedDevices == 1);
        REQUIRE(mock.destroyedVkInstances == 1);
        REQUIRE(mock.destroyedXrInstances == 1);
        REQUIRE(mock.destroyedSession);
    }

    // When vkWaitForFences fails but vkDeviceWaitIdle succeeds, retiring and recovering on the next frame is safe.
    {
        MockRuntime mock;
        mock.waitForFencesResult = VK_ERROR_OUT_OF_HOST_MEMORY;
        mock.deviceWaitIdleResult = VK_SUCCESS;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        REQUIRE(session.PublishPacket(BuildPacket(0, 201, 1, 1, 1.0f)));

        REQUIRE(session.StepOnce());
        REQUIRE(mock.destroyedSwapchains == 1);
        REQUIRE(session.GetStatus().status == OverlayStatus::Error);

        mock.waitForFencesResult = VK_SUCCESS;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 1);
        REQUIRE(session.GetStatus().status == OverlayStatus::Ok);
        session.Shutdown();
    }
}

void TestPostWaitStagingFailureRecoveryAndUploadErrors()
{
    MockRuntime mock;
    gMock = &mock;

    OverlaySession session(MakeMockLoader(), "wivrn", false);
    REQUIRE(session.Initialize().status == OverlayStatus::Ok);
    PushSessionState(XR_SESSION_STATE_READY);
    REQUIRE(session.PublishPacket(BuildPacket(0, 11, 2, 1, 1.0f)));

    // XR_TIMEOUT_EXPIRED retries wait without re-acquiring and keeps session status Ok.
    mock.waitSwapchainResult = XR_TIMEOUT_EXPIRED;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.acquireCount == 1);
    REQUIRE(mock.waitCount == 1);
    REQUIRE(mock.releaseCount == 0);
    REQUIRE(mock.lastSubmittedLayerCount == 0);
    REQUIRE(session.GetStatus().status == OverlayStatus::Ok);

    // Wait succeeds, then staging allocation fails -> status must be Error (not Ok), and image stays waited.
    mock.waitSwapchainResult = XR_SUCCESS;
    mock.failBufferAlloc = true;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.acquireCount == 1);
    REQUIRE(mock.waitCount == 2);
    REQUIRE(mock.releaseCount == 0);
    REQUIRE(mock.lastSubmittedLayerCount == 0);
    REQUIRE(session.GetStatus().status == OverlayStatus::Error);

    // Staging recovers on next frame -> completes upload without duplicate wait, releases, and restores Ok status.
    mock.failBufferAlloc = false;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.acquireCount == 1);
    REQUIRE(mock.waitCount == 2);
    REQUIRE(mock.releaseCount == 1);
    REQUIRE(mock.lastSubmittedLayerCount == 1);
    REQUIRE(session.GetStatus().status == OverlayStatus::Ok);

    // Swapchain creation error on a new panel exposes Error status and xrError (not overwritten with Ok).
    mock.createSwapchainResult = XR_ERROR_LIMIT_REACHED;
    REQUIRE(session.PublishPacket(BuildPacket(0, 12, 2, 1, 1.0f)));
    REQUIRE(session.StepOnce());
    RuntimeStatus failedStatus = session.GetStatus();
    REQUIRE(failedStatus.status == OverlayStatus::Error);
    REQUIRE(failedStatus.xrError == static_cast<int32_t>(XR_ERROR_LIMIT_REACHED));
    session.Shutdown();
}

void TestControllerPointerInteractionAndCursorQuad()
{
    MockRuntime mock;
    mock.headPose = {{0, 0, 0, 1}, {1.0f, 1.5f, -0.5f}};
    mock.nextPredictedDisplayTime = 1'000'000'000; // 1.0s
    gMock = &mock;

    OverlaySession session(MakeMockLoader(), "wivrn", false);
    REQUIRE(session.Initialize().status == OverlayStatus::Ok);
    REQUIRE(mock.createdActionSets == 2);
    REQUIRE(mock.actionSetPriorities[reinterpret_cast<XrActionSet>(0x5001)] == 100);
    REQUIRE(mock.actionSetPriorities[reinterpret_cast<XrActionSet>(0x5002)] == 0);
    REQUIRE(mock.attachActionSetsCalls == 1);
    REQUIRE(mock.createdActionSpaces == 2);
    REQUIRE(mock.suggestedProfiles.size() == 5);
    REQUIRE(std::find(mock.suggestedProfiles.begin(), mock.suggestedProfiles.end(),
                      "/interaction_profiles/oculus/touch_controller") != mock.suggestedProfiles.end());
    REQUIRE(std::find(mock.suggestedProfiles.begin(), mock.suggestedProfiles.end(),
                      "/interaction_profiles/valve/index_controller") != mock.suggestedProfiles.end());
    REQUIRE(std::find(mock.suggestedProfiles.begin(), mock.suggestedProfiles.end(),
                      "/interaction_profiles/microsoft/motion_controller") != mock.suggestedProfiles.end());
    REQUIRE(std::find(mock.suggestedProfiles.begin(), mock.suggestedProfiles.end(),
                      "/interaction_profiles/htc/vive_controller") != mock.suggestedProfiles.end());
    REQUIRE(std::find(mock.suggestedProfiles.begin(), mock.suggestedProfiles.end(),
                      "/interaction_profiles/khr/simple_controller") != mock.suggestedProfiles.end());

    // Panel at (0, 0.2, -1.0) relative to head (1.0, 1.5, -0.5) => world (1.0, 1.7, -1.5), size 0.8x0.4.
    PushSessionState(XR_SESSION_STATE_READY);
    PushSessionState(XR_SESSION_STATE_FOCUSED);
    REQUIRE(session.PublishPacket(BuildPacket(0, 42, 2, 1, 1.0f)));
    REQUIRE(session.StepOnce());
    REQUIRE(mock.syncActionsCalls == 0);
    REQUIRE(mock.lastSubmittedLayerCount == 1);

    // Enable interaction and aim right hand directly at panel center.
    int32_t xrErr = 0;
    std::string message;
    REQUIRE(session.SetInteractionEnabled(true, xrErr, message));
    REQUIRE(xrErr == 0);

    mock.hands[1].poseActive = true;
    mock.hands[1].pose = {{0, 0, 0, 1}, {1.0f, 1.7f, -0.5f}};
    mock.nextPredictedDisplayTime = 1'016'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.syncActionsCalls == 1);
    REQUIRE(mock.lastSubmittedQuads.size() == 3);
    REQUIRE(mock.lastSubmittedQuads[2].subImage.imageRect.extent.width == 32);
    REQUIRE(mock.lastSubmittedQuads[2].subImage.imageRect.extent.height == 32);
    REQUIRE(std::abs(mock.lastSubmittedQuads[2].size.width - 0.012f) < 1e-5f);
    REQUIRE(std::abs(mock.lastSubmittedQuads[2].pose.position.x - 1.0f) < 1e-4f);
    REQUIRE(std::abs(mock.lastSubmittedQuads[2].pose.position.y - 1.7f) < 1e-4f);
    REQUIRE(std::abs(mock.lastSubmittedQuads[2].pose.position.z - (-1.498f)) < 1e-4f);
    REQUIRE(mock.lastSubmittedQuads[1].subImage.imageRect.extent.width == 32);
    REQUIRE(mock.lastSubmittedQuads[1].subImage.imageRect.extent.height == 128);
    REQUIRE(std::abs(mock.lastSubmittedQuads[1].size.width - 0.006f) < 1e-5f);
    REQUIRE(std::abs(mock.lastSubmittedQuads[1].size.height - 0.975f) < 1e-5f);
    REQUIRE(std::abs(mock.lastSubmittedQuads[1].pose.position.z - (-1.0125f)) < 1e-4f);
    REQUIRE(session.GetStatus().renderedCount == 1);

    std::array<PointerEvent, 16> events{};
    size_t count = session.PollPointerEvents(events);
    REQUIRE(count == 1);
    REQUIRE(events[0].id == 42);
    REQUIRE(events[0].kind == PointerKind::Move);
    REQUIRE(std::abs(events[0].x - 0.5f) < 1e-4f);
    REQUIRE(std::abs(events[0].y - 0.5f) < 1e-4f);

    // Press all three buttons and tilt thumbstick on next frame (+16ms).
    mock.hands[1].select = true;
    mock.hands[1].secondary = true;
    mock.hands[1].middle = true;
    mock.hands[1].scrollX = 0.5f;
    mock.hands[1].scrollY = -0.75f;
    mock.nextPredictedDisplayTime = 1'032'000'000;
    REQUIRE(session.StepOnce());
    count = session.PollPointerEvents(events);
    REQUIRE(count == 5);
    REQUIRE(events[0].kind == PointerKind::Move);
    REQUIRE(events[1].kind == PointerKind::LeftDown);
    REQUIRE(events[2].kind == PointerKind::RightDown);
    REQUIRE(events[3].kind == PointerKind::MiddleDown);
    REQUIRE(events[4].kind == PointerKind::Wheel);
    REQUIRE(events[4].wheelX > 0.0f);
    REQUIRE(events[4].wheelY < 0.0f);

    // Release buttons and test trailing Move coalescing across multiple frames without polling.
    mock.hands[1].select = false;
    mock.hands[1].secondary = false;
    mock.hands[1].middle = false;
    mock.hands[1].scrollX = 0.0f;
    mock.hands[1].scrollY = 0.0f;
    mock.nextPredictedDisplayTime = 1'048'000'000;
    REQUIRE(session.StepOnce());
    count = session.PollPointerEvents(events);
    REQUIRE(count == 4);
    REQUIRE(events[1].kind == PointerKind::LeftUp);
    REQUIRE(events[2].kind == PointerKind::RightUp);
    REQUIRE(events[3].kind == PointerKind::MiddleUp);

    mock.hands[1].pose.position.x = 1.1f; // x = 0.5 + 0.1/0.8 = 0.625
    mock.nextPredictedDisplayTime = 1'064'000'000;
    REQUIRE(session.StepOnce());
    mock.hands[1].pose.position.x = 1.2f; // x = 0.5 + 0.2/0.8 = 0.75
    mock.nextPredictedDisplayTime = 1'080'000'000;
    REQUIRE(session.StepOnce());
    count = session.PollPointerEvents(events);
    REQUIRE(count == 1);
    REQUIRE(events[0].kind == PointerKind::Move);
    REQUIRE(std::abs(events[0].x - 0.75f) < 1e-4f);

    // XR_SESSION_NOT_FOCUSED resets pointer state and removes cursor quad.
    mock.syncActionsResult = XR_SESSION_NOT_FOCUSED;
    mock.nextPredictedDisplayTime = 1'096'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.lastSubmittedQuads.size() == 1);
    count = session.PollPointerEvents(events);
    REQUIRE(count == 1);
    REQUIRE(events[0].kind == PointerKind::Reset);

    // Restore sync, hit panel again, then lose session focus -> emits Reset and stops syncing.
    mock.syncActionsResult = XR_SUCCESS;
    mock.nextPredictedDisplayTime = 1'112'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.lastSubmittedQuads.size() == 3);
    (void)session.PollPointerEvents(events);

    int syncsBeforeFocusLoss = mock.syncActionsCalls;
    PushSessionState(XR_SESSION_STATE_VISIBLE);
    mock.nextPredictedDisplayTime = 1'128'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.syncActionsCalls == syncsBeforeFocusLoss);
    REQUIRE(mock.lastSubmittedQuads.size() == 1);
    count = session.PollPointerEvents(events);
    REQUIRE(count == 1);
    REQUIRE(events[0].kind == PointerKind::Reset);

    // Disabling interaction clears queue and stays click-through even when focused again.
    REQUIRE(session.SetInteractionEnabled(false, xrErr, message));
    PushSessionState(XR_SESSION_STATE_FOCUSED);
    mock.nextPredictedDisplayTime = 1'144'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.syncActionsCalls == syncsBeforeFocusLoss);
    REQUIRE(mock.lastSubmittedQuads.size() == 1);

    // Shutdown destroys panel + cursor + beam swapchains, all 4 spaces (2 ref + 2 aim), and both action sets.
    session.Shutdown();
    REQUIRE(mock.destroyedSwapchains == 3);
    REQUIRE(mock.destroyedSpaces == 4);
    REQUIRE(mock.destroyedActionSets == 2);
}

void TestVrControllerShortcutButtons()
{
    MockRuntime mock;
    mock.headPose = {{0, 0, 0, 1}, {1.0f, 1.5f, -0.5f}};
    mock.nextPredictedDisplayTime = 1'000'000'000;
    gMock = &mock;

    OverlaySession session(MakeMockLoader(), "wivrn", false);
    REQUIRE(session.Initialize().status == OverlayStatus::Ok);

    // Touch profile binds left X/Y/Menu and right A/B, and never binds unsupported right /input/menu/click.
    const auto &touchPaths = mock.suggestedBindingPaths.at("/interaction_profiles/oculus/touch_controller");
    auto hasTouchPath = [&](const char *path) {
        return std::find(touchPaths.begin(), touchPaths.end(), path) != touchPaths.end();
    };
    REQUIRE(hasTouchPath("/user/hand/left/input/x/click"));
    REQUIRE(hasTouchPath("/user/hand/left/input/y/click"));
    REQUIRE(hasTouchPath("/user/hand/left/input/menu/click"));
    REQUIRE(hasTouchPath("/user/hand/right/input/a/click"));
    REQUIRE(hasTouchPath("/user/hand/right/input/b/click"));
    REQUIRE(!hasTouchPath("/user/hand/right/input/menu/click"));

    PushSessionState(XR_SESSION_STATE_READY);
    PushSessionState(XR_SESSION_STATE_FOCUSED);

    // With neither interaction nor VR shortcuts enabled, zero syncs happen.
    REQUIRE(session.StepOnce());
    REQUIRE(mock.syncActionsCalls == 0);

    // Enabling VR shortcuts syncs priority-0 shortcutActionSet even with no packet published and interaction OFF.
    srvsurvey_linux_openxr_set_vr_shortcuts_enabled(&session, 1);
    mock.hands[0].shortcutButtons[0] = true; // VrLX
    mock.nextPredictedDisplayTime = 1'016'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.syncActionsCalls == 1);
    REQUIRE(mock.lastSyncedSets.size() == 1);
    REQUIRE(mock.lastSyncedSets[0] == reinterpret_cast<XrActionSet>(0x5002));

    std::array<VrShortcutButtonEvent, 16> buttonEvents{};
    uint32_t count = srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                                    static_cast<uint32_t>(buttonEvents.size()));
    REQUIRE(count == 1);
    REQUIRE(buttonEvents[0].button == static_cast<uint32_t>(VrShortcutButton::LeftFacePrimary));
    REQUIRE(buttonEvents[0].pressed == 1);

    // Release VrLX and press VrRGrip + VrRA while interaction is also enabled (combined single xrSyncActions call).
    REQUIRE(session.PublishPacket(BuildPacket(0, 42, 2, 1, 1.0f)));
    int32_t xrErr = 0;
    std::string message;
    REQUIRE(session.SetInteractionEnabled(true, xrErr, message));
    mock.hands[0].shortcutButtons[0] = false;
    mock.hands[1].shortcutButtons[0] = true; // VrRA
    mock.hands[1].select = true;             // High-priority pointer trigger owns right trigger -> VrRTrigger
    mock.nextPredictedDisplayTime = 1'032'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.syncActionsCalls == 2);
    REQUIRE(mock.lastSyncedSets.size() == 2);
    REQUIRE(mock.lastSyncedSets[0] == reinterpret_cast<XrActionSet>(0x5001));
    REQUIRE(mock.lastSyncedSets[1] == reinterpret_cast<XrActionSet>(0x5002));

    count = srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                           static_cast<uint32_t>(buttonEvents.size()));
    REQUIRE(count == 3);
    REQUIRE(buttonEvents[0].button == static_cast<uint32_t>(VrShortcutButton::LeftFacePrimary));
    REQUIRE(buttonEvents[0].pressed == 0);
    REQUIRE(buttonEvents[1].button == static_cast<uint32_t>(VrShortcutButton::RightFacePrimary));
    REQUIRE(buttonEvents[1].pressed == 1);
    REQUIRE(buttonEvents[2].button == static_cast<uint32_t>(VrShortcutButton::RightTrigger));
    REQUIRE(buttonEvents[2].pressed == 1);

    // Losing session focus emits a distinct reset event instead of synthetic button releases so held chords do not fire.
    PushSessionState(XR_SESSION_STATE_VISIBLE);
    mock.nextPredictedDisplayTime = 1'048'000'000;
    REQUIRE(session.StepOnce());
    count = srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                           static_cast<uint32_t>(buttonEvents.size()));
    REQUIRE(count == 1);
    REQUIRE(buttonEvents[0].button == VrShortcutResetButton);
    REQUIRE(buttonEvents[0].pressed == 0);

    // Controller powering off (action becomes inactive) while a shortcut button is held must emit Reset, not Up.
    PushSessionState(XR_SESSION_STATE_FOCUSED);
    mock.hands[0].shortcutButtons[0] = true;
    mock.hands[1].shortcutButtons[0] = false;
    mock.hands[1].select = false;
    mock.nextPredictedDisplayTime = 1'056'000'000;
    REQUIRE(session.StepOnce());
    count = srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                           static_cast<uint32_t>(buttonEvents.size()));
    REQUIRE(count == 1);
    REQUIRE(buttonEvents[0].button == static_cast<uint32_t>(VrShortcutButton::LeftFacePrimary));
    REQUIRE(buttonEvents[0].pressed == 1);

    mock.hands[0].shortcutButtonsActive[0] = false;
    mock.nextPredictedDisplayTime = 1'064'000'000;
    REQUIRE(session.StepOnce());
    count = srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                           static_cast<uint32_t>(buttonEvents.size()));
    REQUIRE(count == 1);
    REQUIRE(buttonEvents[0].button == VrShortcutResetButton);
    REQUIRE(buttonEvents[0].pressed == 0);
    mock.hands[0].shortcutButtonsActive[0] = true;
    mock.hands[0].shortcutButtons[0] = false;

    // Pointer-action fallback keeps trigger active when shortcutAction is shadowed, and emits Reset if both go inactive.
    mock.hands[1].shortcutButtonsActive[5] = false;
    mock.hands[1].selectActive = true;
    mock.hands[1].select = true;
    mock.nextPredictedDisplayTime = 1'072'000'000;
    REQUIRE(session.StepOnce());
    count = srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                           static_cast<uint32_t>(buttonEvents.size()));
    REQUIRE(count == 1);
    REQUIRE(buttonEvents[0].button == static_cast<uint32_t>(VrShortcutButton::RightTrigger));
    REQUIRE(buttonEvents[0].pressed == 1);

    mock.hands[1].select = false;
    mock.nextPredictedDisplayTime = 1'080'000'000;
    REQUIRE(session.StepOnce());
    count = srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                           static_cast<uint32_t>(buttonEvents.size()));
    REQUIRE(count == 1);
    REQUIRE(buttonEvents[0].button == static_cast<uint32_t>(VrShortcutButton::RightTrigger));
    REQUIRE(buttonEvents[0].pressed == 0);

    mock.hands[1].select = true;
    mock.nextPredictedDisplayTime = 1'088'000'000;
    REQUIRE(session.StepOnce());
    (void)srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                         static_cast<uint32_t>(buttonEvents.size()));
    mock.hands[1].selectActive = false;
    mock.nextPredictedDisplayTime = 1'096'000'000;
    REQUIRE(session.StepOnce());
    count = srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                           static_cast<uint32_t>(buttonEvents.size()));
    REQUIRE(count == 1);
    REQUIRE(buttonEvents[0].button == VrShortcutResetButton);
    REQUIRE(buttonEvents[0].pressed == 0);
    mock.hands[1].shortcutButtonsActive[5] = true;
    mock.hands[1].selectActive = true;
    mock.hands[1].select = false;

    // Disabling (or toggling) VR shortcuts mid-sample must reject stale events sampled for the old generation.
    REQUIRE(session.SetInteractionEnabled(false, xrErr, message));
    mock.hands[0].shortcutButtons[0] = true;
    mock.onSyncActions = [&]() {
        mock.onSyncActions = nullptr;
        srvsurvey_linux_openxr_set_vr_shortcuts_enabled(&session, 0);
        srvsurvey_linux_openxr_set_vr_shortcuts_enabled(&session, 1);
    };
    mock.nextPredictedDisplayTime = 1'104'000'000;
    REQUIRE(session.StepOnce());
    count = srvsurvey_linux_openxr_poll_controller_buttons(&session, buttonEvents.data(),
                                                           static_cast<uint32_t>(buttonEvents.size()));
    REQUIRE(count == 0);
    mock.hands[0].shortcutButtons[0] = false;

    // Disabling shortcuts and interaction stops xrSyncActions again.
    srvsurvey_linux_openxr_set_vr_shortcuts_enabled(&session, 0);
    int syncsBeforeIdle = mock.syncActionsCalls;
    mock.nextPredictedDisplayTime = 1'112'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.syncActionsCalls == syncsBeforeIdle);
    REQUIRE(srvsurvey_linux_openxr_poll_controller_buttons(nullptr, buttonEvents.data(), 1) == 0);

    session.Shutdown();
    REQUIRE(mock.destroyedActionSets == 2);
}

void TestControllerBeamLifecycleAndBudgets()
{
    struct BudgetCase
    {
        uint32_t limit, hitLayers, missLayers;
    };
    for (auto scenario : {BudgetCase{2, 2, 2}, BudgetCase{3, 3, 3}, BudgetCase{4, 4, 3}})
    {
        MockRuntime mock;
        mock.maxLayerCount = scenario.limit;
        mock.headPose = {{0, 0, 0, 1}, {0, 1.5f, 0}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;
        OverlaySession session(MakeMockLoader(), "monado", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        REQUIRE(session.PublishPacket(BuildPacket(0, 42, 2, 1, 1)));
        int32_t error = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, error, message));
        mock.hands[0].poseActive = mock.hands[1].poseActive = true;
        mock.hands[0].pose = {{0, 0, 0, 1}, {-0.1f, 1.7f, 0}};
        mock.hands[1].pose = {{0, 0, 0, 1}, {0.1f, 1.7f, 0}};
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == scenario.hitLayers);
        REQUIRE(mock.lastSubmittedQuads.back().subImage.imageRect.extent.height == 32);
        if (scenario.limit >= 3)
        {
            REQUIRE(mock.lastSubmittedQuads[1].subImage.imageRect.extent.height == 128);
            REQUIRE(std::abs(mock.lastSubmittedQuads[1].pose.position.x - 0.1f) < 0.00001f);
        }
        mock.hands[0].pose.position.x = -2;
        mock.hands[1].pose.position.x = 2;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == scenario.missLayers);
        REQUIRE(mock.lastSubmittedQuads[1].subImage.imageRect.extent.height == 128);
        REQUIRE(std::abs(mock.lastSubmittedQuads[1].size.height - 2.975f) < 0.00001f);
        mock.shouldRender = false;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 0);
        mock.shouldRender = true;
        mock.hands[0].poseActive = mock.hands[1].poseActive = false;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 1);
        REQUIRE(session.SetInteractionEnabled(false, error, message));
        mock.hands[1].poseActive = true;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 1);
    }
}

void TestStereoControllerBeamVisibilityAtEyeLevel()
{
    for (bool exposeLocateViews : {true, false})
    {
        MockRuntime mock;
        mock.exposeLocateViews = exposeLocateViews;
        mock.maxLayerCount = 8;
        // Anchor the panel at y = 1.3 + 0.2 = 1.5, then lift head to y = 1.5 so eye-level aiming hits panel center.
        mock.headPose = {{0, 0, 0, 1}, {0, 1.3f, 0}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;
        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        REQUIRE(session.PublishPacket(BuildPacket(0, 42, 2, 1, 1)));
        REQUIRE(session.StepOnce());
        int32_t error = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, error, message));
        mock.headPose = {{0, 0, 0, 1}, {0, 1.5f, 0}};
        mock.hands[1].poseActive = true;
        mock.hands[1].pose = {{0, 0, 0, 1}, {0.02f, 1.5f, -0.5f}};
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        // 1 panel + 2 per-eye beam quads (left + right) + 1 cursor = 4 layers.
        REQUIRE(mock.lastSubmittedLayerCount == 4);
        REQUIRE(mock.lastSubmittedQuads.size() == 4);
        const auto &leftQuad = mock.lastSubmittedQuads[1];
        const auto &rightQuad = mock.lastSubmittedQuads[2];
        REQUIRE(leftQuad.subImage.imageRect.extent.height == 128 && rightQuad.subImage.imageRect.extent.height == 128);
        REQUIRE(leftQuad.eyeVisibility == XR_EYE_VISIBILITY_LEFT && rightQuad.eyeVisibility == XR_EYE_VISIBILITY_RIGHT);
        REQUIRE(leftQuad.subImage.swapchain == rightQuad.subImage.swapchain);
        REQUIRE(mock.lastSubmittedQuads.back().subImage.imageRect.extent.height == 32);
        auto checkFrontFacing = [](const XrCompositionLayerQuad &quad, Point3 eye) {
            Quaternion q{quad.pose.orientation.x, quad.pose.orientation.y, quad.pose.orientation.z,
                         quad.pose.orientation.w};
            Point3 normal = Rotate(q, {0, 0, 1});
            Point3 toEye{eye.x - quad.pose.position.x, eye.y - quad.pose.position.y, eye.z - quad.pose.position.z};
            return BeamDot(normal, toEye) > 0.005f;
        };
        REQUIRE(checkFrontFacing(leftQuad, {-0.032f, 1.5f, 0}));
        REQUIRE(checkFrontFacing(rightQuad, {0.032f, 1.5f, 0}));
        session.Shutdown();
    }

    // Under a tight single-beam budget (panel + cursor + 1 slot), omit eye-level centerline beams that cannot face
    // both eyes with one quad, while grazing poses that have a valid shared bisector still submit one BOTH-eye quad.
    {
        MockRuntime mock;
        mock.maxLayerCount = 3;
        mock.headPose = {{0, 0, 0, 1}, {0, 1.3f, 0}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;
        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        REQUIRE(session.PublishPacket(BuildPacket(0, 42, 2, 1, 1)));
        REQUIRE(session.StepOnce());
        int32_t error = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, error, message));
        mock.headPose = {{0, 0, 0, 1}, {0, 1.5f, 0}};
        mock.hands[1].poseActive = true;
        mock.hands[1].pose = {{0, 0, 0, 1}, {0.02f, 1.5f, -0.5f}};
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 2);
        REQUIRE(mock.lastSubmittedQuads.back().subImage.imageRect.extent.height == 32);

        mock.hands[1].pose = {{0, 0, 0, 1}, {0.02f, 1.51f, -0.5f}};
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 3);
        REQUIRE(mock.lastSubmittedQuads[1].eyeVisibility == XR_EYE_VISIBILITY_BOTH);
        REQUIRE(mock.lastSubmittedQuads.back().subImage.imageRect.extent.height == 32);
        session.Shutdown();
    }
}

void TestControllerBeamsNeverDisplaceAdvertisedPanels()
{
    for (uint32_t limit : {3u, 4u})
    {
        MockRuntime mock;
        mock.maxLayerCount = limit;
        mock.headPose = {{0, 0, 0, 1}, {0, 1.5f, 0}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;
        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        REQUIRE(session.PublishPacket(BuildTwoPanelPacket(0, 41, 42)));
        int32_t error = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, error, message));
        mock.hands[0].poseActive = mock.hands[1].poseActive = true;
        mock.hands[0].pose = mock.hands[1].pose = {{0, 0, 0, 1}, {0, 1.6f, 0}};
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == limit);
        REQUIRE(mock.lastSubmittedQuads[0].subImage.imageRect.extent.width == 1);
        REQUIRE(mock.lastSubmittedQuads[1].subImage.imageRect.extent.width == 1);
        REQUIRE(mock.lastSubmittedQuads.back().subImage.imageRect.extent.height == 32);
    }
}

void TestOptionalBeamFailureRetainsVisibleCursorInteraction()
{
    MockRuntime mock;
    mock.headPose = {{0, 0, 0, 1}, {0, 1.5f, 0}};
    mock.nextPredictedDisplayTime = 1'000'000'000;
    gMock = &mock;
    OverlaySession session(MakeMockLoader(), "wivrn", false);
    REQUIRE(session.Initialize().status == OverlayStatus::Ok);
    PushSessionState(XR_SESSION_STATE_READY);
    PushSessionState(XR_SESSION_STATE_FOCUSED);
    REQUIRE(session.PublishPacket(BuildPacket(0, 42, 2, 1, 1)));
    int32_t error = 0;
    std::string message;
    REQUIRE(session.SetInteractionEnabled(true, error, message));
    mock.hands[1].poseActive = true;
    mock.hands[1].pose = {{0, 0, 0, 1}, {0, 1.7f, 0}};
    REQUIRE(session.StepOnce());
    std::array<PointerEvent, 16> events{};
    (void)session.PollPointerEvents(events);
    mock.hands[0] = mock.hands[1];
    mock.createSwapchainResult = XR_ERROR_RUNTIME_FAILURE;
    mock.hands[1].select = true;
    mock.nextPredictedDisplayTime += 16'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.lastSubmittedLayerCount == 3);
    size_t count = session.PollPointerEvents(events);
    REQUIRE(count == 2 && events[1].kind == PointerKind::LeftDown);
    mock.createSwapchainResult = XR_SUCCESS;
    mock.nextPredictedDisplayTime += 16'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(mock.lastSubmittedLayerCount == 4);
}

void TestBeamGpuFailurePreservesInFlightResources()
{
    MockRuntime mock;
    mock.headPose = {{0, 0, 0, 1}, {0, 1.5f, 0}};
    mock.nextPredictedDisplayTime = 1'000'000'000;
    // Panel and reticle complete; waiting for the third (beam) upload fails.
    mock.failWaitAfterSubmits = 3;
    mock.waitForFencesResult = VK_ERROR_OUT_OF_HOST_MEMORY;
    mock.deviceWaitIdleResult = VK_ERROR_OUT_OF_HOST_MEMORY;
    gMock = &mock;
    OverlaySession session(MakeMockLoader(), "wivrn", false);
    REQUIRE(session.Initialize().status == OverlayStatus::Ok);
    PushSessionState(XR_SESSION_STATE_READY);
    PushSessionState(XR_SESSION_STATE_FOCUSED);
    REQUIRE(session.PublishPacket(BuildPacket(0, 42, 2, 1, 1)));
    int32_t error = 0;
    std::string message;
    REQUIRE(session.SetInteractionEnabled(true, error, message));
    mock.hands[1].poseActive = true;
    mock.hands[1].pose = {{0, 0, 0, 1}, {0, 1.7f, 0}};
    REQUIRE(!session.StepOnce());
    REQUIRE(mock.createdSwapchains == 3 && mock.lastSubmittedLayerCount == 0);
    REQUIRE(session.GetStatus().status == OverlayStatus::Error);
    session.Shutdown();
    REQUIRE(mock.destroyedSwapchains == 0 && mock.destroyedDevices == 0);
}

void TestInteractionGracefulDegradationAndCursorUploadFailureSafety()
{
    // Runtime without OpenXR action functions still renders overlays, while SetInteractionEnabled(true) fails cleanly.
    {
        MockRuntime mock;
        mock.exposeActionFunctions = false;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "monado", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        REQUIRE(session.PublishPacket(BuildPacket(0, 77, 2, 1, 1.0f)));
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 1);

        int32_t xrErr = 0;
        std::string message;
        REQUIRE(!session.SetInteractionEnabled(true, xrErr, message));
        REQUIRE(xrErr == static_cast<int32_t>(XR_ERROR_FUNCTION_UNSUPPORTED));
        REQUIRE(session.SetInteractionEnabled(false, xrErr, message));
        session.Shutdown();
    }

    // Partial profile rejection still binds remaining profiles and succeeds.
    {
        MockRuntime mock;
        mock.rejectProfile = "/interaction_profiles/htc/vive_controller";
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "monado", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        REQUIRE(mock.suggestedProfiles.size() == 4);
        int32_t xrErr = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, xrErr, message));
        session.Shutdown();
        REQUIRE(mock.destroyedActionSets == 2);
    }

    // Unconfirmed GPU wait during cursor upload detaches without destroying GPU/OpenXR handles.
    {
        MockRuntime mock;
        mock.headPose = {{0, 0, 0, 1}, {1.0f, 1.5f, -0.5f}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        mock.failWaitAfterSubmits = 2; // 1st submit (panel) succeeds; 2nd submit (cursor) fails wait!
        mock.waitForFencesResult = VK_ERROR_OUT_OF_HOST_MEMORY;
        mock.deviceWaitIdleResult = VK_ERROR_OUT_OF_HOST_MEMORY;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        REQUIRE(session.PublishPacket(BuildPacket(0, 88, 2, 1, 1.0f)));
        int32_t xrErr = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, xrErr, message));
        mock.hands[1].poseActive = true;
        mock.hands[1].pose = {{0, 0, 0, 1}, {1.0f, 1.7f, -0.5f}};

        REQUIRE(!session.StepOnce());
        REQUIRE(mock.queueSubmitCount == 2);
        REQUIRE(mock.lastSubmittedLayerCount == 0);
        REQUIRE(session.GetStatus().status == OverlayStatus::Error);

        session.Shutdown();
        REQUIRE(mock.destroyedSwapchains == 0);
        REQUIRE(mock.destroyedSpaces == 0);
        REQUIRE(mock.destroyedActionSets == 0);
        REQUIRE(!mock.destroyedSession);
        REQUIRE(mock.destroyedXrInstances == 0);
    }
}

void TestReleaseOnFirstReplacementFrameRearmsFreshPress()
{
    for (bool pressReplacement : {false, true})
    {
        MockRuntime mock;
        mock.headPose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        int32_t xrErr = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, xrErr, message));
        REQUIRE(session.PublishPacket(BuildTwoPanelPacket(0, 10, 20)));
        mock.hands[1].poseActive = true;
        mock.hands[1].pose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
        REQUIRE(session.StepOnce());
        std::array<PointerEvent, 16> events{};
        REQUIRE(session.PollPointerEvents(events) == 1);
        REQUIRE(events[0].id == 20);

        mock.hands[1].select = true;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(session.PollPointerEvents(events) == 2);
        REQUIRE(events[1].id == 20);
        REQUIRE(events[1].kind == PointerKind::LeftDown);

        // Retire the captured panel with no queued input, and observe the
        // release on the first frame using its replacement packet.
        REQUIRE(session.PublishPacket(BuildTwoPanelPacket(0, 10, 21, 1.0f, pressReplacement ? 1.0f : 0.0f)));
        mock.hands[1].select = false;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(session.PollPointerEvents(events) == 1);
        REQUIRE(events[0].kind == PointerKind::Reset);

        // The next fresh press must work without a second release, whether it
        // targets the replacement or the unchanged panel behind it.
        uint64_t expectedId = pressReplacement ? 21 : 10;
        mock.hands[1].select = true;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(session.PollPointerEvents(events) == 2);
        REQUIRE(events[0].id == expectedId);
        REQUIRE(events[0].kind == PointerKind::Move);
        REQUIRE(events[1].id == expectedId);
        REQUIRE(events[1].kind == PointerKind::LeftDown);

        mock.hands[1].select = false;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(session.PollPointerEvents(events) == 2);
        REQUIRE(events[1].id == expectedId);
        REQUIRE(events[1].kind == PointerKind::LeftUp);
        session.Shutdown();
    }
}

void TestReplacingUnrelatedSurfacePreservesStagedPress()
{
    MockRuntime mock;
    mock.headPose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
    mock.nextPredictedDisplayTime = 1'000'000'000;
    gMock = &mock;

    OverlaySession session(MakeMockLoader(), "wivrn", false);
    REQUIRE(session.Initialize().status == OverlayStatus::Ok);
    PushSessionState(XR_SESSION_STATE_READY);
    PushSessionState(XR_SESSION_STATE_FOCUSED);
    int32_t xrErr = 0;
    std::string message;
    REQUIRE(session.SetInteractionEnabled(true, xrErr, message));
    REQUIRE(session.PublishPacket(BuildTwoPanelPacket(0, 10, 20)));
    mock.hands[1].poseActive = true;
    mock.hands[1].pose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
    REQUIRE(session.StepOnce());
    std::array<PointerEvent, 16> events{};
    REQUIRE(session.PollPointerEvents(events) == 1);
    REQUIRE(events[0].id == 20);
    REQUIRE(events[0].kind == PointerKind::Move);

    // The press on unchanged panel 20 is sampled before xrEndFrame. Replace
    // panel 10 while the press is still staged and both queue polls are empty.
    mock.hands[1].select = true;
    mock.onEndFrame = [&]() {
        REQUIRE(session.PollPointerEvents(events) == 0);
        REQUIRE(session.PublishPacket(BuildTwoPanelPacket(0, 11, 20)));
        REQUIRE(session.PollPointerEvents(events) == 0);
    };
    mock.nextPredictedDisplayTime += 16'000'000;
    REQUIRE(session.StepOnce());
    mock.onEndFrame = nullptr;
    REQUIRE(session.PollPointerEvents(events) == 2);
    REQUIRE(events[0].id == 20);
    REQUIRE(events[0].kind == PointerKind::Move);
    REQUIRE(events[1].id == 20);
    REQUIRE(events[1].kind == PointerKind::LeftDown);

    // Keeping the trigger held must not reset or duplicate the press.
    mock.nextPredictedDisplayTime += 16'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(session.PollPointerEvents(events) == 1);
    REQUIRE(events[0].id == 20);
    REQUIRE(events[0].kind == PointerKind::Move);

    mock.hands[1].select = false;
    mock.nextPredictedDisplayTime += 16'000'000;
    REQUIRE(session.StepOnce());
    REQUIRE(session.PollPointerEvents(events) == 2);
    REQUIRE(events[1].id == 20);
    REQUIRE(events[1].kind == PointerKind::LeftUp);
    session.Shutdown();
}

void TestInteractionEdgeCasesOverflowUnreadableAlphaAndLayerLimit()
{
    // 1. Zero-alpha panels are excluded from submission and hit testing; unreadable/inactive held buttons emit Reset.
    {
        MockRuntime mock;
        mock.headPose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        int32_t xrErr = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, xrErr, message));

        // Overlapping panels at (0, 1.5, -1.0): id 10 is visible (alpha 1), id 20 is transparent (alpha 0).
        REQUIRE(session.PublishPacket(BuildTwoPanelPacket(0, 10, 20, 1.0f, 0.0f)));
        mock.hands[1].poseActive = true;
        mock.hands[1].pose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
        REQUIRE(session.StepOnce());
        // One visible panel, per-eye eye-level stereo beam (left + right), and reticle; transparent panel id 20 must
        // not intercept the pointer.
        REQUIRE(session.GetStatus().renderedCount == 1);
        REQUIRE(mock.lastSubmittedQuads.size() == 4);
        std::array<PointerEvent, 16> events{};
        size_t count = session.PollPointerEvents(events);
        REQUIRE(count == 1);
        REQUIRE(events[0].id == 10);
        REQUIRE(events[0].kind == PointerKind::Move);

        // Press trigger -> LeftDown.
        mock.hands[1].select = true;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        count = session.PollPointerEvents(events);
        REQUIRE(count == 2);
        REQUIRE(events[1].kind == PointerKind::LeftDown);

        // Held button becomes inactive -> must emit Reset instead of synthesizing LeftUp!
        mock.hands[1].selectActive = false;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        count = session.PollPointerEvents(events);
        REQUIRE(count == 1);
        REQUIRE(events[0].kind == PointerKind::Reset);

        // Re-arm and hold trigger again, then fail xrGetActionStateBoolean -> must emit Reset (not LeftUp).
        mock.hands[1].selectActive = true;
        mock.hands[1].select = false;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        (void)session.PollPointerEvents(events);

        mock.hands[1].select = true;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        count = session.PollPointerEvents(events);
        REQUIRE(count == 2);
        REQUIRE(events[1].kind == PointerKind::LeftDown);

        mock.getBooleanStateResult = XR_ERROR_RUNTIME_FAILURE;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        count = session.PollPointerEvents(events);
        REQUIRE(count == 1);
        REQUIRE(events[0].kind == PointerKind::Reset);

        // Queue overflow with non-Move Wheel events must reset the gesture and emit Reset.
        mock.getBooleanStateResult = XR_SUCCESS;
        mock.hands[1].select = false;
        mock.hands[1].scrollY = 1.0f;
        for (int frame = 0; frame < 270; ++frame)
        {
            mock.nextPredictedDisplayTime += 16'000'000;
            REQUIRE(session.StepOnce());
        }
        std::array<PointerEvent, 300> drained{};
        count = session.PollPointerEvents(drained);
        bool sawReset = false;
        for (size_t i = 0; i < count; ++i)
        {
            if (drained[i].kind == PointerKind::Reset)
                sawReset = true;
        }
        REQUIRE(sawReset);
        session.Shutdown();
    }

    // 2. Full-capacity layer limit reserves a cursor slot while interaction is active.
    {
        MockRuntime mock;
        mock.maxLayerCount = 2;
        mock.headPose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "monado", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        int32_t xrErr = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, xrErr, message));
        REQUIRE(session.PublishPacket(BuildTwoPanelPacket(0, 10, 20, 1.0f, 1.0f)));
        mock.hands[1].poseActive = true;
        mock.hands[1].pose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
        REQUIRE(session.StepOnce());
        // With maxLayerCount == 2 and interaction active: topmost panel (id 20) + 1 cursor = 2 layers.
        REQUIRE(mock.lastSubmittedQuads.size() == 2);
        REQUIRE(mock.lastSubmittedQuads[1].subImage.imageRect.extent.width == 32);
        REQUIRE(session.GetStatus().renderedCount == 1);
        std::array<PointerEvent, 16> events{};
        size_t count = session.PollPointerEvents(events);
        REQUIRE(count >= 1);
        REQUIRE(events[count - 1].id == 20);

        // Zero-alpha panel at position 1 must not consume the panel layer budget before opaque panel at position 2.
        REQUIRE(session.PublishPacket(BuildTwoPanelPacket(0, 10, 20, 0.0f, 1.0f)));
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedQuads.size() == 2);
        REQUIRE(session.GetStatus().renderedCount == 1);
        count = session.PollPointerEvents(events);
        REQUIRE(count >= 1);
        REQUIRE(events[count - 1].id == 20);

        // Generation change during frame (between sampling and endFrame) must drop stale sampled events!
        mock.hands[1].select = true;
        mock.onEndFrame = [&]() {
            int32_t err = 0;
            std::string msg;
            (void)session.SetInteractionEnabled(false, err, msg);
            (void)session.SetInteractionEnabled(true, err, msg);
        };
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        mock.onEndFrame = nullptr;
        count = session.PollPointerEvents(events);
        REQUIRE(count == 0);

        // Trigger press succeeds on accepted frame, then xrEndFrame fails on trigger release -> Reset (not LeftUp).
        mock.hands[1].select = false;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        (void)session.PollPointerEvents(events);

        mock.hands[1].select = true;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        (void)session.PollPointerEvents(events);

        mock.hands[1].select = false;
        mock.endFrameResult = XR_ERROR_RUNTIME_FAILURE;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(!session.StepOnce());
        count = session.PollPointerEvents(events);
        REQUIRE(count == 1);
        REQUIRE(events[0].kind == PointerKind::Reset);
        session.Shutdown();
    }

    // 3. Single-layer runtimes reject controller-pointer interaction cleanly while keeping panel rendering active.
    {
        MockRuntime mock;
        mock.maxLayerCount = 1;
        mock.headPose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "monado", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        int32_t xrErr = -1;
        std::string message;
        REQUIRE(!session.SetInteractionEnabled(true, xrErr, message));
        REQUIRE(xrErr == 0);
        REQUIRE(message.find("1 composition layer") != std::string::npos);

        REQUIRE(session.PublishPacket(BuildPacket(0, 10, 2, 1, 1.0f)));
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 1);
        REQUIRE(session.GetStatus().renderedCount == 1);
        session.Shutdown();
    }

    // 4. Nonfatal cursor swapchain creation failure keeps panels rendering but suppresses invisible pointer clicks.
    {
        MockRuntime mock;
        mock.maxLayerCount = 8;
        mock.headPose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "monado", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        REQUIRE(session.PublishPacket(BuildPacket(0, 10, 2, 1, 1.0f)));
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 1);

        int32_t xrErr = -1;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, xrErr, message));
        // Fail cursor swapchain creation nonfatally after the panel swapchain already exists.
        mock.createSwapchainResult = XR_ERROR_RUNTIME_FAILURE;
        mock.hands[1].poseActive = true;
        mock.hands[1].pose = {{0, 0, 0, 1}, {0.0f, 1.7f, 0.0f}};
        mock.hands[1].select = true;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 1);
        REQUIRE(session.GetStatus().status == OverlayStatus::Ok);
        REQUIRE(session.GetStatus().renderedCount == 1);
        std::array<PointerEvent, 16> events{};
        size_t count = session.PollPointerEvents(events);
        for (size_t i = 0; i < count; ++i)
            REQUIRE(events[i].kind != PointerKind::LeftDown && events[i].kind != PointerKind::Move);

        // Once cursor swapchain creation succeeds, cursor and beam render and pointer events resume normally.
        mock.createSwapchainResult = XR_SUCCESS;
        mock.hands[1].select = false;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        REQUIRE(mock.lastSubmittedLayerCount == 3);
        count = session.PollPointerEvents(events);
        REQUIRE(count >= 1);
        REQUIRE(events[count - 1].kind == PointerKind::Move);
        session.Shutdown();
    }

    // 5. Interleaving PublishPacket + SetInteractionEnabled(true) after a frame snapshots an older packet
    //    must reject stale-frame presses under the new interaction generation, while subsequent current-frame
    //    events on the replacement packet still work normally.
    {
        MockRuntime mock;
        mock.maxLayerCount = 8;
        mock.headPose = {{0, 0, 0, 1}, {0.0f, 1.5f, 0.0f}};
        mock.nextPredictedDisplayTime = 1'000'000'000;
        gMock = &mock;

        OverlaySession session(MakeMockLoader(), "wivrn", false);
        REQUIRE(session.Initialize().status == OverlayStatus::Ok);
        PushSessionState(XR_SESSION_STATE_READY);
        PushSessionState(XR_SESSION_STATE_FOCUSED);
        int32_t xrErr = 0;
        std::string message;
        REQUIRE(session.SetInteractionEnabled(true, xrErr, message));
        REQUIRE(session.PublishPacket(BuildPacket(0, 10, 2, 1, 1.0f)));
        mock.hands[1].poseActive = true;
        mock.hands[1].pose = {{0, 0, 0, 1}, {0.0f, 1.7f, 0.0f}};
        REQUIRE(session.StepOnce());
        std::array<PointerEvent, 16> events{};
        size_t count = session.PollPointerEvents(events);
        REQUIRE(count == 1);
        REQUIRE(events[0].id == 10);
        REQUIRE(events[0].kind == PointerKind::Move);

        // Simulate the desktop replacing the surface (even if reusing id 10 or rotating to id 11) and
        // re-enabling interaction AFTER RenderFrame snapshotted the old packet, BEFORE SampleInteraction runs.
        mock.hands[1].select = true;
        mock.onLocateSpace = [&]() {
            mock.onLocateSpace = nullptr;
            int32_t err = 0;
            std::string msg;
            REQUIRE(session.PublishPacket(BuildPacket(0, 11, 2, 1, 1.0f)));
            REQUIRE(session.SetInteractionEnabled(true, err, msg));
        };
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        count = session.PollPointerEvents(events);
        REQUIRE(count == 0);

        // The next frame snapshots the replacement packet (id 11) with the matching generation:
        // current-frame hover and trigger press must both be delivered cleanly.
        mock.hands[1].select = false;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        count = session.PollPointerEvents(events);
        REQUIRE(count == 1);
        REQUIRE(events[0].id == 11);
        REQUIRE(events[0].kind == PointerKind::Move);

        mock.hands[1].select = true;
        mock.nextPredictedDisplayTime += 16'000'000;
        REQUIRE(session.StepOnce());
        count = session.PollPointerEvents(events);
        REQUIRE(count >= 1);
        bool sawReplacementPress = false;
        for (size_t i = 0; i < count; ++i)
        {
            REQUIRE(events[i].id == 11);
            if (events[i].kind == PointerKind::LeftDown)
                sawReplacementPress = true;
        }
        REQUIRE(sawReplacementPress);
        session.Shutdown();
    }
}

} // namespace

int main()
{
    TestReleaseOnFirstReplacementFrameRearmsFreshPress();
    TestReplacingUnrelatedSurfacePreservesStagedPress();
    TestProbeContracts();
    TestOverlaySessionLifecycleAndBgraSwizzle();
    TestVulkanEnable1Fallback();
    TestVulkanApiVersionNegotiation();
    TestUnormSrgbConversionAndNonCoherentFlush();
    TestReferenceSpaceChangeTimingPoseInvalidationAndOriginGate();
    TestPostWaitStagingFailureRecoveryAndUploadErrors();
    TestInFlightUploadWaitFailureSafety();
    TestControllerPointerInteractionAndCursorQuad();
    TestVrControllerShortcutButtons();
    TestControllerBeamLifecycleAndBudgets();
    TestStereoControllerBeamVisibilityAtEyeLevel();
    TestControllerBeamsNeverDisplaceAdvertisedPanels();
    TestOptionalBeamFailureRetainsVisibleCursorInteraction();
    TestBeamGpuFailurePreservesInFlightResources();
    TestInteractionGracefulDegradationAndCursorUploadFailureSafety();
    TestInteractionEdgeCasesOverflowUnreadableAlphaAndLayerLimit();
    std::cout << "All LinuxOpenXrOverlay tests passed.\n";
    return 0;
}
