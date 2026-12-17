// WiredLiveCaptureTest — OPT-IN real-device end-to-end test for the wired USB
// audio backend. This DOES start a capture: it activates the QuickTime USB
// configuration through the helper, waits for real audio packets, then always
// calls im_stop_capture() so the engine restores the normal Apple USB stack.
//
// Use only when:
//   * an iPhone/iPad is attached, unlocked and trusted,
//   * no other capture app/session is running,
//   * it is acceptable that the USB configuration switches to QuickTime and back.
//
// It is NOT part of run-smoke.ps1 and never runs automatically.
//
// Usage:
//   WiredLiveCaptureTest.exe [--dll <path>] [--udid <udid>] [--log <path>]
//                            [--volume <0..1>] [--timeout <seconds>]
//
// Exit codes: 0 = start OK and real audio packets arrived; 4 = start OK but no
// audio packets before timeout; 1 = start/load error; 5 = stop/restore warning.

#include <Windows.h>

#include <algorithm>
#include <cstdint>
#include <cstdio>
#include <string>
#include <vector>

namespace {

constexpr std::uint32_t ApiVersion = 18;

struct DeviceInfo {
    std::uint32_t struct_size, api_version, device_id, mux_port;
    std::int32_t state, usb_connected, pair_record_present, lockdown_accessible;
    wchar_t udid[128], name[128], product_type[64], os_version[32],
        connection_type[32], status[192];
};

struct CaptureOptions {
    std::uint32_t struct_size;
    std::uint32_t api_version;
    std::uint32_t requested_width;
    std::uint32_t requested_height;
    std::uint32_t target_fps;
    std::int32_t play_audio;
    float audio_volume;
    std::uint32_t reserved0, reserved1, reserved2, reserved3, reserved4;
};
static_assert(sizeof(CaptureOptions) == 48, "CaptureOptions must match CoreApi.h API v18");

struct CaptureStatus {
    std::uint32_t struct_size, api_version;
    std::int32_t state;
    std::uint32_t width, height;
    double fps, latency_ms;
    std::uint64_t video_frames, audio_packets;
    std::uint32_t audio_sample_rate, audio_channels;
    std::int32_t failure_kind, failure_stage, error_code;
    wchar_t message[192];
};
static_assert(sizeof(CaptureStatus) == 464, "CaptureStatus must match CoreApi.h API v18");
static_assert(sizeof(DeviceInfo) == 1184, "DeviceInfo must match CoreApi.h API v18");

using ApiVersionFn = std::uint32_t (*)();
using InitializeFn = std::int32_t (*)();
using ShutdownFn = void (*)();
using RefreshDevicesFn = std::int32_t (*)(DeviceInfo*, std::uint32_t*);
using StartCaptureFn = std::int32_t (*)(const wchar_t*, const CaptureOptions*);
using StopCaptureFn = std::int32_t (*)();
using GetCaptureStatusFn = std::int32_t (*)(CaptureStatus*);
using LastErrorFn = const wchar_t* (*)();

std::string narrow(const wchar_t* text) {
    if (!text || !*text) return {};
    const int length = WideCharToMultiByte(CP_UTF8, 0, text, -1, nullptr, 0, nullptr, nullptr);
    if (length <= 1) return {};
    std::string result(static_cast<std::size_t>(length - 1), '\0');
    WideCharToMultiByte(CP_UTF8, 0, text, -1, result.data(), length, nullptr, nullptr);
    return result;
}

std::wstring executable_directory() {
    std::wstring path(32768, L'\0');
    const auto length = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
    path.resize(length);
    const auto separator = path.find_last_of(L"\\/");
    return separator == std::wstring::npos ? std::wstring() : path.substr(0, separator);
}

const char* state_name(std::int32_t state) {
    switch (state) {
    case 0: return "Idle";
    case 1: return "ActivatingUsb";
    case 2: return "WaitingForDevice";
    case 3: return "Handshaking";
    case 4: return "Streaming";
    case 5: return "Stopping";
    case 6: return "Stopped";
    case 7: return "Error";
    default: return "?";
    }
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    SetConsoleOutputCP(CP_UTF8);
    std::wstring dllPath, udid, logPath;
    double volume = 0.7;
    int timeout_seconds = 45;
    for (int index = 1; index < argc; ++index) {
        const std::wstring_view argument(argv[index]);
        const auto next = [&](std::wstring& target) {
            if (index + 1 >= argc) return false;
            target = argv[++index];
            return true;
        };
        if (argument == L"--dll") { if (!next(dllPath)) return 1; }
        else if (argument == L"--udid") { if (!next(udid)) return 1; }
        else if (argument == L"--log") { if (!next(logPath)) return 1; }
        else if (argument == L"--volume") { if (index + 1 < argc) volume = _wtof(argv[++index]); }
        else if (argument == L"--timeout") { if (index + 1 < argc) timeout_seconds = _wtoi(argv[++index]); }
    }
    if (dllPath.empty()) dllPath = executable_directory() + L"\\..\\..\\runtime\\WiredAudioEngine.dll";
    if (logPath.empty()) logPath = executable_directory() + L"\\..\\evidence\\live-capture-native.log";

    std::printf("WiredLiveCaptureTest — OPT-IN real-device end-to-end capture test (USB configuration is switched to QuickTime and restored on Stop)\n");
    std::printf("dll=%s\n", narrow(dllPath.c_str()).c_str());
    std::printf("native_log=%s\n", narrow(logPath.c_str()).c_str());
    SetEnvironmentVariableW(L"IPHONE_MIRROR_LOG_FILE", logPath.c_str());

    const auto module = LoadLibraryExW(dllPath.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!module) {
        std::printf("RESULT ERROR: LoadLibraryEx failed error=%lu\n", GetLastError());
        return 1;
    }
    const auto api_version = reinterpret_cast<ApiVersionFn>(GetProcAddress(module, "im_api_version"));
    const auto initialize = reinterpret_cast<InitializeFn>(GetProcAddress(module, "im_initialize"));
    const auto shutdown = reinterpret_cast<ShutdownFn>(GetProcAddress(module, "im_shutdown"));
    const auto refresh_devices = reinterpret_cast<RefreshDevicesFn>(GetProcAddress(module, "im_refresh_devices"));
    const auto start_capture = reinterpret_cast<StartCaptureFn>(GetProcAddress(module, "im_start_capture_with_options"));
    const auto stop_capture = reinterpret_cast<StopCaptureFn>(GetProcAddress(module, "im_stop_capture"));
    const auto get_status = reinterpret_cast<GetCaptureStatusFn>(GetProcAddress(module, "im_get_capture_status"));
    const auto last_error = reinterpret_cast<LastErrorFn>(GetProcAddress(module, "im_last_error"));
    if (!api_version || !initialize || !shutdown || !refresh_devices || !start_capture ||
        !stop_capture || !get_status || !last_error) {
        std::printf("RESULT ERROR: required export missing\n");
        return 1;
    }
    const auto native_error = [&]() { return narrow(last_error()); };
    std::printf("im_api_version=%u\n", api_version());
    if (initialize() != 0) {
        std::printf("RESULT ERROR: im_initialize failed: %s\n", native_error().c_str());
        return 1;
    }

    std::uint32_t count = 0;
    if (refresh_devices(nullptr, &count) != 0 || count == 0) {
        std::printf("RESULT ERROR: no enumerated device (count=%u): %s\n", count, native_error().c_str());
        shutdown();
        return 1;
    }
    std::vector<DeviceInfo> devices(count);
    for (auto& device : devices) { device = {}; device.struct_size = sizeof(device); }
    std::uint32_t capacity = count;
    if (refresh_devices(devices.data(), &capacity) != 0 || capacity == 0) {
        std::printf("RESULT ERROR: device query failed: %s\n", native_error().c_str());
        shutdown();
        return 1;
    }
    std::wstring selected_udid = udid;
    for (std::uint32_t index = 0; index < capacity && index < devices.size(); ++index) {
        std::printf("device[%u]: udid=%s name=%s product=%s os=%s state=%d usb=%d\n", index,
            narrow(devices[index].udid).c_str(), narrow(devices[index].name).c_str(),
            narrow(devices[index].product_type).c_str(), narrow(devices[index].os_version).c_str(),
            devices[index].state, devices[index].usb_connected);
        if (selected_udid.empty()) selected_udid = devices[index].udid;
    }
    if (selected_udid.empty()) {
        std::printf("RESULT ERROR: no usable device udid\n");
        shutdown();
        return 1;
    }
    std::printf("selected_udid=%s\n", narrow(selected_udid.c_str()).c_str());

    CaptureOptions options{};
    options.struct_size = sizeof(options);
    options.api_version = ApiVersion;
    options.requested_width = 0;
    options.requested_height = 0;
    options.target_fps = 0;
    options.play_audio = 1;
    options.audio_volume = static_cast<float>(volume < 0 ? 0 : (volume > 1 ? 1 : volume));
    options.reserved0 = 0;
    options.reserved1 = 0;
    options.reserved2 = 0; // compatible / Demo QuickTime mode
    options.reserved3 = 0;
    options.reserved4 = 0;

    const auto started_at = GetTickCount64();
    const auto start_result = start_capture(selected_udid.c_str(), &options);
    std::printf("im_start_capture_with_options=%d elapsed_ms=%llu native_error=%s\n",
        start_result, static_cast<unsigned long long>(GetTickCount64() - started_at),
        native_error().c_str());
    if (start_result != 0) {
        std::printf("RESULT FAIL START: engine rejected the session\n");
        shutdown();
        return 1;
    }

    // Poll for real audio. Keep running a few seconds after the first audio
    // packet to confirm continuity, then Stop.
    bool saw_streaming = false;
    bool saw_audio = false;
    std::uint64_t max_audio_packets = 0;
    std::uint32_t sample_rate = 0, channels = 0;
    std::int32_t final_state = -1;
    std::string final_message;
    const auto deadline = GetTickCount64() + static_cast<unsigned long long>(timeout_seconds) * 1000;
    std::uint64_t audio_seen_at = 0;
    while (GetTickCount64() < deadline) {
        CaptureStatus status{};
        status.struct_size = sizeof(status);
        const auto status_result = get_status(&status);
        if (status_result == 0) {
            if (status.state != final_state || status.audio_packets != max_audio_packets) {
                std::printf("status state=%s(%d) audio_packets=%llu rate=%u channels=%u failure_kind=%d failure_stage=%d error_code=%d message=%s\n",
                    state_name(status.state), status.state,
                    static_cast<unsigned long long>(status.audio_packets),
                    status.audio_sample_rate, status.audio_channels,
                    status.failure_kind, status.failure_stage, status.error_code,
                    narrow(status.message).c_str());
            }
            final_state = status.state;
            final_message = narrow(status.message);
            if (status.audio_packets > 0) {
                if (!saw_audio) audio_seen_at = GetTickCount64();
                saw_audio = true;
            }
            max_audio_packets = (std::max)(max_audio_packets, status.audio_packets);
            if (status.audio_sample_rate) sample_rate = status.audio_sample_rate;
            if (status.audio_channels) channels = status.audio_channels;
            if (status.state == 4) saw_streaming = true;
            if (status.state == 7) {
                std::printf("capture_error message=%s\n", narrow(status.message).c_str());
                break;
            }
            if (saw_audio && audio_seen_at != 0 && GetTickCount64() - audio_seen_at >= 3000) break;
        }
        Sleep(500);
    }

    // Always stop: this is what restores the normal Apple USB configuration.
    std::printf("stopping capture (this performs the USB configuration restore)...\n");
    const auto stop_result = stop_capture();
    std::printf("im_stop_capture=%d native_error=%s\n", stop_result, native_error().c_str());
    CaptureStatus final_status{};
    final_status.struct_size = sizeof(final_status);
    if (get_status(&final_status) == 0) {
        std::printf("final_status state=%s(%d) audio_packets=%llu failure_kind=%d failure_stage=%d error_code=%d message=%s\n",
            state_name(final_status.state), final_status.state,
            static_cast<unsigned long long>(final_status.audio_packets),
            final_status.failure_kind, final_status.failure_stage, final_status.error_code,
            narrow(final_status.message).c_str());
        final_state = final_status.state;
    }
    shutdown();
    FreeLibrary(module);

    std::printf("SUMMARY start_ok=true reached_streaming=%s saw_audio=%s max_audio_packets=%llu sample_rate=%u channels=%u stop_result=%d final_state=%s\n",
        saw_streaming ? "true" : "false", saw_audio ? "true" : "false",
        static_cast<unsigned long long>(max_audio_packets), sample_rate, channels,
        stop_result, state_name(final_state));
    if (stop_result != 0) {
        std::printf("RESULT WARN STOP: stop/restore returned %d; check the phone is back in normal Apple USB mode\n", stop_result);
        return 5;
    }
    if (saw_audio && max_audio_packets > 0) {
        std::printf("RESULT LIVE CAPTURE PASS: real audio packets received and capture stopped/restored\n");
        return 0;
    }
    std::printf("RESULT LIVE CAPTURE NO_AUDIO: session started but no audio packets arrived before timeout\n");
    return 4;
}
