#pragma once
#include <array>
#include <openxr/openxr.h>
#include <string>
#include <vector>

namespace srvsurvey
{
struct ControllerProfile
{
    const char *path;
    // Order matches the aim, primary, secondary, middle and scroll actions.
    std::array<const char *, 5> inputs;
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
