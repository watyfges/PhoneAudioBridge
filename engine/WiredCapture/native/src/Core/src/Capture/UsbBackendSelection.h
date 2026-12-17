#pragma once

#include <algorithm>
#include <optional>
#include <vector>

namespace iPhoneMirror::capture {

// USB backends the capture preflight can try, in no particular order.
enum class UsbBackend {
    LibUsb1,
    UsbDk,
    LibUsb0,
};

namespace detail {

[[nodiscard]] constexpr const char* usb_backend_name(UsbBackend backend) noexcept {
    switch (backend) {
    case UsbBackend::LibUsb0: return "libusb0";
    case UsbBackend::UsbDk: return "usbdk";
    case UsbBackend::LibUsb1: return "libusb1";
    }
    return "unknown";
}

// Chooses the read-only preflight order for the USB backends.
//
// unsafe_filter_stack means device::inspect_apple_usb_filter_stack() found
// libusb0 in the selected Apple parent's UpperFilters together with Apple's
// lower/KMDF filters. Only the libusb0 filter owns the vendor capture interface
// in that configuration, and libusb1/UsbDk cannot follow the QuickTime PnP
// re-enumeration (they fail with "device not found" at activation). Upstream
// tried libusb1, then UsbDk, then libusb0; on machines where an unrelated
// software installed UsbDk (System32\UsbDkHelper.dll present, service running)
// UsbDk enumerates the normal-config Apple parent, wins the preflight, and the
// worker then fails. PhoneAudioBridge therefore keeps the safer non-libusb0
// backend as the first probe but moves libusb0 ahead of UsbDk.
//
// The "safe" (no libusb0 filter) order retains upstream's order: continue on
// the live session's backend first, then libusb0, then libusb1/UsbDk.
[[nodiscard]] inline std::vector<UsbBackend> plan_usb_backend_order(
    bool unsafe_filter_stack, bool use_usbdk,
    std::optional<UsbBackend> active_backend) {
    std::vector<UsbBackend> order;
    const auto append = [&order](UsbBackend backend) {
        if (std::find(order.begin(), order.end(), backend) == order.end())
            order.push_back(backend);
    };
    const auto preferred = use_usbdk ? UsbBackend::UsbDk : UsbBackend::LibUsb1;
    const auto secondary = use_usbdk ? UsbBackend::LibUsb1 : UsbBackend::UsbDk;
    if (unsafe_filter_stack) {
        append(preferred);
        // The device is bound to the libusb0 upper filter: libusb1 cannot see
        // it and UsbDk cannot complete the configuration transition. Try the
        // backend that owns the interface before UsbDk.
        append(UsbBackend::LibUsb0);
        append(secondary);
        if (active_backend) append(*active_backend);
    } else {
        if (active_backend) append(*active_backend);
        append(UsbBackend::LibUsb0);
        append(preferred);
        append(secondary);
    }
    return order;
}

// On a libusb0-filtered Apple parent, a backend other than libusb0 can only be
// used when the device is already in its QuickTime configuration and therefore
// needs no configuration switch through that foreign backend. A normal-Apple
// configuration candidate found by UsbDk/libusb1 must be rejected so the
// preflight reaches the libusb0 attempt that actually owns the interface.
[[nodiscard]] constexpr bool backend_needs_quicktime_activation_skip(
    bool unsafe_filter_stack, UsbBackend backend,
    bool quicktime_configuration_present) noexcept {
    return unsafe_filter_stack && backend != UsbBackend::LibUsb0 &&
        !quicktime_configuration_present;
}

} // namespace detail
} // namespace iPhoneMirror::capture
