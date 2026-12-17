// Synthetic PCM -> WASAPI smoke test for the PhoneAudioBridge wired backend.
//
// Builds against the SAME WasapiRenderer.cpp translation unit that
// WiredAudioEngine.dll is compiled from. It feeds a generated 48 kHz / stereo /
// S16 PCM tone through the renderer's startup queue and event-driven shared
// WASAPI thread exactly like CaptureSession does for real QuickTime EAT!
// packets, then checks that every frame was consumed by the default Windows
// endpoint without drops.
//
// No iPhone, USB driver, or audio-capture device is required. A default render
// endpoint is required; on a headless machine the tool exits with code 2 and
// says so. The tone is intentionally quiet (about -26 dBFS).

#include "Audio/WasapiRenderer.h"
#include "Logging.h"

#include <Windows.h>

#include <algorithm>
#include <chrono>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>
#include <thread>
#include <vector>

namespace {

constexpr std::uint32_t kSampleRate = 48000;
constexpr std::uint32_t kChannels = 2;
constexpr std::uint32_t kBits = 16;
constexpr std::uint32_t kBytesPerFrame = kChannels * (kBits / 8);
constexpr std::uint32_t kPacketFrames = 1024; // upstream default EAT packet
constexpr std::uint32_t kTotalFrames = kSampleRate * 3 / 2; // 1.5 seconds
constexpr double kToneHz = 440.0;
constexpr double kAmplitude = 0.08; // ~-22 dBFS before the 0.5 renderer gain
constexpr float kVolume = 0.5F;

std::vector<std::uint8_t> make_tone_packet(std::uint32_t first_frame,
    std::uint32_t frames) {
    std::vector<std::uint8_t> bytes(static_cast<std::size_t>(frames) * kBytesPerFrame);
    auto* samples = reinterpret_cast<std::int16_t*>(bytes.data());
    constexpr double kTwoPi = 6.283185307179586476925286766559;
    for (std::uint32_t frame = 0; frame < frames; ++frame) {
        const double t = static_cast<double>(first_frame + frame) / kSampleRate;
        const auto value = static_cast<std::int16_t>(
            std::lround(std::sin(kTwoPi * kToneHz * t) * kAmplitude * 32767.0));
        for (std::uint32_t channel = 0; channel < kChannels; ++channel)
            samples[frame * kChannels + channel] = value;
    }
    return bytes;
}

const char* state_word(bool value) { return value ? "yes" : "no"; }

} // namespace

int wmain() {
    using namespace std::chrono_literals;
    using iPhoneMirror::audio::PlaybackBuffer;
    using iPhoneMirror::audio::WasapiRenderer;

    iPhoneMirror::logging::initialize();
    std::printf("wired-audio-smoke: synthetic 48 kHz / stereo / S16 PCM -> default WASAPI render endpoint\n");
    std::printf("wired-audio-smoke: tone=%.0f Hz amplitude=%.2f volume=%.2f frames=%u\n",
        kToneHz, kAmplitude, static_cast<double>(kVolume), kTotalFrames);
    std::printf("wired-audio-smoke: pid=%lu\n", static_cast<unsigned long>(GetCurrentProcessId()));
    std::fflush(stdout);

    const iPhoneMirror::coremedia::AudioStreamBasicDescription format{
        .sample_rate = kSampleRate,
        .format_id = 0x6c70636dU,             // 'lpcm'
        .format_flags = 1U << 2U,             // signed integer, packed, little endian
        .bytes_per_packet = kBytesPerFrame,
        .frames_per_packet = 1,
        .bytes_per_frame = kBytesPerFrame,
        .channels_per_frame = kChannels,
        .bits_per_channel = kBits,
    };

    try {
        WasapiRenderer renderer(format, true, kVolume, iPhoneMirror::audio::WasapiBufferingMode::LowLatency,
            PlaybackBuffer::Default);

        const auto started = std::chrono::steady_clock::now();
        // Phase 1: prime the renderer's startup queue (3 x 1024 frames = 64 ms),
        // then wait until its WASAPI endpoint is running. The live capture path
        // cannot wait, so on machines with slow endpoint initialization its
        // startup overflow policy may drop a few initial packets; the smoke
        // isolates steady-state PCM delivery from that one-off transient.
        for (int index = 0; index < 3; ++index) {
            renderer.enqueue(make_tone_packet(static_cast<std::uint32_t>(index) * kPacketFrames,
                kPacketFrames));
        }
        auto startup_deadline = std::chrono::steady_clock::now() + 5s;
        iPhoneMirror::audio::PlaybackStats startup_stats{};
        while (std::chrono::steady_clock::now() < startup_deadline) {
            startup_stats = renderer.stats();
            if (startup_stats.active) break;
            std::this_thread::sleep_for(5ms);
        }
        const auto startup_wait_ms = std::chrono::duration<double, std::milli>(
            std::chrono::steady_clock::now() - started).count();
        std::printf("wired-audio-smoke: startup active=%s wait_ms=%.1f startup_dropped_frames=%llu\n",
            state_word(startup_stats.active), startup_wait_ms,
            static_cast<unsigned long long>(startup_stats.dropped_frames));
        if (!startup_stats.active) {
            std::printf("wired-audio-smoke: RESULT FAIL (renderer never became active; endpoint init or startup did not complete)\n");
            renderer.stop();
            iPhoneMirror::logging::shutdown();
            return 1;
        }

        // Phase 2: pace the remaining PCM at the real 48 kHz packet cadence.
        std::uint32_t sent_frames = 3 * kPacketFrames;
        auto next_packet_at = std::chrono::steady_clock::now();
        while (sent_frames < kTotalFrames) {
            const auto frames = std::min(kPacketFrames, kTotalFrames - sent_frames);
            renderer.enqueue(make_tone_packet(sent_frames, frames));
            sent_frames += frames;
            next_packet_at += std::chrono::microseconds(
                static_cast<std::int64_t>(frames) * 1'000'000 / kSampleRate);
            const auto now = std::chrono::steady_clock::now();
            if (next_packet_at > now) std::this_thread::sleep_until(next_packet_at);
        }
        const auto feed_ms = std::chrono::duration<double, std::milli>(
            std::chrono::steady_clock::now() - started).count();

        // Wait for the renderer thread to consume the complete tone, then stop
        // the endpoint before trailing idle polling inflates underrun counters.
        const auto deadline = std::chrono::steady_clock::now() + 5s;
        iPhoneMirror::audio::PlaybackStats stats{};
        do {
            stats = renderer.stats();
            if (stats.rendered_frames >= kTotalFrames) break;
            std::this_thread::sleep_for(5ms);
        } while (std::chrono::steady_clock::now() < deadline);
        renderer.stop();
        stats = renderer.stats();

        std::printf("wired-audio-smoke: sent_frames=%u feed_ms=%.1f\n", sent_frames, feed_ms);
        std::printf("wired-audio-smoke: stats active=%s rendered_frames=%llu queued_frames=%llu dropped_frames=%llu underruns=%llu\n",
            state_word(stats.active),
            static_cast<unsigned long long>(stats.rendered_frames),
            static_cast<unsigned long long>(stats.queued_frames),
            static_cast<unsigned long long>(stats.dropped_frames),
            static_cast<unsigned long long>(stats.underruns));

        const bool all_rendered = stats.rendered_frames >= kTotalFrames && stats.queued_frames == 0;
        const bool no_drops = stats.dropped_frames == 0;
        if (all_rendered && no_drops) {
            std::printf("wired-audio-smoke: RESULT PASS (all %u synthetic frames reached the default WASAPI endpoint)\n",
                kTotalFrames);
            iPhoneMirror::logging::shutdown();
            return 0;
        }
        std::printf("wired-audio-smoke: RESULT FAIL (all_rendered=%s no_drops=%s)\n",
            state_word(all_rendered), state_word(no_drops));
        iPhoneMirror::logging::shutdown();
        return 1;
    } catch (const std::exception& error) {
        std::printf("wired-audio-smoke: RESULT UNAVAILABLE (%s)\n", error.what());
        std::printf("wired-audio-smoke: a default Windows audio render endpoint is required for this test\n");
        iPhoneMirror::logging::shutdown();
        return 2;
    } catch (...) {
        std::printf("wired-audio-smoke: RESULT UNAVAILABLE (unknown error)\n");
        iPhoneMirror::logging::shutdown();
        return 2;
    }
}
