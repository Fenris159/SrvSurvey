// Includes the implementation to exercise loader/session dispatch against a
// fake runtime. D3D11 pixel uploads use the Windows software (WARP) device, not
// a headset.
#include "../Layer.cpp"
#include <iostream>
#include <stdexcept>

namespace
{
void Require(bool condition, const char *message)
{
    if (!condition)
        throw std::runtime_error(message);
}
ID3D11Device *testDevice = nullptr;
Session *uploadOwner = nullptr;
bool omitProc = false, advancedChain = false, timeoutNext = false, formatSupported = true;
uint32_t destroyedInstances = 0, destroyedTextures = 0, locateCount = 0, endCount = 0;
uint32_t submittedLayers = 0;
std::vector<XrCompositionLayerQuad> submittedQuads;
uint32_t acquiredImages = 0, releasedImages = 0;
uint32_t failBeamStage = 0;
XrCompositionLayerFlags submittedFlags = 0;
XrSwapchain submittedSwapchain = XR_NULL_HANDLE;
XrPosef submittedPose{};
XrPosef headPose{{0, 0, 0, 1}, {1, 2, 3}};
std::optional<XrPosef> aimPoseOverride;
std::map<XrSwapchain, std::array<uint8_t, 4>> uploadedPixels;
const XrFrameEndInfo *lastInfo = nullptr;
std::optional<XrEventDataSessionStateChanged> pendingSessionState;
XrApiLayerNextInfo tail{};
struct TestTexture
{
    ID3D11Texture2D *texture = nullptr;
};

#include "InputTestRuntime.h"

XrResult XRAPI_CALL Success()
{
    return XR_SUCCESS;
}
XrResult XRAPI_CALL PollEvent(XrInstance, XrEventDataBuffer *output)
{
    if (!pendingSessionState)
        return XR_EVENT_UNAVAILABLE;
    std::memcpy(output, &*pendingSessionState, sizeof(XrEventDataSessionStateChanged));
    pendingSessionState.reset();
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Create(const XrInstanceCreateInfo *, const XrApiLayerCreateInfo *info, XrInstance *output)
{
    advancedChain = info->nextInfo == &tail;
    *output = reinterpret_cast<XrInstance>(uintptr_t(1));
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Destroy(XrInstance)
{
    ++destroyedInstances;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Properties(XrInstance, XrInstanceProperties *output)
{
    std::copy_n("VirtualDesktopXR", sizeof("VirtualDesktopXR"), output->runtimeName);
    return XR_SUCCESS;
}
XrResult XRAPI_CALL CreateSession(XrInstance, const XrSessionCreateInfo *, XrSession *output)
{
    *output = reinterpret_cast<XrSession>(uintptr_t(2));
    return XR_SUCCESS;
}
XrResult XRAPI_CALL DestroySession(XrSession)
{
    return XR_SUCCESS;
}
XrResult XRAPI_CALL CreateSpace(XrSession, const XrReferenceSpaceCreateInfo *info, XrSpace *output)
{
    *output = reinterpret_cast<XrSpace>(uintptr_t(info->referenceSpaceType));
    return XR_SUCCESS;
}
XrResult XRAPI_CALL DestroySpace(XrSpace)
{
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Locate(XrSpace space, XrSpace, XrTime, XrSpaceLocation *output)
{
    ++locateCount;
    output->locationFlags = XR_SPACE_LOCATION_ORIENTATION_VALID_BIT | XR_SPACE_LOCATION_POSITION_VALID_BIT;
    output->pose = (reinterpret_cast<uintptr_t>(space) >= 1000 && aimPoseOverride) ? *aimPoseOverride : headPose;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL LocateViews(XrSession, const XrViewLocateInfo *, XrViewState *state, uint32_t capacity,
                                uint32_t *count, XrView *views)
{
    *count = 2;
    state->viewStateFlags = XR_VIEW_STATE_POSITION_VALID_BIT | XR_VIEW_STATE_ORIENTATION_VALID_BIT;
    if (capacity >= 2 && views)
    {
        StereoEyes eyes = MakeStereoEyes(PointerPose(headPose));
        views[0].pose = {headPose.orientation, {eyes.left.x, eyes.left.y, eyes.left.z}};
        views[1].pose = {headPose.orientation, {eyes.right.x, eyes.right.y, eyes.right.z}};
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Formats(XrSession, uint32_t capacity, uint32_t *count, int64_t *output)
{
    *count = 1;
    if (capacity)
        *output = formatSupported ? DXGI_FORMAT_R8G8B8A8_UNORM_SRGB : DXGI_FORMAT_B8G8R8A8_UNORM;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL CreateTexture(XrSession, const XrSwapchainCreateInfo *info, XrSwapchain *output)
{
    auto texture = std::make_unique<TestTexture>();
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = info->width;
    desc.Height = info->height;
    desc.MipLevels = desc.ArraySize = 1;
    desc.Format = static_cast<DXGI_FORMAT>(info->format);
    desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_DEFAULT;
    desc.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    Require(SUCCEEDED(testDevice->CreateTexture2D(&desc, nullptr, &texture->texture)),
            "Create software swapchain texture");
    *output = reinterpret_cast<XrSwapchain>(texture.release());
    return XR_SUCCESS;
}
XrResult XRAPI_CALL DestroyTexture(XrSwapchain handle)
{
    Require(!uploadOwner || !uploadOwner->uploadsPending, "Complete GPU uploads before destroying a swapchain");
    auto *texture = reinterpret_cast<TestTexture *>(handle);
    texture->texture->Release();
    delete texture;
    ++destroyedTextures;
    return XR_SUCCESS;
}
bool FailBeamCall(XrSwapchain handle, uint32_t stage)
{
    D3D11_TEXTURE2D_DESC desc{};
    reinterpret_cast<TestTexture *>(handle)->texture->GetDesc(&desc);
    if (failBeamStage == stage && desc.Height == 128)
    {
        failBeamStage = 0;
        return true;
    }
    return false;
}
XrResult XRAPI_CALL Images(XrSwapchain handle, uint32_t capacity, uint32_t *count, XrSwapchainImageBaseHeader *output)
{
    if (FailBeamCall(handle, 1))
        return XR_ERROR_RUNTIME_FAILURE;
    *count = 1;
    if (capacity)
        reinterpret_cast<XrSwapchainImageD3D11KHR *>(output)->texture =
            reinterpret_cast<TestTexture *>(handle)->texture;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Acquire(XrSwapchain, const XrSwapchainImageAcquireInfo *, uint32_t *index)
{
    ++acquiredImages;
    *index = 0;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Wait(XrSwapchain handle, const XrSwapchainImageWaitInfo *)
{
    if (FailBeamCall(handle, 2))
        return XR_ERROR_RUNTIME_FAILURE;
    if (timeoutNext)
    {
        timeoutNext = false;
        return XR_TIMEOUT_EXPIRED;
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL Release(XrSwapchain handle, const XrSwapchainImageReleaseInfo *)
{
    if (FailBeamCall(handle, 3))
        return XR_ERROR_RUNTIME_FAILURE;
    ++releasedImages;
    auto *texture = reinterpret_cast<TestTexture *>(handle);
    D3D11_TEXTURE2D_DESC desc{};
    texture->texture->GetDesc(&desc);
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    desc.BindFlags = 0;
    ID3D11Texture2D *staging = nullptr;
    Require(SUCCEEDED(testDevice->CreateTexture2D(&desc, nullptr, &staging)), "Create staging readback");
    ID3D11DeviceContext *context = nullptr;
    testDevice->GetImmediateContext(&context);
    context->CopyResource(staging, texture->texture);
    D3D11_MAPPED_SUBRESOURCE mapped{};
    Require(SUCCEEDED(context->Map(staging, 0, D3D11_MAP_READ, 0, &mapped)), "Read uploaded pixels");
    const auto *pixel = static_cast<const uint8_t *>(mapped.pData);
    if (desc.Width == 32 && desc.Height == 32)
    {
        const auto *center = pixel + 16 * mapped.RowPitch + 16 * 4;
        Require(desc.Width == 32 && center[0] == 32 && center[1] == 200 && center[3] == 255 && pixel[3] == 0,
                "Upload visible cyan cursor with transparent corners");
    }
    else if (desc.Width == 32 && desc.Height == 128)
    {
        const auto *center = pixel + 64 * mapped.RowPitch + 16 * 4;
        Require(center[2] == 255 && center[3] == 230 && pixel[3] == 0,
                "Upload a translucent beam with transparent edges");
    }
    else
        std::copy_n(pixel, 4, uploadedPixels[handle].begin());
    context->Unmap(staging, 0);
    staging->Release();
    context->Release();
    return XR_SUCCESS;
}
XrResult XRAPI_CALL EndFrame(XrSession, const XrFrameEndInfo *info)
{
    ++endCount;
    lastInfo = info;
    submittedLayers = info->layerCount;
    submittedQuads.clear();
    for (uint32_t index = 0; index < info->layerCount; ++index)
        if (info->layers[index]->type == XR_TYPE_COMPOSITION_LAYER_QUAD)
            submittedQuads.push_back(*reinterpret_cast<const XrCompositionLayerQuad *>(info->layers[index]));
    if (info->layerCount == 2)
    {
        const auto *quad = reinterpret_cast<const XrCompositionLayerQuad *>(info->layers[1]);
        Require(quad->type == XR_TYPE_COMPOSITION_LAYER_QUAD, "Append a quad after game layers");
        submittedFlags = quad->layerFlags;
        submittedSwapchain = quad->subImage.swapchain;
        submittedPose = quad->pose;
    }
    return XR_SUCCESS;
}
XrResult XRAPI_CALL GetProc(XrInstance, const char *name, PFN_xrVoidFunction *output)
{
    if (omitProc && std::strcmp(name, "xrCreateSession") == 0)
        return XR_ERROR_FUNCTION_UNSUPPORTED;
#define PROC(api, function)                                                                                            \
    if (std::strcmp(name, api) == 0)                                                                                   \
    {                                                                                                                  \
        *output = reinterpret_cast<PFN_xrVoidFunction>(function);                                                      \
        return XR_SUCCESS;                                                                                             \
    }
    PROC("xrStringToPath", InputPath)
    PROC("xrPollEvent", PollEvent)
    PROC("xrCreateActionSet", InputCreateSet)
    PROC("xrDestroyActionSet", InputDestroySet)
    PROC("xrCreateAction", InputCreateAction)
    PROC("xrSuggestInteractionProfileBindings", InputSuggest)
    PROC("xrAttachSessionActionSets", InputAttach)
    PROC("xrSyncActions", InputSync)
    PROC("xrCreateActionSpace", InputSpace)
    PROC("xrGetActionStatePose", InputPose)
    PROC("xrGetActionStateBoolean", InputBoolean)
    PROC("xrGetActionStateVector2f", InputVector)
    PROC("xrDestroyInstance", Destroy)
    PROC("xrGetInstanceProperties", Properties)
    PROC("xrCreateSession", CreateSession)
    PROC("xrDestroySession", DestroySession)
    PROC("xrCreateReferenceSpace", CreateSpace)
    PROC("xrDestroySpace", DestroySpace)
    PROC("xrLocateSpace", Locate)
    PROC("xrLocateViews", LocateViews)
    PROC("xrEnumerateSwapchainFormats", Formats)
    PROC("xrCreateSwapchain", CreateTexture)
    PROC("xrDestroySwapchain", DestroyTexture)
    PROC("xrEnumerateSwapchainImages", Images)
    PROC("xrAcquireSwapchainImage", Acquire)
    PROC("xrWaitSwapchainImage", Wait)
    PROC("xrReleaseSwapchainImage", Release)
    PROC("xrEndFrame", EndFrame)
#undef PROC
    *output = reinterpret_cast<PFN_xrVoidFunction>(Success);
    return XR_SUCCESS;
}
struct TestPanel
{
    uint64_t id = 1;
    uint32_t width = 1;
    float alpha = 0.5f;
    uint8_t red = 255;
};
void WritePacket(const std::wstring &path, uint32_t sequence, std::initializer_list<TestPanel> panels = {TestPanel{}},
                 int64_t timestamp = Now(), uint32_t originRevision = 0)
{
    std::vector<uint8_t> bytes(sizeof(Header) + panels.size() * sizeof(Descriptor));
    Header header{};
    header.magic = Magic;
    header.version = Version;
    header.sequence = sequence;
    header.timestamp = timestamp;
    header.count = static_cast<uint32_t>(panels.size());
    header.originRevision = originRevision;
    uint32_t index = 0;
    for (const auto &panel : panels)
    {
        Descriptor d{};
        d.id = panel.id;
        d.width = panel.width;
        d.height = 1;
        d.offset = static_cast<uint32_t>(bytes.size());
        d.length = panel.width * 4;
        d.widthMeters = d.heightMeters = 1;
        d.position[2] = -2;
        d.orientation[3] = 1;
        d.alpha = panel.alpha;
        bytes.resize(bytes.size() + d.length);
        std::memcpy(bytes.data() + sizeof(Header) + index++ * sizeof(Descriptor), &d, sizeof(d));
        for (uint32_t offset = 0; offset < d.length; offset += 4)
        {
            uint8_t pixels[] = {panel.red, 128, 64, 255};
            std::memcpy(bytes.data() + d.offset + offset, pixels, sizeof(pixels));
        }
    }
    header.length = static_cast<uint32_t>(bytes.size());
    std::memcpy(bytes.data(), &header, sizeof(header));
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
                              OPEN_ALWAYS, 0, nullptr);
    Require(file != INVALID_HANDLE_VALUE, "Open test mailbox");
    LARGE_INTEGER size{};
    GetFileSizeEx(file, &size);
    if (size.QuadPart != Capacity)
    {
        size.QuadPart = Capacity;
        SetFilePointerEx(file, size, nullptr, FILE_BEGIN);
        Require(SetEndOfFile(file), "Size mailbox");
    }
    size.QuadPart = 0;
    SetFilePointerEx(file, size, nullptr, FILE_BEGIN);
    DWORD written = 0;
    Require(WriteFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &written, nullptr), "Publish fixture");
    CloseHandle(file);
}

void TestTextureReuse(Session &session, const XrFrameEndInfo &frame, const std::wstring &path)
{
    uint32_t uploads = acquiredImages;
    XrSwapchain first = session.textures.at(1).handle;
    const uint8_t *buffer = session.textures.at(1).pixels.data();
    Require(uploadedPixels.at(first) == std::array<uint8_t, 4>{255, 128, 64, 127},
            "Preserve straight sRGB, scale only alpha");
    WritePacket(path, 16);
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == uploads && releasedImages == uploads,
            "Keep-alive republish reuses identical panel pixels without "
            "acquiring a swapchain image");
    session.maximumLayers = 3;
    WritePacket(path, 18, {{}, {.id = 2, .red = 100}});
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == ++uploads && submittedLayers == 3, "Adding a second panel uploads only its own texture");
    WritePacket(path, 20, {{}, {.id = 2, .red = 99}});
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == ++uploads && uploadedPixels.at(session.textures.at(2).handle)[0] == 99,
            "Changing one panel uploads only its texture and delivers new pixels");
    WritePacket(path, 22, {{.alpha = 0.25f}, {.id = 2, .red = 99}});
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == ++uploads && uploadedPixels.at(first)[3] == 63,
            "Opacity changes still update uploaded alpha");
    Require(session.textures.at(1).pixels.data() == buffer, "Reuse the panel's staging allocation across uploads");
    WritePacket(path, 24, {{.width = 2, .alpha = 0.25f}, {.id = 2, .red = 99}});
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == ++uploads && session.textures.at(1).width == 2,
            "Dimension changes replace the swapchain and upload the resized panel");
    WritePacket(path, 26);
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == ++uploads && session.textures.size() == 1, "Restore the primary panel after resizing");
    timeoutNext = true;
    WritePacket(path, 28, {{.red = 35}});
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == ++uploads && releasedImages == uploads - 1 && session.textures.at(1).acquired,
            "Changed pixels keep a timed-out acquired image pending");
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == uploads && releasedImages == uploads &&
                uploadedPixels.at(session.textures.at(1).handle)[0] == 35,
            "Retry a changed upload on the same image after a timeout");
    timeoutNext = true;
    WritePacket(path, 30);
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == ++uploads && releasedImages == uploads - 1, "Acquire the next changed upload");
    WritePacket(path, 32, {{.red = 35}});
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == uploads && releasedImages == uploads && !session.textures.at(1).acquired,
            "Even reverted pixels must finish and release an already acquired image");
    WritePacket(path, 34, {{.alpha = 1}});
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == ++uploads && uploadedPixels.at(session.textures.at(1).handle)[3] == 255,
            "Full-opacity content uploads without altering alpha");
    WritePacket(path, 36, {{.alpha = 1}});
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == uploads, "Full-opacity identical republishes also reuse the texture");
    WritePacket(path, 38);
    LayerEndFrame(session.handle, &frame);
    Require(acquiredImages == ++uploads, "Restore opacity after cache regression tests");
    session.maximumLayers = 2;
    WritePacket(path, 44, {{.id = 1, .red = 10}, {.id = 2, .red = 200}});
    LayerEndFrame(session.handle, &frame);
    Require(submittedLayers == 2 && session.textures.contains(2) &&
                submittedSwapchain == session.textures.at(2).handle,
            "Preserve the last (topmost controls) panel when the composition layer budget is tight");
    WritePacket(path, 46);
    LayerEndFrame(session.handle, &frame);
    Require(session.textures.size() == 1 && session.textures.contains(1),
            "Restore single-panel state after tight-budget test");
}

XrQuaternionf HeadOrientation(float yaw, float pitch, float roll)
{
    return Multiply(
        Multiply({0, std::sin(yaw / 2), 0, std::cos(yaw / 2)}, {std::sin(pitch / 2), 0, 0, std::cos(pitch / 2)}),
        {0, 0, std::sin(roll / 2), std::cos(roll / 2)});
}
void RequireHeading(float yaw)
{
    Require(std::abs(submittedPose.position.x - (1 - 2 * std::sin(yaw))) < 0.0001f &&
                std::abs(submittedPose.position.y - 2) < 0.0001f &&
                std::abs(submittedPose.position.z - (3 - 2 * std::cos(yaw))) < 0.0001f &&
                std::abs(submittedPose.orientation.x) < 0.0001f && std::abs(submittedPose.orientation.z) < 0.0001f &&
                std::abs(submittedPose.orientation.y - std::sin(yaw / 2)) < 0.0001f &&
                std::abs(submittedPose.orientation.w - std::cos(yaw / 2)) < 0.0001f,
            "Keep captured heading and position while discarding head pitch and "
            "roll");
}
} // namespace

void TestHeadPlacementTelemetry(const std::wstring &path)
{
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE,
                             nullptr, OPEN_EXISTING, 0, nullptr);
    Require(file != INVALID_HANDLE_VALUE, "Open pose telemetry fixture");
    HANDLE mapping = CreateFileMappingW(file, nullptr, PAGE_READWRITE, 0, 0, nullptr);
    Require(mapping != nullptr, "Map pose telemetry fixture");
    auto *header = static_cast<Header *>(MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(Header)));
    Require(header != nullptr, "View pose telemetry fixture");
    Mailbox writer(path);
    Require(writer.Open(), "Open native pose writer");
    header->poseRequestTimestamp = 100000;
    Require(writer.WantsHeadPose(100000) && writer.WantsHeadPose(101000) && !writer.WantsHeadPose(101001) &&
            !writer.WantsHeadPose(99999), "Only service a recent pose request");
    XrPosef anchor{{0, 0, 0, 1}, {1, 2, 3}};
    XrPosef head{HeadOrientation(1.57079632679f, 0.3f, -0.2f), {2, 3, 3}};
    writer.ReportHeadPose(head, anchor, 3, 100000);
    Require(header->poseTimestamp == 100000 && !(header->poseSequence & 1) && header->poseOriginRevision == 3,
            "Publish a complete pose sample in the current origin");
    Require(std::abs(header->headPosition[0] - 1) < 0.001f && std::abs(header->headPosition[1] - 1) < 0.001f &&
            std::abs(header->headPosition[2]) < 0.001f && std::abs(header->headYaw - 1.57079632679f) < 0.001f,
            "Report current heading and translation relative to the unchanged overlay anchor");
    anchor.orientation = HeadOrientation(1.57079632679f, 0, 0);
    head = {HeadOrientation(2.4f, 0, 0), {2, 2, 3}};
    header->poseSequence = 3; // Recover a writer interrupted during its previous sample.
    writer.ReportHeadPose(head, anchor, 3, 100000);
    Require(!(header->poseSequence & 1) && std::abs(header->headPosition[0]) < 0.001f &&
            std::abs(header->headPosition[2] - 1) < 0.001f &&
            std::abs(header->headYaw - 0.8292036732f) < 0.001f,
            "Express translated head poses in a rotated anchor");
    writer.ClearHeadPose();
    Require(header->poseTimestamp == 0, "Invalidate pose telemetry on tracking loss");
    header->poseRequestTimestamp = 0;
    UnmapViewOfFile(header);
    CloseHandle(mapping);
    CloseHandle(file);
}

#include "EdvrInputTests.h"

int main()
{
    try
    {
        XrNegotiateLoaderInfo loader{XR_LOADER_INTERFACE_STRUCT_LOADER_INFO,
                                     XR_LOADER_INFO_STRUCT_VERSION,
                                     sizeof(XrNegotiateLoaderInfo),
                                     1,
                                     1,
                                     XR_MAKE_VERSION(1, 0, 0),
                                     XR_CURRENT_API_VERSION};
        XrNegotiateApiLayerRequest request{XR_LOADER_INTERFACE_STRUCT_API_LAYER_REQUEST,
                                           XR_API_LAYER_INFO_STRUCT_VERSION, sizeof(XrNegotiateApiLayerRequest)};
        Require(xrNegotiateLoaderApiLayerInterface(&loader, LayerName, &request) == XR_SUCCESS,
                "Negotiate loader interface");
        Require(xrNegotiateLoaderApiLayerInterface(&loader, "wrong", &request) == XR_ERROR_INITIALIZATION_FAILED,
                "Reject wrong layer");
        XrApiLayerNextInfo next{XR_LOADER_INTERFACE_STRUCT_API_LAYER_NEXT_INFO, XR_API_LAYER_NEXT_INFO_STRUCT_VERSION,
                                sizeof(XrApiLayerNextInfo)};
        std::copy_n(LayerName, std::strlen(LayerName) + 1, next.layerName);
        next.nextGetInstanceProcAddr = GetProc;
        next.nextCreateApiLayerInstance = Create;
        next.next = &tail;
        XrApiLayerCreateInfo layer{XR_LOADER_INTERFACE_STRUCT_API_LAYER_CREATE_INFO,
                                   XR_API_LAYER_CREATE_INFO_STRUCT_VERSION, sizeof(XrApiLayerCreateInfo)};
        layer.nextInfo = &next;
        XrInstanceCreateInfo createInfo{XR_TYPE_INSTANCE_CREATE_INFO};
        std::copy_n("Elite Dangerous (EDVR)", sizeof("Elite Dangerous (EDVR)"), createInfo.applicationInfo.applicationName);
        std::copy_n("EDVR", sizeof("EDVR"), createInfo.applicationInfo.engineName);
        XrInstance instanceHandle{};
        omitProc = true;
        Require(LayerCreateApiLayerInstance(&createInfo, &layer, &instanceHandle) == XR_ERROR_INITIALIZATION_FAILED,
                "Fail bad dispatch");
        Require(destroyedInstances == 1 && instanceHandle == XR_NULL_HANDLE,
                "Release downstream instance on layer init failure");
        omitProc = false;
        Require(LayerCreateApiLayerInstance(&createInfo, &layer, &instanceHandle) == XR_SUCCESS && advancedChain,
                "Advance copied loader chain");
        Require(layer.nextInfo == &next, "Preserve caller chain");
        auto instance = FindInstance(instanceHandle);
        Require(instance && instance->vdxr, "Detect actual VDXR runtime");
        XrSessionCreateInfo sessionInfo{XR_TYPE_SESSION_CREATE_INFO};
        XrSession sessionHandle{};
        Require(LayerCreateSession(instanceHandle, &sessionInfo, &sessionHandle) == XR_SUCCESS,
                "Track created session");
        Require(LayerDestroySession(sessionHandle) == XR_SUCCESS, "Destroy passthrough session");

        UINT levelCount = 0;
        (void)levelCount;
        Require(SUCCEEDED(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_WARP, nullptr, 0, nullptr, 0, D3D11_SDK_VERSION,
                                            &testDevice, nullptr, nullptr)),
                "Create D3D11 WARP device");
        wchar_t directory[MAX_PATH]{};
        GetTempPathW(MAX_PATH, directory);
        std::wstring path =
            std::wstring(directory) + L"SrvSurvey-OpenXR-" + std::to_wstring(GetCurrentProcessId()) + L".bin";
        WritePacket(path, 2);
        auto session = std::make_shared<Session>(path);
        uploadOwner = session.get();
        session->handle = reinterpret_cast<XrSession>(uintptr_t(3));
        session->instance = instance;
        instance->elite = true;
        session->device = testDevice;
        testDevice->AddRef();
        testDevice->GetImmediateContext(&session->context);
        session->running = true;
        session->shouldRender = true;
        session->maximumLayers = 2;
        headPose.orientation = HeadOrientation(0, 0.4f, -0.3f);
        sessions.emplace(session->handle, session);
        XrCompositionLayerProjection game{XR_TYPE_COMPOSITION_LAYER_PROJECTION};
        const XrCompositionLayerBaseHeader *gameLayers[] = {
            reinterpret_cast<const XrCompositionLayerBaseHeader *>(&game)};
        XrFrameEndInfo frame{XR_TYPE_FRAME_END_INFO};
        frame.displayTime = 1;
        frame.layerCount = 1;
        frame.layers = gameLayers;
        timeoutNext = true;
        Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 1,
                "Timeout defers upload without blocking game");
        Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 2,
                "Retry acquired image and append panel");
        Require(session->uploadsPending, "Defer GPU completion waits until resource retirement");
        Require((submittedFlags & XR_COMPOSITION_LAYER_UNPREMULTIPLIED_ALPHA_BIT) != 0,
                "Correct straight-alpha composition flag");
        Require(submittedPose.position.x == 1 && submittedPose.position.y == 2 && submittedPose.position.z == 1,
                "Anchor calibration to captured headset pose");
        Require(frame.layerCount == 1 && frame.layers == gameLayers, "Never mutate game's frame info");
        Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && locateCount == 1,
                "Reuse unchanged textures and anchor");
        RequireHeading(0);
        TestTextureReuse(*session, frame, path);
        WritePacket(path, 3); // Odd sequence simulates a writer in flight.
        Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && lastInfo == &frame,
                "Pass through torn snapshot");
        WritePacket(path, 4);
        session->shouldRender = false;
        Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && lastInfo == &frame,
                "Respect shouldRender=false");
        session->shouldRender = true;
        session->pendingSpaceChange = 10;
        headPose.orientation = HeadOrientation(0.7f, 0.5f, -0.2f);
        frame.displayTime = 9;
        LayerEndFrame(session->handle, &frame);
        Require(locateCount == 1, "Do not recenter on transient suppression or before space change time");
        RequireHeading(0);
        frame.displayTime = 10;
        LayerEndFrame(session->handle, &frame);
        Require(locateCount == 2, "Recenter when reference-space change takes effect");
        RequireHeading(0.7f);
        headPose.orientation = HeadOrientation(-0.8f, -0.6f, 0.4f);
        WritePacket(path, 40, {TestPanel{}}, Now(), 1);
        LayerEndFrame(session->handle, &frame);
        Require(locateCount == 3, "Capture a new heading after the desktop resets the origin");
        RequireHeading(-0.8f);
        headPose.orientation = {0, 0, 0, 1};
        WritePacket(path, 42);
        LayerEndFrame(session->handle, &frame);
        RequireHeading(0);
        TestHeadPlacementTelemetry(path);
        WritePacket(path, 6, {TestPanel{}}, Now() - 3000);
        Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && lastInfo == &frame,
                "Expire abandoned overlay packets");
        uint32_t beforeRemoval = destroyedTextures;
        WritePacket(path, 8, {});
        LayerEndFrame(session->handle, &frame);
        Require(destroyedTextures == beforeRemoval + 1 && submittedLayers == 1, "Remove stale overlay resources");
        Require(!session->uploadsPending, "Wait for GPU completion when retiring a panel");
        WritePacket(path, 10);
        {
            InputFixture input(path);
            session->maximumLayers = 3;
            TestBindings(*session, input);
            input.Enable(true);
            XrActiveActionSet appSet{reinterpret_cast<XrActionSet>(uintptr_t(77)), XR_NULL_PATH};
            XrActionsSyncInfo sync{XR_TYPE_ACTIONS_SYNC_INFO};
            sync.countActiveActionSets = 1;
            sync.activeActionSets = &appSet;
            LayerSyncActions(session->handle, &sync);
            Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 3,
                    "Compose cursor above panel while preserving game projection");
            {
                HANDLE mailboxFile = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE,
                                                 nullptr, OPEN_EXISTING, 0, nullptr);
                Require(mailboxFile != INVALID_HANDLE_VALUE, "Open mailbox to verify reported layer budget");
                Header reported{};
                DWORD readBytes = 0;
                Require(ReadFile(mailboxFile, &reported, sizeof(reported), &readBytes, nullptr) &&
                            readBytes == sizeof(reported),
                        "Read reported mailbox header");
                CloseHandle(mailboxFile);
                Require(reported.availableLayersEncoded == 3u,
                        "Report available overlay layers above the game's submitted layer");
            }
            aimPoseOverride = XrPosef{{0, 0, 0, 1}, {1.0f, 1.8f, 3.0f}};
            session->maximumLayers = 4;
            Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 4 &&
                        submittedQuads.size() == 3 && submittedQuads[1].subImage.imageRect.extent.height == 128 &&
                        std::abs(submittedQuads[1].size.width - 0.006f) < 0.00001f,
                    "An available decoration slot adds the tracked controller beam without replacing the reticle");
            session->maximumLayers = 5;
            Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 5 &&
                        submittedQuads.size() == 4 && submittedQuads[2].subImage.imageRect.extent.height == 128 &&
                        submittedQuads.back().subImage.imageRect.extent.height == 32,
                    "Both tracked hands get beams when the compositor has capacity");
            for (uint32_t stage : {1u, 2u, 3u})
            {
                Require(session->CompleteUploads() == XR_SUCCESS, "Complete prior beam uploads");
                for (auto &texture : session->beamTextures)
                {
                    if (texture.handle)
                        Require(DestroyTexture(texture.handle) == XR_SUCCESS, "Arrange fresh beam upload");
                    texture = {};
                }
                uint32_t beforeRetirement = destroyedTextures;
                failBeamStage = stage;
                Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 4 &&
                            destroyedTextures == beforeRetirement + 1 && !session->failed,
                        "A failed beam retires safely while the other guide and cursor still render");
                Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 5,
                        "A fresh beam swapchain recovers on the next frame after a transient upload error");
            }
            // Eye-level centerline aiming splits into per-eye stereo quads so neither eye back-face culls the guide.
            aimPoseOverride = XrPosef{{0, 0, 0, 1}, {1.02f, 2.0f, 2.5f}};
            session->maximumLayers = 7;
            Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 7 &&
                        submittedQuads.size() == 6 && submittedQuads[1].eyeVisibility == XR_EYE_VISIBILITY_LEFT &&
                        submittedQuads[2].eyeVisibility == XR_EYE_VISIBILITY_RIGHT &&
                        submittedQuads[1].subImage.swapchain == submittedQuads[2].subImage.swapchain &&
                        submittedQuads.back().subImage.imageRect.extent.height == 32,
                    "Eye-level centerline beams submit per-eye stereo quads sharing one swapchain per hand");
            {
                auto checkEyeFacing = [](const XrCompositionLayerQuad &quad, Point3 eyePos) {
                    Point3 normal = Rotate({quad.pose.orientation.x, quad.pose.orientation.y, quad.pose.orientation.z,
                                            quad.pose.orientation.w},
                                           {0, 0, 1});
                    Point3 toEye{eyePos.x - quad.pose.position.x, eyePos.y - quad.pose.position.y,
                                 eyePos.z - quad.pose.position.z};
                    return BeamDot(normal, toEye) > 0.005f;
                };
                Require(checkEyeFacing(submittedQuads[1], {0.968f, 2.0f, 3.0f}) &&
                            checkEyeFacing(submittedQuads[2], {1.032f, 2.0f, 3.0f}),
                        "Per-eye Windows beam quads face their respective stereo eyes");
            }
            session->maximumLayers = 4;
            Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 3 &&
                        submittedQuads.size() == 2 && submittedQuads.back().subImage.imageRect.extent.height == 32,
                    "Single-slot tight budget omits eye-level centerline beams rather than emitting a monocular quad");
            aimPoseOverride.reset();
            WritePacket(path, 70, {{.id = 1}, {.id = 2}});
            session->maximumLayers = 4;
            Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 4 &&
                        submittedQuads[0].subImage.imageRect.extent.width == 1 &&
                        submittedQuads[1].subImage.imageRect.extent.width == 1 &&
                        submittedQuads.back().subImage.imageRect.extent.height == 32,
                    "Two advertised panels and the reticle outrank optional beams under a tight layer budget");
            WritePacket(path, 72);
            session->maximumLayers = 3;
            uint32_t start = input.header->eventCount;
            controllerButtons = 1;
            LayerSyncActions(session->handle, &sync);
            LayerEndFrame(session->handle, &frame);
            Require(input.Has(start, PointerKind::LeftDown), "Return controller click through native mailbox");
            start = input.header->eventCount;
            input.Enable(false);
            LayerSyncActions(session->handle, &sync);
            LayerEndFrame(session->handle, &frame);
            Require(input.Has(start, PointerKind::Reset) && submittedLayers == 2,
                    "Disabling mode cancels held click and removes cursor");
            controllerButtons = 0;
            input.Enable(true);
            LayerSyncActions(session->handle, &sync);
            Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 3 &&
                        synchronizedSets.size() == 3,
                    "Re-enable application-driven controller interaction before dropping layer capacity");
            controllerButtons = 1;
            LayerSyncActions(session->handle, &sync);
            LayerEndFrame(session->handle, &frame);
            start = input.header->eventCount;
            const XrCompositionLayerBaseHeader *twoGameLayers[] = {gameLayers[0], gameLayers[0]};
            XrFrameEndInfo tightFrame = frame;
            tightFrame.layerCount = 2;
            tightFrame.layers = twoGameLayers;
            Require(LayerEndFrame(session->handle, &tightFrame) == XR_SUCCESS && submittedLayers == 3 &&
                        input.Has(start, PointerKind::Reset),
                    "Dropping to one free overlay slot resets pointer input and keeps the panel visible without cursor");
            Require(LayerSyncActions(session->handle, &sync) == XR_SUCCESS && synchronizedSets.size() == 1 &&
                        synchronizedSets[0].actionSet == appSet.actionSet,
                    "Layer budget drop releases overlay action sets so game bindings are not stolen");
            controllerButtons = 0;
            Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 2,
                    "Restoring one game layer restores two free overlay slots");
            Require(LayerSyncActions(session->handle, &sync) == XR_SUCCESS && synchronizedSets.size() == 3,
                    "Restored layer budget reactivates overlay action sets");
            Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && submittedLayers == 3,
                    "Restored layer budget renders the controller cursor again");
            input.Enable(false);
            LayerSyncActions(session->handle, &sync);
            session->input->Clear();
            --instance->inputSessions;
            // A rejected augmentation must preserve the application's original suggestion.
            EnsureInput(*instance, true);
            XrActionSuggestedBinding gameBinding{reinterpret_cast<XrAction>(uintptr_t(44)), 45};
            XrInteractionProfileSuggestedBinding bindings{XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING};
            bindings.interactionProfile = testPaths.at("/interaction_profiles/oculus/touch_controller");
            bindings.countSuggestedBindings = 1;
            bindings.suggestedBindings = &gameBinding;
            failMergedSuggestion = true;
            Require(LayerSuggestBindings(instanceHandle, &bindings) == XR_SUCCESS && suggested.size() == 1 &&
                        !instance->input->ready,
                    "Binding augmentation failure falls back to original game bindings");
            failMergedSuggestion = false;
            instance->input.reset();
            EnsureInput(*instance);
            XrActionSet gameSet = reinterpret_cast<XrActionSet>(uintptr_t(77));
            XrSessionActionSetsAttachInfo attach{XR_TYPE_SESSION_ACTION_SETS_ATTACH_INFO};
            attach.countActionSets = 1;
            attach.actionSets = &gameSet;
            uint32_t beforeAttach = attachCalls;
            failMergedAttach = true;
            Require(LayerAttachSets(session->handle, &attach) == XR_SUCCESS && attachCalls == beforeAttach + 2 &&
                        attachedSets == std::vector<XrActionSet>({gameSet}) && instance->inputSessions == 0,
                    "Rejected owned action sets retry only the original game attachment without claiming ownership");
            failMergedAttach = false;
        }
        WritePacket(path, 12, {});
        LayerEndFrame(session->handle, &frame);
        WritePacket(path, 14);
        formatSupported = false;
        Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && lastInfo == &frame,
                "Unsupported overlay format forwards the original game frame");
        Require(session->lastError == XR_ERROR_SWAPCHAIN_FORMAT_UNSUPPORTED, "Keep the native failure code");
        Require(LayerEndFrame(session->handle, &frame) == XR_SUCCESS && lastInfo == &frame,
                "A failed overlay remains passive on subsequent frames");
        Require(LayerDestroySession(session->handle) == XR_SUCCESS, "Release session resources before runtime destroy");
        session.reset();
        uploadOwner = nullptr;
        DeleteFileW(path.c_str());
        TestEdvrFrameDrivenInput(instance, frame, path);
        TestEdvrInputGatesAndFailures(instance, frame, path);
        TestEdvrPreservesApplicationInput(instance, frame, path);
        TestEdvrSuggestedApplicationBindingsPreventIndependentAttachment(instance, frame, path);
        TestEdvrFrameServicesPendingHeadPoseRequest(instance, frame, path);
        TestEdvrPriorApplicationInputSurvivesSessionRecreation(instance, frame, path, false);
        TestEdvrPriorApplicationInputSurvivesSessionRecreation(instance, frame, path, true);
        TestEdvrLateApplicationInput(instance, frame, path);
        TestEdvrRenderingFailureReleasesControllerActions(instance, frame, path);
        testDevice->Release();
        testDevice = nullptr;
        Require(LayerDestroyInstance(instanceHandle) == XR_SUCCESS && destroyedInstances == 2,
                "Release instance dispatch");
        acceptedProfileSuggestions.clear();
        {
            InteractionActions fallback(reinterpret_cast<XrInstance>(uintptr_t(7000)), GetProc);
            fallback.Initialize();
            Require(fallback.PrepareBindings() && acceptedProfileSuggestions.size() == 5,
                    "Attachment-time fallback binds all five core profiles when the game has no input bindings");
            const std::array<std::pair<const char *, size_t>, 4> expectedFullProfiles{{
                {"/interaction_profiles/oculus/touch_controller", 21},
                {"/interaction_profiles/valve/index_controller", 20},
                {"/interaction_profiles/microsoft/motion_controller", 18},
                {"/interaction_profiles/htc/vive_controller", 18},
            }};
            for (const auto &[profile, expectedCount] : expectedFullProfiles)
                Require(acceptedProfileSuggestions.at(testPaths.at(profile)).size() == expectedCount,
                        "Core full-controller fallback profiles bind both hands' aim, pointer, scroll and shortcut actions");
            const auto &touchBindings =
                acceptedProfileSuggestions.at(testPaths.at("/interaction_profiles/oculus/touch_controller"));
            Require(std::none_of(touchBindings.begin(), touchBindings.end(),
                                 [&](const auto &binding) {
                                     auto it = testPaths.find("/user/hand/right/input/menu/click");
                                     return it != testPaths.end() && binding.binding == it->second;
                                 }),
                    "Touch profile never binds unsupported right /input/menu/click");
        }
        acceptedProfileSuggestions.clear();
        {
            InteractionActions unsupported(reinterpret_cast<XrInstance>(uintptr_t(7000)), GetProc);
            unsupported.Initialize();
            XrActionSuggestedBinding gameBinding{reinterpret_cast<XrAction>(uintptr_t(44)), 45};
            XrInteractionProfileSuggestedBinding game{XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING};
            game.countSuggestedBindings = 1;
            game.suggestedBindings = &gameBinding;
            InputPath({}, "/interaction_profiles/vendor/other_controller", &game.interactionProfile);
            Require(unsupported.Suggest(&game) == XR_SUCCESS && !unsupported.PrepareBindings() &&
                        acceptedProfileSuggestions.size() == 1 &&
                        acceptedProfileSuggestions.contains(game.interactionProfile),
                    "Unsupported successful game profiles remain untouched without independent fallback suggestions");
        }
        acceptedProfileSuggestions.clear();
        for (const char *profile :
             {"/interaction_profiles/oculus/touch_controller", "/interaction_profiles/valve/index_controller",
              "/interaction_profiles/microsoft/motion_controller", "/interaction_profiles/htc/vive_controller"})
            rejectedProfiles.push_back(testPaths.at(profile));
        {
            InteractionActions simple(reinterpret_cast<XrInstance>(uintptr_t(7000)), GetProc);
            simple.Initialize();
            Require(
                simple.ready && simple.PrepareBindings() && acceptedProfileSuggestions.size() == 1 &&
                    acceptedProfileSuggestions.at(testPaths.at("/interaction_profiles/khr/simple_controller")).size() ==
                        8,
                "An unsupported vendor profile cannot disable a runtime's working simple-controller fallback");
        }
        rejectedProfiles.clear();
        std::cout << "Loader, D3D11 pixels, frame forwarding, placement, cleanup, action generation, binding/sync "
                     "merges, input cancellation and cursor tests passed\n";
        return 0;
    }
    catch (const std::exception &error)
    {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
