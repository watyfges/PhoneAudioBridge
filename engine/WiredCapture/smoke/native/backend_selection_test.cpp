// Pure unit test for PhoneAudioBridge's USB backend ordering decision.
//
// Regression: with a libusb0-filtered Apple parent (unsafe_filter_stack=true)
// and unrelated UsbDk software installed, upstream's order libusb1 -> UsbDk ->
// libusb0 selected UsbDk, which cannot follow the QuickTime PnP transition.
// The fix must place libusb0 before UsbDk on that stack while leaving the
// upstream order for safe stacks (and the first non-libusb0 probe) intact.
//
// No USB, driver or phone access: pure header logic only.

#include "Capture/UsbBackendSelection.h"

#include <cstdio>
#include <initializer_list>
#include <string>
#include <vector>

using iPhoneMirror::capture::UsbBackend;
using iPhoneMirror::capture::detail::backend_needs_quicktime_activation_skip;
using iPhoneMirror::capture::detail::plan_usb_backend_order;

namespace {

int failures = 0;
int checks = 0;

std::string names(const std::vector<UsbBackend>& order) {
    std::string text;
    for (const auto backend : order) {
        if (!text.empty()) text += ',';
        text += iPhoneMirror::capture::detail::usb_backend_name(backend);
    }
    return text;
}

std::string expected_names(std::initializer_list<UsbBackend> expected) {
    return names(std::vector<UsbBackend>(expected));
}

void expect_order(const char* label, const std::vector<UsbBackend>& actual,
    std::initializer_list<UsbBackend> expected) {
    ++checks;
    const auto wanted = expected_names(expected);
    const auto got = names(actual);
    if (got == wanted) {
        std::printf("[PASS] %s -> %s\n", label, got.c_str());
    } else {
        ++failures;
        std::printf("[FAIL] %s -> got [%s], expected [%s]\n", label, got.c_str(), wanted.c_str());
    }
}

void expect_bool(const char* label, bool actual, bool expected) {
    ++checks;
    if (actual == expected) {
        std::printf("[PASS] %s = %s\n", label, actual ? "true" : "false");
    } else {
        ++failures;
        std::printf("[FAIL] %s = %s, expected %s\n", label, actual ? "true" : "false",
            expected ? "true" : "false");
    }
}

std::size_t index_of(const std::vector<UsbBackend>& order, UsbBackend backend) {
    for (std::size_t index = 0; index < order.size(); ++index)
        if (order[index] == backend) return index;
    return order.size();
}

} // namespace

int main() {
    using B = UsbBackend;
    std::printf("WiredBackendSelectionTests — pure backend-order regression test (no USB/phone access)\n");

    // The production call from CaptureSession::start uses use_usbdk=false
    // (CoreApi::start_capture_locked calls CaptureSession::start(false)).
    const auto filtered = plan_usb_backend_order(true, false, std::nullopt);
    expect_order("unsafe/libusb0-filtered stack, use_usbdk=false, no active backend", filtered,
        {B::LibUsb1, B::LibUsb0, B::UsbDk});
    ++checks;
    if (index_of(filtered, B::LibUsb0) < index_of(filtered, B::UsbDk)) {
        std::printf("[PASS] REGRESSION CASE: libusb0 precedes UsbDk on a libusb0-filtered stack\n");
    } else {
        ++failures;
        std::printf("[FAIL] REGRESSION CASE: UsbDk still precedes libusb0 on a libusb0-filtered stack\n");
    }
    expect_order("unsafe stack, use_usbdk=true", plan_usb_backend_order(true, true, std::nullopt),
        {B::UsbDk, B::LibUsb0, B::LibUsb1});
    expect_order("unsafe stack, active=UsbDk (dedupe, libusb0 still before UsbDk)",
        plan_usb_backend_order(true, false, B::UsbDk), {B::LibUsb1, B::LibUsb0, B::UsbDk});
    expect_order("unsafe stack, active=libusb1", plan_usb_backend_order(true, false, B::LibUsb1),
        {B::LibUsb1, B::LibUsb0, B::UsbDk});

    // Safe stacks (no libusb0 upper filter) keep upstream's order.
    expect_order("safe stack, use_usbdk=false, no active backend",
        plan_usb_backend_order(false, false, std::nullopt), {B::LibUsb0, B::LibUsb1, B::UsbDk});
    expect_order("safe stack, use_usbdk=true, no active backend",
        plan_usb_backend_order(false, true, std::nullopt), {B::LibUsb0, B::UsbDk, B::LibUsb1});
    expect_order("safe stack, active=UsbDk (continue on live backend)",
        plan_usb_backend_order(false, false, B::UsbDk), {B::UsbDk, B::LibUsb0, B::LibUsb1});
    expect_order("safe stack, active=libusb0", plan_usb_backend_order(false, false, B::LibUsb0),
        {B::LibUsb0, B::LibUsb1, B::UsbDk});

    // Guard that rejects non-libusb0 candidates which would have to switch a
    // libusb0-filtered device into the QuickTime configuration.
    expect_bool("skip activation: unsafe + UsbDk + normal config (no QT descriptor)",
        backend_needs_quicktime_activation_skip(true, B::UsbDk, false), true);
    expect_bool("skip activation: unsafe + libusb1 + normal config",
        backend_needs_quicktime_activation_skip(true, B::LibUsb1, false), true);
    expect_bool("allow: unsafe + UsbDk + already QuickTime config",
        backend_needs_quicktime_activation_skip(true, B::UsbDk, true), false);
    expect_bool("allow: unsafe + libusb0 + normal config (owner of the filter interface)",
        backend_needs_quicktime_activation_skip(true, B::LibUsb0, false), false);
    expect_bool("allow: safe stack + UsbDk + normal config (upstream behavior)",
        backend_needs_quicktime_activation_skip(false, B::UsbDk, false), false);

    std::printf("SUMMARY checks=%d failed=%d\n", checks, failures);
    if (failures == 0) {
        std::printf("RESULT PASS\n");
        return 0;
    }
    std::printf("RESULT FAIL\n");
    return 1;
}
