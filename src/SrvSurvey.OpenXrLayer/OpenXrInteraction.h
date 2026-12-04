#pragma once
#include "InputMailbox.h"
#include "OpenXrControllerProfiles.h"
#include <array>
#include <atomic>
#include <cstring>
#include <map>
#include <memory>
#include <openxr/openxr.h>
#include <vector>

namespace srvsurvey
{
class InteractionActions
{
    template <class T> bool Load(const char *name, T &function)
    {
        PFN_xrVoidFunction address = nullptr;
        if (getProc(instance, name, &address) != XR_SUCCESS || !address)
            return false;
        function = reinterpret_cast<T>(address);
        return true;
    }
    static void Check(XrResult result)
    {
        if (result != XR_SUCCESS)
            throw result;
    }
    void CreateSet(const char *name, const char *label, uint32_t priority, XrActionSet &set)
    {
        XrActionSetCreateInfo info{XR_TYPE_ACTION_SET_CREATE_INFO};
        std::copy_n(name, std::strlen(name) + 1, info.actionSetName);
        std::copy_n(label, std::strlen(label) + 1, info.localizedActionSetName);
        info.priority = priority;
        Check(createSet(instance, &info, &set));
    }
    void Create(XrActionSet set, const char *name, XrActionType type, XrAction &action)
    {
        XrActionCreateInfo info{XR_TYPE_ACTION_CREATE_INFO};
        std::copy_n(name, std::strlen(name) + 1, info.actionName);
        std::copy_n(name, std::strlen(name) + 1, info.localizedActionName);
        info.actionType = type;
        info.countSubactionPaths = 2;
        info.subactionPaths = hands.data();
        Check(createAction(set, &info, &action));
    }

  public:
    XrInstance instance{};
    PFN_xrGetInstanceProcAddr getProc{};
    PFN_xrCreateActionSet createSet{};
    PFN_xrDestroyActionSet destroySet{};
    PFN_xrCreateAction createAction{};
    PFN_xrStringToPath stringPath{};
    PFN_xrSuggestInteractionProfileBindings suggest{};
    PFN_xrCreateActionSpace createSpace{};
    PFN_xrDestroySpace destroySpace{};
    PFN_xrGetActionStateBoolean booleanState{};
    PFN_xrGetActionStateVector2f vectorState{};
    PFN_xrGetActionStatePose poseState{};
    PFN_xrLocateSpace locate{};
    std::array<XrActionSet, 3> sets{};
    std::array<XrPath, 2> hands{};
    XrAction aim{}, select{}, secondary{}, middle{}, scroll{};
    std::array<XrAction, 6> shortcutActions{};
    std::map<XrPath, std::vector<XrActionSuggestedBinding>> profileBindings;
    std::atomic<bool> ready{false};
    bool everAttached = false;
    bool applicationBindingsObserved = false, bindingsSuggested = false;
    std::atomic<XrResult> error{XR_SUCCESS};

    InteractionActions(XrInstance handle, PFN_xrGetInstanceProcAddr next) : instance(handle), getProc(next)
    {
    }
    ~InteractionActions()
    {
        if (destroySet)
            for (auto set : sets)
                if (set)
                    destroySet(set);
    }
    void Initialize()
    {
        try
        {
            if (!Load("xrCreateActionSet", createSet) || !Load("xrDestroyActionSet", destroySet) ||
                !Load("xrCreateAction", createAction) || !Load("xrStringToPath", stringPath) ||
                !Load("xrSuggestInteractionProfileBindings", suggest) || !Load("xrCreateActionSpace", createSpace) ||
                !Load("xrDestroySpace", destroySpace) || !Load("xrGetActionStateBoolean", booleanState) ||
                !Load("xrGetActionStateVector2f", vectorState) || !Load("xrGetActionStatePose", poseState) ||
                !Load("xrLocateSpace", locate))
                throw XR_ERROR_FUNCTION_UNSUPPORTED;
            CreateSet("srvsurvey_aim", "SrvSurvey pointer tracking", 0, sets[0]);
            CreateSet("srvsurvey_buttons", "SrvSurvey panel interaction", 1000, sets[1]);
            CreateSet("srvsurvey_shortcuts", "SrvSurvey global shortcuts", 0, sets[2]);
            Check(stringPath(instance, "/user/hand/left", &hands[0]));
            Check(stringPath(instance, "/user/hand/right", &hands[1]));
            Create(sets[0], "aim", XR_ACTION_TYPE_POSE_INPUT, aim);
            Create(sets[1], "select", XR_ACTION_TYPE_BOOLEAN_INPUT, select);
            Create(sets[1], "secondary", XR_ACTION_TYPE_BOOLEAN_INPUT, secondary);
            Create(sets[1], "middle", XR_ACTION_TYPE_BOOLEAN_INPUT, middle);
            Create(sets[1], "scroll", XR_ACTION_TYPE_VECTOR2F_INPUT, scroll);
            constexpr std::array<const char *, 6> shortcutNames{
                "vr_face_primary", "vr_face_secondary", "vr_menu", "vr_stick", "vr_grip", "vr_trigger"};
            for (size_t index = 0; index < shortcutNames.size(); ++index)
                Create(sets[2], shortcutNames[index], XR_ACTION_TYPE_BOOLEAN_INPUT, shortcutActions[index]);
            XrResult lastProfileError = XR_ERROR_PATH_UNSUPPORTED;
            for (const auto &spec : CoreControllerProfiles)
            {
                XrPath profile = XR_NULL_PATH;
                std::vector<XrActionSuggestedBinding> own;
                XrResult result = ResolveControllerProfile(instance, stringPath, spec,
                                                           {aim, select, secondary, middle, scroll}, profile, own);
                if (XR_SUCCEEDED(result))
                    result = AppendShortcutProfileBindings(instance, stringPath, spec.path, shortcutActions, own);
                if (XR_FAILED(result))
                    lastProfileError = result;
                else
                    profileBindings.emplace(profile, std::move(own));
            }
            if (profileBindings.empty())
                throw lastProfileError;
            ready = true;
        }
        catch (XrResult failure)
        {
            error = failure;
            ready = false;
        }
        catch (...)
        {
            error = XR_ERROR_RUNTIME_FAILURE;
            ready = false;
        }
    }
    // Defer fallback profiles until attachment. Eager suggestions on the game's
    // instance can change its active profile (notably VDXR's Index emulation).
    bool PrepareBindings()
    {
        if (!ready || bindingsSuggested)
            return ready;
        if (applicationBindingsObserved)
        {
            error = XR_ERROR_PATH_UNSUPPORTED;
            return false;
        }
        XrResult lastError = XR_ERROR_PATH_UNSUPPORTED;
        for (const auto &[profile, bindings] : profileBindings)
        {
            XrInteractionProfileSuggestedBinding info{XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING};
            info.interactionProfile = profile;
            info.countSuggestedBindings = static_cast<uint32_t>(bindings.size());
            info.suggestedBindings = bindings.data();
            XrResult result = suggest(instance, &info);
            if (result == XR_SUCCESS)
                bindingsSuggested = true;
            else
                lastError = result;
        }
        if (!bindingsSuggested)
        {
            ready = false;
            error = lastError;
        }
        return bindingsSuggested;
    }
    XrResult Suggest(const XrInteractionProfileSuggestedBinding *info)
    {
        if (!ready || !info || !profileBindings.contains(info->interactionProfile))
        {
            XrResult result = suggest(instance, info);
            if (result == XR_SUCCESS && info)
                applicationBindingsObserved = true;
            return result;
        }
        if (everAttached)
        {
            ready = false;
            error = XR_ERROR_ACTIONSETS_ALREADY_ATTACHED;
            return suggest(instance,
                           info); // Preserve a late application request without mutating attached own actions.
        }
        std::vector<XrActionSuggestedBinding> combined;
        if (info->countSuggestedBindings)
            combined.assign(info->suggestedBindings, info->suggestedBindings + info->countSuggestedBindings);
        const auto &own = profileBindings.at(info->interactionProfile);
        combined.insert(combined.end(), own.begin(), own.end());
        auto augmented = *info;
        augmented.countSuggestedBindings = static_cast<uint32_t>(combined.size());
        augmented.suggestedBindings = combined.data();
        XrResult result = suggest(instance, &augmented);
        if (result != XR_SUCCESS)
        {
            XrResult fallback = suggest(instance, info);
            if (fallback == XR_SUCCESS)
            {
                applicationBindingsObserved = true;
                ready = false;
                error = result;
            }
            return fallback;
        }
        applicationBindingsObserved = bindingsSuggested = true;
        return result;
    }
};
inline Pose PointerPose(const XrPosef &pose)
{
    return {{pose.orientation.x, pose.orientation.y, pose.orientation.z, pose.orientation.w},
            {pose.position.x, pose.position.y, pose.position.z}};
}
class InteractionSession
{
    std::array<XrSpace, 2> spaces{};
    PointerInteraction pointer;
    bool active = false;
    bool shortcutsActive = false;
    uint32_t previousShortcutMask = 0;
    bool inputAvailable = true;
    XrResult error = XR_SUCCESS;
    static void Check(XrResult result)
    {
        if (result != XR_SUCCESS)
            throw result;
    }

  public:
    InputMailbox mailbox;
    std::shared_ptr<InteractionActions> actions;
    XrSession session{};
    bool attached = false, setsAttached = false, focused = false;
    uint32_t source = 1;
    explicit InteractionSession(std::wstring path = {}) : mailbox(std::move(path))
    {
    }
    ~InteractionSession()
    {
        Clear();
    }
    void Clear()
    {
        Cancel();
        CancelShortcuts();
        if (actions)
            for (auto &space : spaces)
            {
                if (space)
                    actions->destroySpace(space);
                space = XR_NULL_HANDLE;
            }
        attached = setsAttached = false;
        error = XR_SUCCESS;
        mailbox.Report(0, 0);
        actions.reset();
    }
    void Cancel()
    {
        active = false;
        auto update = pointer.Reset();
        mailbox.Write(update.events);
    }
    void CancelShortcuts()
    {
        shortcutsActive = false;
        if (previousShortcutMask != 0)
        {
            previousShortcutMask = 0;
            const std::array<VrShortcutButtonEvent, 1> reset{{{VrShortcutResetButton, 0u}}};
            mailbox.WriteVrButtons(reset);
        }
    }
    bool AreShortcutsActive() const { return shortcutsActive; }
    void Attach(std::shared_ptr<InteractionActions> owned, XrSession handle, XrResult result = XR_SUCCESS)
    {
        actions = std::move(owned);
        session = handle;
        actions->everAttached = setsAttached = true;
        if (result != XR_SUCCESS)
        {
            error = result;
            return;
        }
        try
        {
            for (size_t hand = 0; hand < spaces.size(); ++hand)
            {
                XrActionSpaceCreateInfo info{XR_TYPE_ACTION_SPACE_CREATE_INFO};
                info.action = actions->aim;
                info.subactionPath = actions->hands[hand];
                info.poseInActionSpace.orientation.w = 1;
                Check(actions->createSpace(session, &info, &spaces[hand]));
            }
            attached = true;
        }
        catch (XrResult failure)
        {
            error = failure;
        }
        catch (...)
        {
            error = XR_ERROR_RUNTIME_FAILURE;
        }
    }
    bool Requested(int64_t now, bool available, bool independent, bool shortcutsAvailable, bool &shortcutsEnabled)
    {
        bool publisherChanged = false;
        bool requested = mailbox.Requested(now, publisherChanged);
        inputAvailable = !independent || mailbox.EdvrInputRequested();
        bool baseReady = inputAvailable && attached && actions && actions->ready && error == XR_SUCCESS;
        bool pointerEnabled = requested && available && baseReady;
        shortcutsEnabled = mailbox.VrShortcutsRequested() && shortcutsAvailable && baseReady;
        if (publisherChanged || !pointerEnabled)
            Cancel();
        if (publisherChanged || !shortcutsEnabled)
            CancelShortcuts();
        Report(now);
        return pointerEnabled;
    }
    bool Requested(int64_t now, bool available, bool independent = false)
    {
        bool ignored = false;
        return Requested(now, available, independent, false, ignored);
    }
    void Synced(XrResult result, bool enabled, bool shortcuts = false)
    {
        active = enabled && result == XR_SUCCESS;
        shortcutsActive = shortcuts && result == XR_SUCCESS;
        if (!active)
            Cancel();
        if (!shortcutsActive)
            CancelShortcuts();
        if (XR_FAILED(result))
            error = result;
    }
    void Fail(XrResult failure, int64_t now)
    {
        error = failure;
        Cancel();
        CancelShortcuts();
        mailbox.Report(now, 2, error);
    }
    void Report(int64_t now)
    {
        XrResult failure = error != XR_SUCCESS ? error : (actions ? actions->error.load() : XR_SUCCESS);
        mailbox.Report(now, failure != XR_SUCCESS ? 2u : (inputAvailable && attached && actions && actions->ready ? 1u : 0u),
                       failure, attached ? source : 0);
    }
    void Publish(const PointerUpdate &update, int64_t now)
    {
        mailbox.Write(update.events);
        Report(now);
    }
    void SampleVrShortcuts()
    {
        if (!shortcutsActive || !focused || !attached || !actions || !actions->ready)
        {
            CancelShortcuts();
            return;
        }
        uint32_t nextMask = 0;
        try
        {
            for (size_t hand = 0; hand < 2; ++hand)
            {
                XrActionStateGetInfo info{XR_TYPE_ACTION_STATE_GET_INFO};
                info.subactionPath = actions->hands[hand];
                for (size_t index = 0; index < actions->shortcutActions.size(); ++index)
                {
                    const uint32_t bit = 1u << static_cast<uint32_t>(hand * 6 + index);
                    info.action = actions->shortcutActions[index];
                    XrActionStateBoolean value{XR_TYPE_ACTION_STATE_BOOLEAN};
                    Check(actions->booleanState(session, &info, &value));
                    bool sourceActive = value.isActive == XR_TRUE;
                    bool pressed = sourceActive && value.currentState == XR_TRUE;
                    if (!pressed && active && index >= 3)
                    {
                        XrAction pointerAction =
                            index == 3 ? actions->middle : (index == 4 ? actions->secondary : actions->select);
                        info.action = pointerAction;
                        XrActionStateBoolean pointerValue{XR_TYPE_ACTION_STATE_BOOLEAN};
                        Check(actions->booleanState(session, &info, &pointerValue));
                        if (pointerValue.isActive == XR_TRUE)
                        {
                            sourceActive = true;
                            if (pointerValue.currentState == XR_TRUE)
                                pressed = true;
                        }
                    }
                    if (!sourceActive && (previousShortcutMask & bit) != 0)
                    {
                        CancelShortcuts();
                        return;
                    }
                    if (pressed)
                        nextMask |= bit;
                }
            }
        }
        catch (...)
        {
            CancelShortcuts();
            return;
        }
        if (nextMask != previousShortcutMask)
        {
            std::vector<VrShortcutButtonEvent> events;
            DiffVrShortcutButtonMask(previousShortcutMask, nextMask, events);
            previousShortcutMask = nextMask;
            mailbox.WriteVrButtons(events);
        }
    }
    PointerUpdate Update(XrSpace local, std::span<const PointerSurface> surfaces, XrTime time, int64_t now)
    {
        std::array<ControllerSample, 2> hands{};
        try
        {
            if (active && focused && attached && actions->ready && local)
                for (size_t hand = 0; hand < hands.size(); ++hand)
                {
                    XrActionStateGetInfo info{XR_TYPE_ACTION_STATE_GET_INFO};
                    info.subactionPath = actions->hands[hand];
                    info.action = actions->aim;
                    XrActionStatePose pose{XR_TYPE_ACTION_STATE_POSE};
                    Check(actions->poseState(session, &info, &pose));
                    if (!pose.isActive)
                        continue;
                    XrSpaceLocation location{XR_TYPE_SPACE_LOCATION};
                    Check(actions->locate(spaces[hand], local, time, &location));
                    constexpr auto valid =
                        XR_SPACE_LOCATION_ORIENTATION_VALID_BIT | XR_SPACE_LOCATION_POSITION_VALID_BIT;
                    if ((location.locationFlags & valid) != valid)
                        continue;
                    hands[hand].pose = PointerPose(location.pose);
                    hands[hand].valid = true;
                    uint32_t bit = 1;
                    for (auto action : {actions->select, actions->secondary, actions->middle})
                    {
                        info.action = action;
                        XrActionStateBoolean value{XR_TYPE_ACTION_STATE_BOOLEAN};
                        Check(actions->booleanState(session, &info, &value));
                        if (value.isActive && value.currentState)
                            hands[hand].buttons |= bit;
                        bit <<= 1;
                    }
                    info.action = actions->scroll;
                    XrActionStateVector2f scroll{XR_TYPE_ACTION_STATE_VECTOR2F};
                    Check(actions->vectorState(session, &info, &scroll));
                    if (scroll.isActive && std::isfinite(scroll.currentState.x) && std::isfinite(scroll.currentState.y))
                    {
                        hands[hand].scrollX = std::clamp(scroll.currentState.x, -1.0f, 1.0f);
                        hands[hand].scrollY = std::clamp(scroll.currentState.y, -1.0f, 1.0f);
                    }
                }
        }
        catch (XrResult failure)
        {
            error = failure;
            active = false;
        }
        catch (...)
        {
            error = XR_ERROR_RUNTIME_FAILURE;
            active = false;
        }
        auto update = pointer.Update(active && focused, hands, surfaces, static_cast<double>(now) / 1000);
        return update;
    }
};
} // namespace srvsurvey
