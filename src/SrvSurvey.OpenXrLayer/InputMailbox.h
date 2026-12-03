#pragma once
#include "OpenXrControllerProfiles.h"
#include "PointerInteraction.h"
#include <atomic>
#include <openxr/openxr.h>
#include <shlobj.h>
#include <string>
#include <windows.h>

class InputMailbox
{
    HANDLE file = INVALID_HANDLE_VALUE, mapping = nullptr;
    srvsurvey::InputHeader *data = nullptr;
    std::wstring path;
    uint64_t generation = 0;
    int64_t nextAttempt = 0;
    bool edvrInput = false;
    bool vrShortcuts = false;

  public:
    explicit InputMailbox(std::wstring customPath = {}) : path(std::move(customPath))
    {
    }
    ~InputMailbox()
    {
        if (data)
            UnmapViewOfFile(data);
        if (mapping)
            CloseHandle(mapping);
        if (file != INVALID_HANDLE_VALUE)
            CloseHandle(file);
    }
    bool Open(int64_t now)
    {
        if (data)
            return true;
        if (now < nextAttempt)
            return false;
        nextAttempt = now + 1000;
        if (path.empty())
        {
            PWSTR folder = nullptr;
            if (FAILED(SHGetKnownFolderPath(FOLDERID_LocalAppData, 0, nullptr, &folder)))
                return false;
            path = folder;
            CoTaskMemFree(folder);
            path += L"\\SrvSurvey\\OpenXR\\frames.bin.input";
        }
        file = CreateFileW(path.c_str(), GENERIC_READ | GENERIC_WRITE,
                           FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr, OPEN_EXISTING, 0, nullptr);
        if (file == INVALID_HANDLE_VALUE)
            return false;
        LARGE_INTEGER length{};
        if (!GetFileSizeEx(file, &length) || length.QuadPart != srvsurvey::InputCapacity)
        {
            CloseHandle(file);
            file = INVALID_HANDLE_VALUE;
            return false;
        }
        mapping = CreateFileMappingW(file, nullptr, PAGE_READWRITE, 0, 0, nullptr);
        if (mapping)
            data = static_cast<srvsurvey::InputHeader *>(
                MapViewOfFile(mapping, FILE_MAP_ALL_ACCESS, 0, 0, srvsurvey::InputCapacity));
        if (!data)
        {
            if (mapping)
                CloseHandle(mapping);
            mapping = nullptr;
            CloseHandle(file);
            file = INVALID_HANDLE_VALUE;
        }
        if (data && (data->eventSequence & 1u))
            InterlockedIncrement(reinterpret_cast<volatile LONG *>(&data->eventSequence));
        if (data && (data->vrButtonSequence & 1u))
            InterlockedIncrement(reinterpret_cast<volatile LONG *>(&data->vrButtonSequence));
        return data != nullptr;
    }
    bool Requested(int64_t now, bool &newPublisher)
    {
        newPublisher = false;
        edvrInput = false;
        vrShortcuts = false;
        if (!Open(now))
            return false;
        for (int attempt = 0; attempt < 3; ++attempt)
        {
            auto before = InterlockedCompareExchange(reinterpret_cast<volatile LONG *>(&data->controlSequence), 0, 0);
            if (before & 1)
                continue;
            uint32_t magic = data->magic, version = data->version, enabled = data->enabled;
            int64_t timestamp = data->controlTime;
            uint64_t token = data->generation;
            uint32_t frameInput = data->edvrInput;
            uint64_t optInGeneration = data->edvrGeneration;
            uint32_t shortcutFlag = data->vrShortcutsEnabled;
            MemoryBarrier();
            if (before != InterlockedCompareExchange(reinterpret_cast<volatile LONG *>(&data->controlSequence), 0, 0))
                continue;
            if (magic != srvsurvey::InputMagic || version != srvsurvey::InputVersion || timestamp <= 0 ||
                now < timestamp || now - timestamp > 3000)
                return false;
            newPublisher = generation != token;
            generation = token;
            edvrInput = frameInput == 1 && token != 0 && optInGeneration == token;
            vrShortcuts = shortcutFlag != 0;
            return enabled != 0;
        }
        return false;
    }
    bool EdvrInputRequested() const { return edvrInput; }
    bool VrShortcutsRequested() const { return vrShortcuts; }

    void Report(int64_t now, uint32_t state, XrResult error = XR_SUCCESS, uint32_t source = 0)
    {
        if (!Open(now))
            return;
        data->state = state;
        data->error = error;
        data->acknowledgedGeneration = generation;
        data->inputSource = source;
        data->sourceGeneration = generation;
        MemoryBarrier();
        InterlockedExchange64(reinterpret_cast<volatile LONG64 *>(&data->heartbeat), now);
    }
    void Write(std::span<const srvsurvey::PointerEvent> events)
    {
        if (!data || events.empty())
            return;
        auto *sequence = reinterpret_cast<volatile LONG *>(&data->eventSequence);
        InterlockedIncrement(sequence);
        uint32_t count = data->eventCount;
        for (const auto &event : events)
            data->events[count++ % srvsurvey::InputEventCapacity] = event;
        data->eventCount = count;
        MemoryBarrier();
        InterlockedIncrement(sequence);
    }
    void WriteVrButtons(std::span<const srvsurvey::VrShortcutButtonEvent> events)
    {
        if (!data || events.empty())
            return;
        auto *sequence = reinterpret_cast<volatile LONG *>(&data->vrButtonSequence);
        InterlockedIncrement(sequence);
        uint32_t count = data->vrButtonCount;
        for (const auto &event : events)
        {
            uint16_t packed = static_cast<uint16_t>((event.button & srvsurvey::VrButtonIndexMask) |
                                                    (event.pressed ? srvsurvey::VrButtonPressedFlag : 0u));
            data->vrButtonEvents[count++ % srvsurvey::VrButtonEventCapacity] = packed;
        }
        data->vrButtonCount = count;
        MemoryBarrier();
        InterlockedIncrement(sequence);
    }
};
