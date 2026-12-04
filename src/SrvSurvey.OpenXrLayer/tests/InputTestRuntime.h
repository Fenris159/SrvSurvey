// Included by LayerTests inside its fixture namespace.
std::map<std::string, XrPath> testPaths;
uintptr_t nextInputHandle = 1000;
uint32_t actionSetCount = 0, destroyedActionSets = 0;
std::vector<uint32_t> priorities;
std::vector<XrActionSuggestedBinding> suggested;
std::map<XrPath, std::vector<XrActionSuggestedBinding>> acceptedProfileSuggestions;
std::vector<XrPath> rejectedProfiles;
std::vector<XrActionSet> attachedSets;
std::vector<XrActiveActionSet> synchronizedSets;
std::map<XrAction, XrActionSet> actionOwners;
std::map<XrAction, std::string> actionNames;
const void *inputNext = nullptr;
XrResult syncResult = XR_SUCCESS, attachResult = XR_SUCCESS;
uint32_t attachCalls = 0;
bool failMergedSuggestion = false, failActionSpace = false, failMergedAttach = false;
uint32_t controllerButtons = 0;
uint32_t shortcutButtonsMask = 0;
uint32_t inactiveShortcutButtonsMask = 0;
XrResult XRAPI_CALL InputPath(XrInstance, const char *name, XrPath *output)
{
    auto [it, inserted] = testPaths.emplace(name, testPaths.size() + 1);
    (void)inserted;
    *output = it->second;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL InputCreateSet(XrInstance, const XrActionSetCreateInfo *info, XrActionSet *output)
{
    ++actionSetCount;
    priorities.push_back(info->priority);
    *output = reinterpret_cast<XrActionSet>(nextInputHandle++);
    return XR_SUCCESS;
}
XrResult XRAPI_CALL InputDestroySet(XrActionSet)
{
    ++destroyedActionSets;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL InputCreateAction(XrActionSet set, const XrActionCreateInfo *info, XrAction *output)
{
    Require(info->countSubactionPaths == 2, "Create two-handed actions");
    *output = reinterpret_cast<XrAction>(nextInputHandle++);
    actionOwners[*output] = set;
    actionNames[*output] = info->actionName;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL InputSuggest(XrInstance, const XrInteractionProfileSuggestedBinding *info)
{
    suggested.clear();
    if (info->countSuggestedBindings)
        suggested.assign(info->suggestedBindings, info->suggestedBindings + info->countSuggestedBindings);
    inputNext = info->next;
    if ((failMergedSuggestion && suggested.size() > 1) ||
        std::find(rejectedProfiles.begin(), rejectedProfiles.end(), info->interactionProfile) != rejectedProfiles.end())
        return XR_ERROR_PATH_UNSUPPORTED;
    acceptedProfileSuggestions[info->interactionProfile] = suggested;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL InputAttach(XrSession, const XrSessionActionSetsAttachInfo *info)
{
    ++attachCalls;
    attachedSets.assign(info->actionSets, info->actionSets + info->countActionSets);
    inputNext = info->next;
    return failMergedAttach && attachedSets.size() > 1 ? XR_ERROR_RUNTIME_FAILURE : attachResult;
}
XrResult XRAPI_CALL InputSync(XrSession, const XrActionsSyncInfo *info)
{
    synchronizedSets.clear();
    if (info->countActiveActionSets)
        synchronizedSets.assign(info->activeActionSets, info->activeActionSets + info->countActiveActionSets);
    inputNext = info->next;
    return syncResult;
}
XrResult XRAPI_CALL InputSpace(XrSession, const XrActionSpaceCreateInfo *, XrSpace *output)
{
    if (failActionSpace)
        return XR_ERROR_RUNTIME_FAILURE;
    *output = reinterpret_cast<XrSpace>(nextInputHandle++);
    return XR_SUCCESS;
}
bool InputActionActive(const XrActionStateGetInfo *info)
{
    auto owner = actionOwners.find(info->action);
    return owner != actionOwners.end() && syncResult == XR_SUCCESS &&
           std::any_of(synchronizedSets.begin(), synchronizedSets.end(), [&](const auto &set) {
               return set.actionSet == owner->second &&
                      (set.subactionPath == XR_NULL_PATH || set.subactionPath == info->subactionPath);
           });
}
XrResult XRAPI_CALL InputPose(XrSession, const XrActionStateGetInfo *info, XrActionStatePose *value)
{
    value->isActive = InputActionActive(info) ? XR_TRUE : XR_FALSE;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL InputBoolean(XrSession, const XrActionStateGetInfo *info, XrActionStateBoolean *value)
{
    value->isActive = InputActionActive(info) ? XR_TRUE : XR_FALSE;
    auto nameIt = actionNames.find(info->action);
    if (nameIt != actionNames.end())
    {
        static constexpr std::array<const char *, 6> shortcutNames{
            "vr_face_primary", "vr_face_secondary", "vr_menu", "vr_stick", "vr_grip", "vr_trigger"};
        for (size_t idx = 0; idx < shortcutNames.size(); ++idx)
        {
            if (nameIt->second == shortcutNames[idx])
            {
                auto leftIt = testPaths.find("/user/hand/left");
                size_t hand = (leftIt != testPaths.end() && info->subactionPath == leftIt->second) ? 0 : 1;
                uint32_t bit = 1u << static_cast<uint32_t>(hand * 6 + idx);
                if ((inactiveShortcutButtonsMask & bit) != 0)
                    value->isActive = XR_FALSE;
                bool pressed = (shortcutButtonsMask & bit) != 0;
                value->currentState = value->isActive && pressed ? XR_TRUE : XR_FALSE;
                return XR_SUCCESS;
            }
        }
    }
    value->currentState = value->isActive && controllerButtons ? XR_TRUE : XR_FALSE;
    return XR_SUCCESS;
}
XrResult XRAPI_CALL InputVector(XrSession, const XrActionStateGetInfo *info, XrActionStateVector2f *value)
{
    value->isActive = InputActionActive(info) ? XR_TRUE : XR_FALSE;
    value->currentState = {0, 0};
    return XR_SUCCESS;
}
class InputFixture
{
    HANDLE file{}, mapping{};
    std::function<int64_t()> clock;

  public:
    std::wstring path;
    InputHeader *header = nullptr;
    explicit InputFixture(const std::wstring &framePath, std::function<int64_t()> timeProvider = Now)
        : clock(std::move(timeProvider)), path(framePath + L".input")
    {
        file = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE,
                           FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, CREATE_ALWAYS, 0, nullptr);
        Require(file != INVALID_HANDLE_VALUE, "Create input fixture");
        mapping = CreateFileMappingW(file, nullptr, PAGE_READWRITE, 0, InputCapacity, nullptr);
        Require(mapping != nullptr, "Map input fixture");
        header = static_cast<InputHeader *>(MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, InputCapacity));
        Require(header != nullptr, "View input fixture");
        *header = {};
        header->magic = InputMagic;
        header->version = InputVersion;
        header->generation = 123;
        header->controlTime = clock();
        header->eventSequence = 1; // Recover an interrupted native writer after a game restart.
    }
    void Enable(bool enabled)
    {
        ++header->controlSequence;
        header->enabled = enabled;
        header->controlTime = clock();
        MemoryBarrier();
        ++header->controlSequence;
    }
    void EnableEdvr(bool enabled)
    {
        ++header->controlSequence;
        header->edvrInput = enabled ? 1 : 0;
        header->edvrGeneration = enabled ? header->generation : 0;
        header->controlTime = clock();
        MemoryBarrier();
        ++header->controlSequence;
    }
    void EnableVrShortcuts(bool enabled)
    {
        ++header->controlSequence;
        header->vrShortcutsEnabled = enabled ? 1 : 0;
        header->controlTime = clock();
        MemoryBarrier();
        ++header->controlSequence;
    }
    bool HasVrButton(uint32_t start, VrShortcutButton button, bool pressed)
    {
        uint16_t expected = static_cast<uint16_t>((static_cast<uint32_t>(button) & VrButtonIndexMask) |
                                                  (pressed ? VrButtonPressedFlag : 0u));
        for (uint32_t i = start; i < header->vrButtonCount; ++i)
            if (header->vrButtonEvents[i % VrButtonEventCapacity] == expected)
                return true;
        return false;
    }
    bool Has(uint32_t start, PointerKind kind)
    {
        for (uint32_t i = start; i < header->eventCount; ++i)
            if (header->events[i % InputEventCapacity].kind == kind)
                return true;
        return false;
    }
    ~InputFixture()
    {
        UnmapViewOfFile(header);
        CloseHandle(mapping);
        CloseHandle(file);
        DeleteFileW(path.c_str());
    }
};
void TestBindings(Session &session, InputFixture &input)
{
    session.input = std::make_unique<InteractionSession>(input.path);
    auto &instance = *session.instance;
    acceptedProfileSuggestions.clear();
    EnsureInput(instance);
    Require(instance.input && instance.input->ready && acceptedProfileSuggestions.empty(),
            "Do not suggest profiles before observing the application's input configuration");
    Require(priorities == std::vector<uint32_t>({0, 1000, 0}),
            "Share aim poses and shortcuts at priority 0 and capture pointer buttons only in high-priority set");
    XrActionSuggestedBinding gameBinding{reinterpret_cast<XrAction>(uintptr_t(44)), 45};
    XrInteractionProfileSuggestedBinding rejected{XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING};
    rejected.countSuggestedBindings = 1;
    rejected.suggestedBindings = &gameBinding;
    rejected.interactionProfile = testPaths.at("/interaction_profiles/htc/vive_controller");
    rejectedProfiles.push_back(rejected.interactionProfile);
    Require(LayerSuggestBindings(instance.handle, &rejected) == XR_ERROR_PATH_UNSUPPORTED && instance.input->ready,
            "A rejected application profile probe must not disable subsequent valid controller bindings");
    rejectedProfiles.clear();
    int chain = 0;
    XrInteractionProfileSuggestedBinding bindings{XR_TYPE_INTERACTION_PROFILE_SUGGESTED_BINDING};
    bindings.next = &chain;
    bindings.interactionProfile = testPaths.at("/interaction_profiles/oculus/touch_controller");
    bindings.countSuggestedBindings = 1;
    bindings.suggestedBindings = &gameBinding;
    Require(LayerSuggestBindings(instance.handle, &bindings) == XR_SUCCESS && suggested.size() == 22 &&
                suggested[0].action == gameBinding.action && inputNext == &chain,
            "Merge app Touch suggestions without replacing game bindings or extension chain");
    Require(acceptedProfileSuggestions.size() == 1 &&
                !acceptedProfileSuggestions.contains(testPaths.at("/interaction_profiles/valve/index_controller")),
            "Touch-only games retain their selected profile even when Index emulation is available");
    bindings.interactionProfile = testPaths.at("/interaction_profiles/htc/vive_controller");
    Require(LayerSuggestBindings(instance.handle, &bindings) == XR_SUCCESS && suggested.size() == 19 &&
                suggested[0].action == gameBinding.action && inputNext == &chain &&
                std::any_of(suggested.begin(), suggested.end(),
                            [](const auto &binding) {
                                return binding.binding == testPaths.at("/user/hand/right/input/trackpad");
                            }),
            "Merge non-Meta application bindings with the runtime's trackpad aim profile");
    bindings.interactionProfile = testPaths.at("/interaction_profiles/oculus/touch_controller");
    XrActionSet gameSet = reinterpret_cast<XrActionSet>(uintptr_t(77));
    XrSessionActionSetsAttachInfo attach{XR_TYPE_SESSION_ACTION_SETS_ATTACH_INFO};
    attach.next = &chain;
    attach.countActionSets = 1;
    attach.actionSets = &gameSet;
    Require(LayerAttachSets(session.handle, &attach) == XR_SUCCESS && attachedSets.size() == 4 &&
                attachedSets[0] == gameSet && inputNext == &chain && instance.inputSessions == 1,
            "Append own sets to OpenComposite's one-shot attachment");
    Require(attach.countActionSets == 1 && attach.actionSets == &gameSet, "Preserve app attach arguments");
    auto firstGeneration = instance.input->sets;
    session.input->Clear();
    --instance.inputSessions;
    EnsureInput(instance);
    Require(instance.input->sets == firstGeneration, "Graphics restart reuses existing action sets");
    Require(LayerSuggestBindings(instance.handle, &bindings) == XR_SUCCESS && instance.input->sets != firstGeneration &&
                destroyedActionSets == 3 && suggested.size() == 22,
            "Replace attached discovery generation when real input bindings follow session restart");
    Require(LayerAttachSets(session.handle, &attach) == XR_SUCCESS, "Attach fresh real-input generation");
    session.input->focused = true;
    XrActiveActionSet active{gameSet, 66};
    XrActionsSyncInfo sync{XR_TYPE_ACTIONS_SYNC_INFO};
    sync.next = &chain;
    sync.countActiveActionSets = 1;
    sync.activeActionSets = &active;
    Require(LayerSyncActions(session.handle, &sync) == XR_SUCCESS && synchronizedSets.size() == 1 &&
                synchronizedSets[0].subactionPath == 66,
            "Inactive mode forwards original game sync");
    Require(input.header->state == 1 && input.header->acknowledgedGeneration == 123 &&
                !(input.header->eventSequence & 1),
            "Handshake input readiness and recover torn writer sequence");
    input.Enable(true);
    Require(LayerSyncActions(session.handle, &sync) == XR_SUCCESS && synchronizedSets.size() == 3 &&
                synchronizedSets[0].actionSet == gameSet && synchronizedSets[0].subactionPath == 66 &&
                inputNext == &chain,
            "Activate own sets alongside unchanged app action sets");
    Require(sync.countActiveActionSets == 1 && sync.activeActionSets == &active, "Preserve app sync arguments");
    syncResult = XR_SESSION_NOT_FOCUSED;
    Require(LayerSyncActions(session.handle, &sync) == XR_SESSION_NOT_FOCUSED, "Preserve positive not-focused result");
    PointerSurface surface{1, {{}, {1, 2, 1}}, 1, 1};
    auto update = session.input->Update(session.local, {&surface, 1}, 10, Now());
    Require(!update.cursor, "Not-focused success code must never generate input");
    syncResult = XR_SUCCESS;
    input.Enable(false);
    LayerSyncActions(session.handle, &sync);
    Require(synchronizedSets.size() == 1, "Toggle off immediately restores game-only input sync");
    input.EnableVrShortcuts(true);
    shortcutButtonsMask = 1u << static_cast<uint32_t>(VrShortcutButton::LeftFacePrimary);
    uint32_t vrStart = input.header->vrButtonCount;
    Require(LayerSyncActions(session.handle, &sync) == XR_SUCCESS && synchronizedSets.size() == 2 &&
                synchronizedSets[0].actionSet == gameSet &&
                synchronizedSets[1].actionSet == instance.input->sets[2],
            "VR shortcuts activate only priority-0 shortcut set alongside game sync when pointer interaction is off");
    Require(input.HasVrButton(vrStart, VrShortcutButton::LeftFacePrimary, true),
            "VR shortcut button press is published to mailbox ring buffer");
    shortcutButtonsMask = 0;
    vrStart = input.header->vrButtonCount;
    Require(LayerSyncActions(session.handle, &sync) == XR_SUCCESS &&
                input.HasVrButton(vrStart, VrShortcutButton::LeftFacePrimary, false),
            "VR shortcut button release is published to mailbox ring buffer");
    shortcutButtonsMask = 1u << static_cast<uint32_t>(VrShortcutButton::LeftFacePrimary);
    Require(LayerSyncActions(session.handle, &sync) == XR_SUCCESS, "Press VR shortcut button before focus loss");
    vrStart = input.header->vrButtonCount;
    session.input->CancelShortcuts();
    Require(input.header->vrButtonCount == vrStart + 1 &&
                input.header->vrButtonEvents[vrStart % VrButtonEventCapacity] == static_cast<uint16_t>(VrShortcutResetButton),
            "Shortcut cancellation emits distinct reset sentinel rather than a synthetic release");
    shortcutButtonsMask = 1u << static_cast<uint32_t>(VrShortcutButton::LeftFacePrimary);
    Require(LayerSyncActions(session.handle, &sync) == XR_SUCCESS, "Press VR shortcut button before controller disconnect");
    vrStart = input.header->vrButtonCount;
    inactiveShortcutButtonsMask = 1u << static_cast<uint32_t>(VrShortcutButton::LeftFacePrimary);
    Require(LayerSyncActions(session.handle, &sync) == XR_SUCCESS && input.header->vrButtonCount == vrStart + 1 &&
                input.header->vrButtonEvents[vrStart % VrButtonEventCapacity] == static_cast<uint16_t>(VrShortcutResetButton),
            "Inactive held shortcut action emits reset sentinel rather than a synthetic release");
    inactiveShortcutButtonsMask = 0;
    shortcutButtonsMask = 0;
    input.EnableVrShortcuts(false);
    LayerSyncActions(session.handle, &sync);
    Require(synchronizedSets.size() == 1, "Disabling VR shortcuts restores game-only sync");
    input.Enable(true);
    input.header->controlTime = Now() - 4000;
    LayerSyncActions(session.handle, &sync);
    Require(synchronizedSets.size() == 1, "Expired publisher cannot capture game controls");
    input.Enable(true);
    session.input->focused = false;
    LayerSyncActions(session.handle, &sync);
    Require(synchronizedSets.size() == 1, "Unfocused session never activates owned input sets");
    session.input->Clear();
    --instance.inputSessions;
    LayerSuggestBindings(instance.handle, &bindings);
    uint32_t beforeAttach = attachCalls;
    attachResult = XR_SESSION_LOSS_PENDING;
    Require(LayerAttachSets(session.handle, &attach) == XR_SESSION_LOSS_PENDING && attachCalls == beforeAttach + 1 &&
                session.input->setsAttached && instance.inputSessions == 1,
            "Positive session-loss attach succeeds once, retains ownership, and never retries the game call");
    attachResult = XR_SUCCESS;
    // Keep bindings/attach structures immutable even when own action-space setup fails.
    session.input->Clear();
    --instance.inputSessions;
    LayerSuggestBindings(instance.handle, &bindings);
    failActionSpace = true;
    Require(LayerAttachSets(session.handle, &attach) == XR_SUCCESS && session.input->setsAttached &&
                !session.input->attached && instance.inputSessions == 1,
            "Space failure cannot lose ownership of attached immutable sets");
    failActionSpace = false;
    session.input->Clear();
    --instance.inputSessions;
    LayerSuggestBindings(instance.handle, &bindings);
    Require(LayerAttachSets(session.handle, &attach) == XR_SUCCESS, "Recover input on fresh session generation");
    session.input->focused = true;
}
