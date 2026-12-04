#pragma once
#include <array>
#include <cstdint>
#include <cstring>
#include <openxr/openxr.h>
#include <string>
#include <vector>

namespace srvsurvey
{
enum class VrShortcutButton : uint32_t
{
    LeftFacePrimary = 0,
    LeftFaceSecondary = 1,
    LeftMenu = 2,
    LeftStick = 3,
    LeftGrip = 4,
    LeftTrigger = 5,
    RightFacePrimary = 6,
    RightFaceSecondary = 7,
    RightMenu = 8,
    RightStick = 9,
    RightGrip = 10,
    RightTrigger = 11,
};

constexpr uint32_t VrShortcutButtonCount = 12;
constexpr uint32_t VrShortcutResetButton = 0xFFu;

struct VrShortcutButtonEvent
{
    uint32_t button = 0;
    uint32_t pressed = 0;
};
static_assert(sizeof(VrShortcutButtonEvent) == 8);

struct ControllerProfile
{
    const char *path;
    // Order matches the aim, primary, secondary, middle and scroll actions.
    std::array<const char *, 5> inputs;
};

struct ShortcutControllerProfile
{
    const char *path;
    // Order matches face_primary, face_secondary, menu, stick, grip, trigger per hand.
    std::array<const char *, 6> leftInputs;
    std::array<const char *, 6> rightInputs;
};

inline constexpr ControllerProfile CoreControllerProfiles[] = {
    {"/interaction_profiles/oculus/touch_controller",
     {"/input/aim/pose", "/input/trigger/value", "/input/squeeze/value", "/input/thumbstick/click",
      "/input/thumbstick"}},
    {"/interaction_profiles/valve/index_controller",
     {"/input/aim/pose", "/input/trigger/value", "/input/squeeze/value", "/input/thumbstick/click",
      "/input/thumbstick"}},
    {"/interaction_profiles/microsoft/motion_controller",
     {"/input/aim/pose", "/input/trigger/value", "/input/squeeze/click", "/input/thumbstick/click",
      "/input/thumbstick"}},
    {"/interaction_profiles/htc/vive_controller",
     {"/input/aim/pose", "/input/trigger/value", "/input/squeeze/click", "/input/trackpad/click", "/input/trackpad"}},
    {"/interaction_profiles/khr/simple_controller",
     {"/input/aim/pose", "/input/select/click", nullptr, nullptr, nullptr}},
};

inline constexpr ShortcutControllerProfile CoreShortcutProfiles[] = {
    {"/interaction_profiles/oculus/touch_controller",
     {"/input/x/click", "/input/y/click", "/input/menu/click", "/input/thumbstick/click", "/input/squeeze/value",
      "/input/trigger/value"},
     {"/input/a/click", "/input/b/click", nullptr, "/input/thumbstick/click", "/input/squeeze/value",
      "/input/trigger/value"}},
    {"/interaction_profiles/valve/index_controller",
     {"/input/a/click", "/input/b/click", nullptr, "/input/thumbstick/click", "/input/squeeze/value",
      "/input/trigger/value"},
     {"/input/a/click", "/input/b/click", nullptr, "/input/thumbstick/click", "/input/squeeze/value",
      "/input/trigger/value"}},
    {"/interaction_profiles/microsoft/motion_controller",
     {nullptr, nullptr, "/input/menu/click", "/input/thumbstick/click", "/input/squeeze/click",
      "/input/trigger/value"},
     {nullptr, nullptr, "/input/menu/click", "/input/thumbstick/click", "/input/squeeze/click",
      "/input/trigger/value"}},
    {"/interaction_profiles/htc/vive_controller",
     {nullptr, nullptr, "/input/menu/click", "/input/trackpad/click", "/input/squeeze/click", "/input/trigger/value"},
     {nullptr, nullptr, "/input/menu/click", "/input/trackpad/click", "/input/squeeze/click", "/input/trigger/value"}},
    {"/interaction_profiles/khr/simple_controller",
     {nullptr, nullptr, "/input/menu/click", nullptr, nullptr, "/input/select/click"},
     {nullptr, nullptr, "/input/menu/click", nullptr, nullptr, "/input/select/click"}},
};

inline const ShortcutControllerProfile *FindShortcutProfile(const char *profilePath)
{
    if (!profilePath)
        return nullptr;
    for (const auto &spec : CoreShortcutProfiles)
        if (std::strcmp(spec.path, profilePath) == 0)
            return &spec;
    return nullptr;
}

inline XrResult AppendShortcutProfileBindings(XrInstance instance, PFN_xrStringToPath stringToPath,
                                              const char *profilePath, const std::array<XrAction, 6> &actions,
                                              std::vector<XrActionSuggestedBinding> &bindings)
{
    const ShortcutControllerProfile *profile = FindShortcutProfile(profilePath);
    if (!profile)
        return XR_SUCCESS;

    const std::array<std::pair<const char *, const std::array<const char *, 6> *>, 2> hands{{
        {"/user/hand/left", &profile->leftInputs},
        {"/user/hand/right", &profile->rightInputs},
    }};
    for (const auto &[hand, inputs] : hands)
    {
        for (size_t index = 0; index < actions.size(); ++index)
        {
            if (!(*inputs)[index] || actions[index] == XR_NULL_HANDLE)
                continue;
            XrPath bindingPath = XR_NULL_PATH;
            XrResult result = stringToPath(instance, (std::string(hand) + (*inputs)[index]).c_str(), &bindingPath);
            if (XR_FAILED(result))
                return result;
            bindings.push_back({actions[index], bindingPath});
        }
    }
    return XR_SUCCESS;
}

inline void DiffVrShortcutButtonMask(uint32_t previousMask, uint32_t nextMask,
                                     std::vector<VrShortcutButtonEvent> &outEvents)
{
    constexpr uint32_t validMask = (1u << VrShortcutButtonCount) - 1u;
    uint32_t prev = previousMask & validMask;
    uint32_t next = nextMask & validMask;
    uint32_t released = prev & ~next;
    for (uint32_t bit = 0; released != 0 && bit < VrShortcutButtonCount; ++bit)
    {
        uint32_t mask = 1u << bit;
        if ((released & mask) == 0)
            continue;
        outEvents.push_back({bit, 0u});
        released &= ~mask;
    }
    uint32_t pressed = next & ~prev;
    for (uint32_t bit = 0; pressed != 0 && bit < VrShortcutButtonCount; ++bit)
    {
        uint32_t mask = 1u << bit;
        if ((pressed & mask) == 0)
            continue;
        outEvents.push_back({bit, 1u});
        pressed &= ~mask;
    }
}

inline XrResult ResolveControllerProfile(XrInstance instance, PFN_xrStringToPath stringToPath,
                                         const ControllerProfile &profile, const std::array<XrAction, 5> &actions,
                                         XrPath &profilePath, std::vector<XrActionSuggestedBinding> &bindings)
{
    XrResult result = stringToPath(instance, profile.path, &profilePath);
    if (XR_FAILED(result))
        return result;

    bindings.reserve(actions.size() * 2);
    for (const char *hand : {"/user/hand/left", "/user/hand/right"})
    {
        for (size_t index = 0; index < actions.size(); ++index)
        {
            if (!profile.inputs[index])
                continue;
            XrPath bindingPath = XR_NULL_PATH;
            result = stringToPath(instance, (std::string(hand) + profile.inputs[index]).c_str(), &bindingPath);
            if (XR_FAILED(result))
                return result;
            bindings.push_back({actions[index], bindingPath});
        }
    }
    return XR_SUCCESS;
}
} // namespace srvsurvey
