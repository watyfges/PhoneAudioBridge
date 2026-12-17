// WiredLiveProbe — READ-ONLY live diagnostic for the wired iPhone backend.
//
// Loads runtime\WiredAudioEngine.dll, initializes it, enumerates Apple devices
// through usbmux, and runs the engine's documented read-only exact-serial
// libusb0 probe (im_is_libusb0_device_available). It deliberately does NOT
// call im_start_capture* / im_session_create: no USB configuration switch,
// no interface claim, no QuickTime handshake and no audio capture happen.
//
// Usage: WiredLiveProbe.exe [path\to\WiredAudioEngine.dll]
//   exit 0 = at least one attached iPhone is reachable through libusb0 (read-only probe true)
//   exit 2 = device enumerated but the libusb0 probe returned false
//   exit 3 = no Apple device enumerated
//   exit 1 = load/init/enumeration error
//
// The probe mirrors the CoreApi.h struct layouts of native API version 18
// (same offsets the C# wrapper validates: 1184 / 1136 bytes).

#include <Windows.h>

#include <cstdint>
#include <cstdio>
#include <string>
#include <vector>

namespace {

constexpr std::size_t MaxUdid = 128;
constexpr std::size_t MaxName = 128;
constexpr std::size_t MaxProductType = 64;
constexpr std::size_t MaxOsVersion = 32;
constexpr std::size_t MaxConnectionType = 32;
constexpr std::size_t MaxStatus = 192;
constexpr std::size_t MaxDiagnostic = 512;
constexpr std::uint32_t ApiVersion = 18;

struct DeviceInfo {
    std::uint32_t struct_size;
    std::uint32_t api_version;
    std::uint32_t device_id;
    std::uint32_t mux_port;
    std::int32_t state;
    std::int32_t usb_connected;
    std::int32_t pair_record_present;
    std::int32_t lockdown_accessible;
    wchar_t udid[MaxUdid];
    wchar_t name[MaxName];
    wchar_t product_type[MaxProductType];
    wchar_t os_version[MaxOsVersion];
    wchar_t connection_type[MaxConnectionType];
    wchar_t status[MaxStatus];
};

struct EnvironmentInfo {
    std::uint32_t struct_size;
    std::uint32_t api_version;
    std::int32_t apple_mobile_device_service_installed;
    std::int32_t apple_mobile_device_service_running;
    std::int32_t standard_usbmux_available;
    std::int32_t capture_usbmux_available;
    std::uint32_t physical_apple_usb_devices;
    wchar_t diagnostic[MaxDiagnostic];
    std::int32_t libusb_runtime_available;
    std::int32_t usbdk_backend_available;
    std::uint32_t libusb_apple_devices;
    wchar_t libusb_version[32];
    std::int32_t usbdk_backend_known;
    std::int32_t libusb_apple_devices_known;
};

static_assert(sizeof(DeviceInfo) == 1184, "DeviceInfo must match CoreApi.h API v18");
static_assert(sizeof(EnvironmentInfo) == 1136, "EnvironmentInfo must match CoreApi.h API v18");

using ApiVersionFn = std::uint32_t (*)();
using InitializeFn = std::int32_t (*)();
using ShutdownFn = void (*)();
using GetEnvironmentFn = std::int32_t (*)(EnvironmentInfo*);
using RefreshDevicesFn = std::int32_t (*)(DeviceInfo*, std::uint32_t*);
using IsLibusb0AvailableFn = std::int32_t (*)(const wchar_t*, std::int32_t*);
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
    const auto length = GetModuleFileNameW(nullptr, path.data(),
        static_cast<DWORD>(path.size()));
    path.resize(length);
    const auto separator = path.find_last_of(L"\\/");
    return separator == std::wstring::npos ? std::wstring() : path.substr(0, separator);
}

bool regular_file_exists(const std::wstring& path) {
    const auto attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

} // namespace

int wmain(int argc, wchar_t** argv) {
    SetConsoleOutputCP(CP_UTF8);
    std::printf("WiredLiveProbe — READ-ONLY live probe (im_start_capture* is NOT called; no USB configuration change)\n");

    std::wstring dllPath;
    if (argc > 1 && argv[1][0]) {
        dllPath = argv[1];
    } else {
        dllPath = executable_directory() + L"\\..\\..\\runtime\\WiredAudioEngine.dll";
    }
    std::printf("dll=%s\n", narrow(dllPath.c_str()).c_str());
    const auto helperPath = std::wstring(L"C:\\Windows\\System32\\UsbDkHelper.dll");
    std::printf("usbdk_helper_file_present=%s (informational: unrelated UsbDk software; not used by this backend fix)\n",
        regular_file_exists(helperPath) ? "true" : "false");

    const auto module = LoadLibraryExW(dllPath.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!module) {
        std::printf("RESULT ERROR: LoadLibraryEx failed error=%lu\n", GetLastError());
        return 1;
    }
    const auto api_version = reinterpret_cast<ApiVersionFn>(GetProcAddress(module, "im_api_version"));
    const auto initialize = reinterpret_cast<InitializeFn>(GetProcAddress(module, "im_initialize"));
    const auto shutdown = reinterpret_cast<ShutdownFn>(GetProcAddress(module, "im_shutdown"));
    const auto get_environment = reinterpret_cast<GetEnvironmentFn>(GetProcAddress(module, "im_get_environment"));
    const auto refresh_devices = reinterpret_cast<RefreshDevicesFn>(GetProcAddress(module, "im_refresh_devices"));
    const auto is_libusb0_available = reinterpret_cast<IsLibusb0AvailableFn>(GetProcAddress(module, "im_is_libusb0_device_available"));
    const auto last_error = reinterpret_cast<LastErrorFn>(GetProcAddress(module, "im_last_error"));
    if (!api_version || !initialize || !shutdown || !get_environment || !refresh_devices ||
        !is_libusb0_available || !last_error) {
        std::printf("RESULT ERROR: required export missing\n");
        return 1;
    }
    const auto native_error = [&]() {
        const auto* text = last_error();
        return narrow(text);
    };

    std::printf("im_api_version=%u (expected %u)\n", api_version(), ApiVersion);
    if (api_version() != ApiVersion) {
        std::printf("RESULT ERROR: API version mismatch\n");
        return 1;
    }
    const auto init_result = initialize();
    std::printf("im_initialize=%d\n", init_result);
    if (init_result != 0) {
        std::printf("native_error=%s\nRESULT ERROR: initialize failed\n", native_error().c_str());
        return 1;
    }

    EnvironmentInfo environment{};
    environment.struct_size = sizeof(environment);
    const auto env_result = get_environment(&environment);
    std::printf("im_get_environment=%d\n", env_result);
    if (env_result == 0) {
        std::printf("environment: amds_installed=%d amds_running=%d usbmux_standard=%d usbmux_capture=%d physical_apple_usb_devices=%u\n",
            environment.apple_mobile_device_service_installed,
            environment.apple_mobile_device_service_running,
            environment.standard_usbmux_available,
            environment.capture_usbmux_available,
            environment.physical_apple_usb_devices);
        std::printf("environment: libusb_runtime_available=%d usbdk_backend_available=%d usbdk_backend_known=%d libusb_apple_devices=%u known=%d libusb_version=%s\n",
            environment.libusb_runtime_available, environment.usbdk_backend_available,
            environment.usbdk_backend_known, environment.libusb_apple_devices,
            environment.libusb_apple_devices_known, narrow(environment.libusb_version).c_str());
        std::printf("environment_diagnostic=%s\n", narrow(environment.diagnostic).c_str());
    } else {
        std::printf("native_error=%s\n", native_error().c_str());
    }

    std::uint32_t count = 0;
    std::int32_t refresh_result = refresh_devices(nullptr, &count);
    if (refresh_result != 0) {
        std::printf("im_refresh_devices(count query)=%d native_error=%s\n", refresh_result, native_error().c_str());
        shutdown();
        return 1;
    }
    std::printf("usbmux_device_count=%u\n", count);
    std::vector<DeviceInfo> devices(count);
    for (auto& device : devices) {
        device = {};
        device.struct_size = sizeof(device);
    }
    std::uint32_t capacity = count;
    if (count != 0) {
        refresh_result = refresh_devices(devices.data(), &capacity);
        std::printf("im_refresh_devices=%d returned=%u\n", refresh_result, capacity);
        if (refresh_result != 0) {
            std::printf("native_error=%s\n", native_error().c_str());
            shutdown();
            return 1;
        }
    }

    bool any_libusb0_available = false;
    for (std::uint32_t index = 0; index < capacity && index < devices.size(); ++index) {
        const auto& device = devices[index];
        std::printf("device[%u]: udid=%s name=%s product=%s os=%s connection=%s state=%d usb_connected=%d\n",
            index, narrow(device.udid).c_str(), narrow(device.name).c_str(),
            narrow(device.product_type).c_str(), narrow(device.os_version).c_str(),
            narrow(device.connection_type).c_str(), device.state, device.usb_connected);
        std::int32_t available = 0;
        const auto probe_result = is_libusb0_available(device.udid, &available);
        std::printf("device[%u]: im_is_libusb0_device_available rc=%d available=%d (READ-ONLY descriptor probe)\n",
            index, probe_result, available);
        if (probe_result != 0)
            std::printf("device[%u]: native_error=%s\n", index, native_error().c_str());
        any_libusb0_available = any_libusb0_available || (probe_result == 0 && available != 0);
    }

    shutdown();
    FreeLibrary(module);

    if (capacity == 0) {
        std::printf("RESULT NO_DEVICE: no Apple device enumerated by usbmux (nothing to probe)\n");
        return 3;
    }
    if (any_libusb0_available) {
        std::printf("RESULT LIVEPROBE PASS: attached device enumerated and libusb0 can open it (read-only); backend fix select libusb0 before UsbDk on a libusb0-filtered stack\n");
        return 0;
    }
    std::printf("RESULT LIVEPROBE DEVICE_PRESENT_BUT_LIBUSB0_UNAVAILABLE\n");
    return 2;
}
