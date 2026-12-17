// No-phone smoke harness for the wired USB iPhone audio backend.
//
// Proves, on a machine without an iPhone:
//   1. runtime/manifest.json SHA256 values match the shipped binaries;
//   2. WiredAudioEngine.dll (x64) loads and exports the expected C ABI version;
//   3. the C# wrapper's struct layouts match the native engine;
//   4. Initialize / environment / device enumeration succeed with no device;
//   5. starting with an invalid device ID fails cleanly via WiredException,
//      without leaving a session or crashing, and the error message is readable;
//   6. Stop on an idle engine, Volume/Mute controls, libusb0 probe and log bridge work.
//
// It intentionally does NOT start a capture when a device is present: the
// operator decides whether a physical phone may be driven.

using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PhoneAudioBridge.Wired;

namespace PhoneAudioBridge.Smoke;

internal static class Program
{
    private static int s_passed;
    private static int s_failed;
    private static int s_skipped;
    private static readonly List<string> s_failures = new();

    private static void Pass(string message)
    {
        s_passed++;
        Console.WriteLine($"[PASS] {message}");
    }

    private static void Fail(string message)
    {
        s_failed++;
        s_failures.Add(message);
        Console.WriteLine($"[FAIL] {message}");
    }

    private static void Skip(string message)
    {
        s_skipped++;
        Console.WriteLine($"[SKIP] {message}");
    }

    private static void Info(string message) => Console.WriteLine($"       {message}");

    private static void TryStep(string label, Action action)
    {
        try
        {
            action();
        }
        catch (Exception error)
        {
            Fail($"{label}: unexpected {error.GetType().Name}: {error.Message}");
        }
    }

    private static string? ArgValue(string[] args, string name)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase)) return args[i + 1];
        return null;
    }

    private static string? FindRuntimeDirectory(string[] args)
    {
        var explicitDir = ArgValue(args, "--runtime") ?? Environment.GetEnvironmentVariable("WIRED_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(explicitDir)) return Path.GetFullPath(explicitDir);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int depth = 0; depth < 10 && dir is not null; depth++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "runtime");
            if (File.Exists(Path.Combine(candidate, "WiredAudioEngine.dll"))) return candidate;
        }
        return null;
    }

    private static bool VerifyManifest(string runtimeDir)
    {
        var manifestPath = Path.Combine(runtimeDir, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            Fail($"runtime manifest missing: {manifestPath}");
            return false;
        }
        using var doc = JsonDocument.Parse(File.ReadAllText(manifestPath, Encoding.UTF8));
        var root = doc.RootElement;
        Info($"manifest: schema={root.GetProperty("schema").GetInt32()} sourceRevision={root.GetProperty("sourceRevision").GetString()}");
        var files = root.GetProperty("files");
        int verified = 0;
        bool allGood = true;
        foreach (var file in files.EnumerateArray())
        {
            var name = file.GetProperty("name").GetString() ?? string.Empty;
            var expectedHash = file.GetProperty("sha256").GetString() ?? string.Empty;
            long expectedBytes = file.GetProperty("bytes").GetInt64();
            var fullPath = Path.Combine(runtimeDir, name);
            if (!File.Exists(fullPath))
            {
                Fail($"manifest file missing: {name}");
                allGood = false;
                continue;
            }
            var bytes = File.ReadAllBytes(fullPath);
            var actualHash = Convert.ToHexString(SHA256.HashData(bytes));
            bool hashOk = string.Equals(actualHash, expectedHash, StringComparison.OrdinalIgnoreCase);
            bool sizeOk = bytes.LongLength == expectedBytes;
            Info($"{name}: bytes={bytes.LongLength} sha256={actualHash.ToLowerInvariant()} size_match={sizeOk} hash_match={hashOk}");
            if (!hashOk || !sizeOk)
            {
                Fail($"manifest mismatch for {name}");
                allGood = false;
            }
            verified++;
        }
        if (allGood && verified > 0) Pass($"runtime manifest verified ({verified} files, SHA256 + size)");
        return allGood;
    }

    private static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.WriteLine("PhoneAudioBridge wired USB audio - no-phone smoke harness");
        Console.WriteLine($"utc={DateTime.UtcNow:O}");
        Console.WriteLine($"os={RuntimeInformation.OSDescription}");
        Console.WriteLine($"process_arch={RuntimeInformation.ProcessArchitecture} framework={RuntimeInformation.FrameworkDescription}");

        var runtimeDir = FindRuntimeDirectory(args);
        if (runtimeDir is null || !File.Exists(Path.Combine(runtimeDir, "WiredAudioEngine.dll")))
        {
            Console.Error.WriteLine("ERROR: could not locate WiredAudioEngine.dll. Pass --runtime <dir> or set WIRED_RUNTIME_DIR.");
            return 2;
        }
        Console.WriteLine($"runtime_dir={runtimeDir}");
        Console.WriteLine($"runtime_manifest={Path.Combine(runtimeDir, "manifest.json")}");
        Console.CancelKeyPress += (_, _) => { };

        // ---- 0. Manifest integrity ------------------------------------------------
        if (!VerifyManifest(runtimeDir))
        {
            // Keep going: a hash mismatch should still show whether the DLL loads.
        }

        // ---- 1. DLL load + native ABI version -------------------------------------
        WiredEngine.UseRuntimeDirectory(runtimeDir);
        int nativeVersion = 0;
        try
        {
            nativeVersion = WiredEngine.GetNativeApiVersion();
            Info($"WiredAudioEngine.im_api_version() = {nativeVersion}");
            if (nativeVersion == 18) Pass("WiredAudioEngine.dll loaded; native API version is 18");
            else Fail($"unexpected native API version {nativeVersion} (expected 18)");
        }
        catch (Exception error)
        {
            Fail($"DLL load / im_api_version failed: {error.GetType().Name}: {error.Message}");
            Console.WriteLine($"SUMMARY passed={s_passed} failed={s_failed} skipped={s_skipped}");
            return 1;
        }

        // ---- 2. Initialize + environment -----------------------------------------
        var logPath = ArgValue(args, "--log") ?? Path.Combine(Path.GetTempPath(), "wired-smoke-native.log");
        using var engine = new WiredEngine(logPath);
        Info($"native_log={logPath}");
        TryStep("Initialize", () =>
        {
            engine.Initialize();
            if (!engine.IsInitialized) { Fail("Initialize returned but IsInitialized is false"); return; }
            Pass("Initialize() succeeded (managed/native struct ABI validated, Winsock + logger ready)");
        });
        if (!engine.IsInitialized)
        {
            Console.WriteLine($"SUMMARY passed={s_passed} failed={s_failed} skipped={s_skipped}");
            return 1;
        }

        WiredEnvironment? environment = null;
        TryStep("GetEnvironment", () =>
        {
            environment = engine.GetEnvironment();
            Info($"apple_mobile_device_service: installed={environment.AppleMobileDeviceServiceInstalled} running={environment.AppleMobileDeviceServiceRunning}");
            Info($"usbmux: standard={environment.StandardUsbmuxAvailable} capture={environment.CaptureUsbmuxAvailable}");
            Info($"physical_apple_usb_devices={environment.PhysicalAppleUsbDevices}");
            Info($"libusb: runtime_available={environment.LibusbRuntimeAvailable} usbdk_available={environment.UsbDkBackendAvailable} usbdk_known={environment.UsbDkBackendKnown} apple_devices={environment.LibusbAppleDevices} apple_devices_known={environment.LibusbAppleDevicesKnown} version={environment.LibusbVersion}");
            Info($"diagnostic={environment.NativeDiagnostic}");
            Pass("GetEnvironment() returned a readable driver/environment snapshot");
        });

        // ---- 2b. Driver readiness (read-only) ---------------------------------------
        TryStep("GetDriverStatus", () =>
        {
            var driver = engine.GetDriverStatus();
            Info($"driver_state={driver.State}");
            Info($"driver: runtime_dll={driver.RuntimeDllPresent} kernel_file={driver.KernelDriverFilePresent} service_registered={driver.ServiceRegistered} filter_bound={driver.FilterBoundToAppleUsb} apple_device_present={driver.AppleUsbDevicePresent} libusb_sees_apple={driver.LibusbSeesAppleDevice} existing_runtime_version={driver.ExistingRuntimeVersion}");
            Info($"driver: bound_apple_parents=[{string.Join("; ", driver.BoundAppleParentInstanceIds)}] can_install_now={driver.CanInstallNow}");
            Info($"driver summary: {driver.Summary}");
            if (driver.State != WiredDriverState.Unknown && !string.IsNullOrWhiteSpace(driver.Summary))
                Pass($"GetDriverStatus() classified the machine as {driver.State} (read-only; no elevation)");
            else
                Fail("GetDriverStatus() returned Unknown or an empty summary");
            if (driver.State == WiredDriverState.Installed && !driver.FilterBoundToAppleUsb)
                Fail("driver state Installed without a bound Apple USB filter");
        });

        // ---- 3. Device enumeration ------------------------------------------------
        IReadOnlyList<WiredDevice> devices = Array.Empty<WiredDevice>();
        TryStep("EnumerateDevices", () =>
        {
            devices = engine.EnumerateDevices();
            Info($"device_count={devices.Count}");
            foreach (var d in devices)
                Info($"device: udid={d.Udid} name={d.Name} product={d.ProductType} os={d.OsVersion} conn={d.ConnectionType} state={d.ConnectionState} usb={d.UsbConnected}");
            if (devices.Count == 0) Pass("EnumerateDevices() returned 0 devices (no iPhone attached - expected for this run)");
            else Pass($"EnumerateDevices() returned {devices.Count} device(s)");
        });

        // ---- 4. No-phone negative path -------------------------------------------
        if (devices.Count == 0)
        {
            const string fakeUdid = "0000000000000000000000000000000000000000";
            WiredStatus? afterFailure = null;
            try
            {
                engine.Start(fakeUdid);
                Fail("Start(fake udid) unexpectedly returned success without a device");
            }
            catch (WiredException error)
            {
                Info($"Start(fake udid) -> WiredException ResultCode={error.ResultCode} Operation={error.Operation}");
                Info($"Start(fake udid) native detail: {error.NativeMessage}");
                Info($"Start(fake udid) message: {error.Message}");
                if (error.ResultCode < 0) Pass($"Start(fake udid) failed cleanly with WiredException (result {error.ResultCode})");
                else Fail($"Start(fake udid) threw with an unexpected positive code {error.ResultCode}");
            }
            catch (Exception error)
            {
                Fail($"Start(fake udid) threw {error.GetType().Name} instead of WiredException: {error.Message}");
            }

            TryStep("GetStatus after failed Start", () =>
            {
                afterFailure = engine.GetStatus();
                Info($"state={afterFailure.State} ({afterFailure.StateText}) failure_kind={afterFailure.FailureKind} failure_stage={afterFailure.FailureStage} error_code={afterFailure.ErrorCode}");
                Info($"native_message={afterFailure.NativeMessage}");
                Info($"audio_packets={afterFailure.AudioPackets} video_packets={afterFailure.VideoPackets} sample_rate={afterFailure.AudioSampleRate} channels={afterFailure.AudioChannels}");
                if (afterFailure.State is WiredState.Idle or WiredState.Error)
                    Pass($"status after failed Start is stable ({afterFailure.State}); no phantom session or device");
                else
                    Fail($"status after failed Start is unexpected: {afterFailure.State}");
                if (afterFailure.AudioPackets == 0)
                    Pass("no phantom audio packets were counted (AudioPackets=0)");
                else
                    Fail("phantom audio packets counted after failed Start");
            });

            try
            {
                engine.Start("   ");
                Fail("Start(blank udid) unexpectedly returned success");
            }
            catch (ArgumentException)
            {
                Pass("Start(blank udid) rejected argument before touching native state");
            }
            catch (Exception error)
            {
                Fail($"Start(blank udid) threw {error.GetType().Name}, expected ArgumentException");
            }

            TryStep("IsLibusb0DeviceAvailable(fake)", () =>
            {
                var available = engine.IsLibusb0DeviceAvailable(fakeUdid);
                Info($"libusb0_device_available(fake udid) = {available}");
                if (!available) Pass("libusb0 exact-serial probe returns false for a non-existent device");
                else Fail("libusb0 probe reported a non-existent device as available");
            });
        }
        else
        {
            Skip("Start/negative tests skipped because a physical device is attached; the smoke never starts a capture on a real phone");
        }

        // ---- 5. Idle controls / stop ---------------------------------------------
        TryStep("Idle Stop", () =>
        {
            var stop = engine.Stop();
            Info($"Stop() on idle/no-session -> code={stop.Code} description={stop.Description} native={stop.NativeMessage ?? "<none>"}");
            if (stop.Success) Pass("Stop() on an idle engine returned OK (code 0)");
            else Fail($"Stop() on an idle engine returned {stop.Code}: {stop.NativeMessage}");
        });

        TryStep("Volume / Mute", () =>
        {
            engine.Volume = 0.35f;
            if (Math.Abs(engine.Volume - 0.35f) < 0.0001f) Pass("Volume property stores 0.35");
            else Fail($"Volume readback mismatch: {engine.Volume}");
            engine.Muted = true;
            if (engine.Muted) Pass("Muted property sets true (native im_set_audio_enabled(0) accepted)");
            else Fail("Muted readback false after set");
            engine.Muted = false;
            if (!engine.Muted) Pass("Muted property sets false (native im_set_audio_enabled(1) accepted)");
            else Fail("Muted readback true after clear");
            try
            {
                engine.Volume = float.NaN;
                Fail("Volume=NaN was accepted");
            }
            catch (ArgumentOutOfRangeException)
            {
                Pass("Volume=NaN rejected by the wrapper");
            }
            engine.Volume = 1.0f;
        });

        TryStep("LogMessage", () =>
        {
            engine.LogMessage("wired-smoke: no-phone harness reached the log bridge");
            Pass("LogMessage() wrote through to the native log");
        });

        // ---- 6. Dispose ----------------------------------------------------------
        engine.Dispose();
        Pass("Dispose() completed (stop + im_shutdown) without throwing");

        Console.WriteLine($"SUMMARY passed={s_passed} failed={s_failed} skipped={s_skipped}");
        if (s_failed != 0)
        {
            Console.WriteLine("FAILURES:");
            foreach (var failure in s_failures) Console.WriteLine($"  - {failure}");
            return 1;
        }
        Console.WriteLine("RESULT PASS");
        return 0;
    }
}
