cmake_minimum_required(VERSION 3.25)

# PhoneAudioBridge wired capture backend.
#
# Audio-only fork of Mirract's C++ Core (RayrenSX/iPhoneMirror, GPL-3.0-only).
# Upstream revision: 641c55bc5a90fbe3d0e895b2188ec8e2823bde42 (v1.8.6-pre2).
#
# This project builds ONLY the native engine DLL and a synthetic WASAPI smoke
# executable. It does not build the Mirract GUI, wireless hosts, virtual camera,
# or the upstream test suite. See ../INTEGRATION.md for the rationale and the
# list of source files copied from upstream.

project(WiredAudioEngine VERSION 1.8.6 LANGUAGES CXX)

if(NOT WIN32 OR NOT CMAKE_SIZEOF_VOID_P EQUAL 8)
    message(FATAL_ERROR "WiredAudioEngine is a Windows x64-only build")
endif()

option(WIRED_BUILD_AUDIO_SMOKE "Build the synthetic PCM/WASAPI smoke executable" ON)

set(IPHONEMIRROR_VERSION "1.8.6-pre2+phoneaudiobridge.1")
set(IPHONEMIRROR_BASE_VERSION "1.8.6")
set(IPHONEMIRROR_FILE_VERSION "1,8,6,0")

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
# Upstream uses the static CRT, so the DLL has no VC++ redistributable
# dependency. Keep that so the runtime folder stays minimal.
set(CMAKE_MSVC_RUNTIME_LIBRARY "MultiThreaded$<$<CONFIG:Debug>:Debug>")

configure_file(
    "${CMAKE_CURRENT_SOURCE_DIR}/resources/WiredAudioEngine.rc.in"
    "${CMAKE_CURRENT_BINARY_DIR}/WiredAudioEngine.rc"
    @ONLY)

# Exact source list from upstream src/Core/CMakeLists.txt (the upstream test and
# tool executables are intentionally not built here).
set(WIRED_ENGINE_SOURCES
    "${CMAKE_CURRENT_BINARY_DIR}/WiredAudioEngine.rc"
    src/Core/src/CoreApi.cpp
    src/Core/src/Logging.cpp
    src/Core/src/Protocol/Plist.cpp
    src/Core/src/Protocol/QuickTimePacket.cpp
    src/Core/src/Protocol/QuickTimeSession.cpp
    src/Core/src/Transport/Socket.cpp
    src/Core/src/Transport/UsbMuxClient.cpp
    src/Core/src/Transport/QtUsbTransport.cpp
    src/Core/src/Transport/LibUsb0Transport.cpp
    src/Core/src/Device/AppleUsbDiscovery.cpp
    src/Core/src/Device/DeviceManager.cpp
    src/Core/src/Capture/CaptureSession.cpp
    src/Core/src/Capture/UsbOrientationMonitor.cpp
    src/Core/src/Capture/WirelessReceiverHub.cpp
    src/Core/src/Capture/WirelessCaptureSession.cpp
    src/Core/src/Media/H264.cpp
    src/Core/src/Media/BundledH264Decoder.cpp
    src/Core/src/Media/CoreMedia.cpp
    src/Core/src/Media/MediaFoundationDecoder.cpp
    src/Core/src/Media/ScreenContentGeometry.cpp
    src/Core/src/Audio/WasapiRenderer.cpp
    src/Core/src/Renderer/D3D11PreviewRenderer.cpp
    src/Core/src/Renderer/FrameGenerator.cpp
)

add_library(WiredAudioEngine SHARED ${WIRED_ENGINE_SOURCES})

# WIRED_AUDIO_ONLY enables the audio-only fork patch in CaptureSession.cpp and
# QuickTimeSession.cpp: no video decoder worker is started and video payloads
# are neither parsed for the decoder nor queued. See native/audio-only.patch.
target_compile_definitions(WiredAudioEngine PRIVATE
    IPHONEMIRROR_CORE_EXPORTS
    IPHONEMIRROR_CORE_VERSION="${IPHONEMIRROR_VERSION}"
    WIRED_AUDIO_ONLY=1
    UNICODE
    _UNICODE
    WIN32_LEAN_AND_MEAN
    NOMINMAX
)

target_compile_options(WiredAudioEngine PRIVATE
    /W4
    /permissive-
    /utf-8
    /EHsc
)

target_include_directories(WiredAudioEngine
    PUBLIC ${CMAKE_CURRENT_SOURCE_DIR}/src/Core/include
    PRIVATE
        ${CMAKE_CURRENT_SOURCE_DIR}/src/Core/src
        ${CMAKE_CURRENT_SOURCE_DIR}/src/WirelessHost
        ${CMAKE_CURRENT_SOURCE_DIR}/third_party/libusb/include
        ${CMAKE_CURRENT_SOURCE_DIR}/third_party/libusb-win32/include
        ${CMAKE_CURRENT_SOURCE_DIR}/third_party/onnxruntime
)

# Same link set as upstream src/Core/CMakeLists.txt. libusb0.dll is delay-loaded
# from System32 (it is installed together with the libusb0 filter driver), so
# the DLL loads and initializes even when that driver is absent.
target_link_libraries(WiredAudioEngine PRIVATE
    ws2_32
    bcrypt
    setupapi
    cfgmgr32
    advapi32
    shell32
    mfplat
    mf
    mfuuid
    wmcodecdspuuid
    d3d11
    d3d12
    d3dcompiler
    dcomp
    dxgi
    ole32
    avrt
    winhttp
    delayimp
    "${CMAKE_CURRENT_SOURCE_DIR}/third_party/libusb/lib/x64/libusb-1.0.lib"
    "${CMAKE_CURRENT_SOURCE_DIR}/third_party/libusb-win32/lib/x64/libusb0-dynamic.lib"
)
target_link_options(WiredAudioEngine PRIVATE /DELAYLOAD:libusb0.dll)

set_target_properties(WiredAudioEngine PROPERTIES
    OUTPUT_NAME "WiredAudioEngine"
    WINDOWS_EXPORT_ALL_SYMBOLS OFF
)

if(WIRED_BUILD_AUDIO_SMOKE)
    # Synthetic PCM -> WasapiRenderer smoke test. It compiles the same
    # WasapiRenderer.cpp translation unit that the engine DLL uses, so it
    # exercises the exact output path (event-driven shared WASAPI, default
    # render endpoint, conversion fallback) without a phone or the engine DLL.
    add_executable(WiredAudioSmoke
        "${CMAKE_CURRENT_SOURCE_DIR}/../smoke/native/audio_smoke.cpp"
        src/Core/src/Audio/WasapiRenderer.cpp
        src/Core/src/Media/CoreMedia.cpp
        src/Core/src/Media/H264.cpp
        src/Core/src/Protocol/QuickTimePacket.cpp
        src/Core/src/Logging.cpp
    )
    target_compile_definitions(WiredAudioSmoke PRIVATE
        UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX
    )
    target_compile_options(WiredAudioSmoke PRIVATE /W4 /permissive- /utf-8 /EHsc)
    target_include_directories(WiredAudioSmoke PRIVATE
        ${CMAKE_CURRENT_SOURCE_DIR}/src/Core/src
        ${CMAKE_CURRENT_SOURCE_DIR}/src/Core/include
    )
    target_link_libraries(WiredAudioSmoke PRIVATE
        bcrypt ole32 avrt advapi32
    )

    # Pure backend-order regression test. No USB, driver or phone access: it
    # only checks the decision table in Capture/UsbBackendSelection.h. This is
    # the regression test for the real-device failure where UsbDk was selected
    # ahead of libusb0 on a libusb0-filtered Apple USB stack.
    add_executable(WiredBackendSelectionTests
        "${CMAKE_CURRENT_SOURCE_DIR}/../smoke/native/backend_selection_test.cpp"
    )
    target_compile_definitions(WiredBackendSelectionTests PRIVATE
        UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX
    )
    target_compile_options(WiredBackendSelectionTests PRIVATE /W4 /permissive- /utf-8 /EHsc)
    target_include_directories(WiredBackendSelectionTests PRIVATE
        ${CMAKE_CURRENT_SOURCE_DIR}/src/Core/src
    )

    # Read-only live probe: loads the staged runtime DLL, initializes it,
    # enumerates devices and runs im_is_libusb0_device_available(). It never
    # calls im_start_capture* and never changes a USB configuration.
    add_executable(WiredLiveProbe
        "${CMAKE_CURRENT_SOURCE_DIR}/../smoke/native/live_probe.cpp"
    )
    target_compile_definitions(WiredLiveProbe PRIVATE
        UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX
    )
    target_compile_options(WiredLiveProbe PRIVATE /W4 /permissive- /utf-8 /EHsc)

    # OPT-IN real-device end-to-end capture test. NOT run by run-smoke.ps1: it
    # switches the attached iPhone's USB configuration to QuickTime and back via
    # the helper, waits for real audio packets, then always calls im_stop_capture.
    add_executable(WiredLiveCaptureTest
        "${CMAKE_CURRENT_SOURCE_DIR}/../smoke/native/live_capture_test.cpp"
    )
    target_compile_definitions(WiredLiveCaptureTest PRIVATE
        UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX
    )
    target_compile_options(WiredLiveCaptureTest PRIVATE /W4 /permissive- /utf-8 /EHsc)
endif()

# USB configuration-switch / reconnect helper. MUST be named exactly
# iPhoneMirror.UsbConfigurationSwitch.exe and live in the same directory as
# WiredAudioEngine.dll: Transport/LibUsb0Transport.cpp resolves
# "<dir of WiredAudioEngine.dll>\iPhoneMirror.UsbConfigurationSwitch.exe" and
# invokes "activate|restore <serial> <expected_qt_config> <topology>" or
# "reconnect <serial> <expected_qt_config> <topology> <deadline>".
# Without it a libusb0 capture fails at device re-enumeration with
# "USB configuration helper is missing" (-2102).
# Target definition copied from upstream src/Core/CMakeLists.txt
# (iPhoneMirror.UsbConfigurationSwitch); sources are upstream tools/*.cpp.
add_executable(iPhoneMirror.UsbConfigurationSwitch
    src/Core/tools/UsbConfigurationSwitch.cpp
    src/Core/tools/UsbDeviceReconnect.cpp
)
target_include_directories(iPhoneMirror.UsbConfigurationSwitch PRIVATE
    ${CMAKE_CURRENT_SOURCE_DIR}/src/Core/src
    ${CMAKE_CURRENT_SOURCE_DIR}/third_party/libusb-win32/include
)
target_compile_definitions(iPhoneMirror.UsbConfigurationSwitch PRIVATE
    UNICODE _UNICODE WIN32_LEAN_AND_MEAN NOMINMAX
)
target_compile_options(iPhoneMirror.UsbConfigurationSwitch PRIVATE
    /W4 /permissive- /utf-8 /EHsc
)
target_link_libraries(iPhoneMirror.UsbConfigurationSwitch PRIVATE
    cfgmgr32
    setupapi
    advapi32
    "${CMAKE_CURRENT_SOURCE_DIR}/third_party/libusb-win32/lib/x64/libusb0-dynamic.lib"
)

install(TARGETS WiredAudioEngine iPhoneMirror.UsbConfigurationSwitch RUNTIME DESTINATION .)
