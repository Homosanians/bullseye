using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;

namespace Bullseye.Tools.AiSpike;

/// <summary>Step 2.1 and 2.5: what the container is, what ONNX Runtime and the OpenVINO plugin list, and the idle cost.</summary>
internal static class EnvReport
{
    public static int Run(string[] args)
    {
        double idleRss = Sys.RssMb();
        Console.WriteLine("## environment");
        Console.WriteLine($"idle RSS of the spike process after start, nothing loaded: {idleRss:0.0} MB (runtime {RuntimeInformation.FrameworkDescription})");
        Console.WriteLine($"uid/gid: {Cat("/proc/self/status", "Uid:")} {Cat("/proc/self/status", "Gid:")} groups: {Cat("/proc/self/status", "Groups:")}");
        Console.WriteLine($"kernel: {Cat("/proc/version", null)}");
        Console.WriteLine($"cpu model: {Cat("/proc/cpuinfo", "model name")}  logical cpus: {Environment.ProcessorCount}");
        Console.WriteLine($"cpu flags (selected): {SelectedFlags()}");
        Console.WriteLine($"mem: {Cat("/proc/meminfo", "MemTotal:")}");
        Console.WriteLine($"cgroup cpu.max: {Cat("/sys/fs/cgroup/cpu.max", null)}  memory.max: {Cat("/sys/fs/cgroup/memory.max", null)}");
        Console.WriteLine($"os: {Cat("/etc/os-release", "PRETTY_NAME")}");
        Console.WriteLine($"/dev/dri: {(Directory.Exists("/dev/dri") ? string.Join(' ', Directory.GetFileSystemEntries("/dev/dri")) : "absent")}  /dev/dxg: {File.Exists("/dev/dxg")}");
        Console.WriteLine($"LIBVA_DRIVERS_PATH={Environment.GetEnvironmentVariable("LIBVA_DRIVERS_PATH")} LIBVA_DRIVER_NAME={Environment.GetEnvironmentVariable("LIBVA_DRIVER_NAME")} LD_LIBRARY_PATH={Environment.GetEnvironmentVariable("LD_LIBRARY_PATH")}");

        Console.WriteLine("## runtime (V6)");
        Console.WriteLine($"ONNX Runtime version: {OrtEnv.Instance().GetVersionString()}");
        Console.WriteLine($"built-in providers: {string.Join(", ", OrtEnv.Instance().GetAvailableProviders())}");
        try
        {
            OrtHost.RegisterOpenVino();
            Console.WriteLine("OpenVINO plugin EP registered: yes");
        }
        catch (Exception e)
        {
            Console.WriteLine($"OpenVINO plugin EP registered: NO ({e.GetType().Name}: {e.Message})");
        }

        foreach (OrtEpDevice d in OrtHost.EpDevices())
        {
            Console.WriteLine($"EP device: ep={d.EpName} vendor={d.EpVendor} hw-type={d.HardwareDevice.Type} hw-vendor={d.HardwareDevice.Vendor} hw-id=0x{d.HardwareDevice.DeviceId:x}");
        }

        if (args.Contains("--ldd"))
        {
            Ldd();
        }

        return 0;
    }

    private static string Cat(string path, string? prefix)
    {
        try
        {
            string[] lines = File.ReadAllLines(path);
            if (prefix is null)
            {
                return string.Join(' ', lines).Trim();
            }

            string? line = lines.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
            return line is null ? "?" : line[(prefix.Length)..].Trim(' ', '\t', ':', '=', '"');
        }
        catch (IOException)
        {
            return "n/a";
        }
    }

    private static string SelectedFlags()
    {
        string flags = Cat("/proc/cpuinfo", "flags");
        string[] want = ["avx2", "avx512f", "avx512_vnni", "avx_vnni", "amx_int8", "fma", "sse4_2"];
        return string.Join(' ', want.Where(w => flags.Split(' ').Contains(w)));
    }

    /// <summary>The ldd check of Step 1: every library that does not resolve, for the OpenVINO GPU plugin and the iHD driver.</summary>
    private static void Ldd()
    {
        Console.WriteLine("## ldd");
        string ep = Path.GetDirectoryName(Intel.ML.OnnxRuntime.EP.OpenVINO.OpenVINOEp.GetLibraryPath())!;
        string[] targets =
        [
            Path.Combine(ep, "libopenvino_intel_gpu_plugin.so"),
            Path.Combine(ep, "libopenvino_intel_cpu_plugin.so"),
            Path.Combine(ep, "libonnxruntime_providers_openvino_plugin.so"),
            "/app/intel/lib/dri/iHD_drv_video.so",
            "/app/intel/lib/libigdrcl.so",
            "/app/intel/lib/libze_intel_gpu.so.1",
            "/app/ffmpeg/lib/libavcodec.so",
        ];
        foreach (string t in targets)
        {
            if (!File.Exists(t))
            {
                Console.WriteLine($"{t}: not present");
                continue;
            }

            foreach (bool withPath in new[] { true, false })
            {
                var psi = new ProcessStartInfo("ldd", t) { RedirectStandardOutput = true, RedirectStandardError = true };
                if (!withPath)
                {
                    psi.Environment.Remove("LD_LIBRARY_PATH");
                }

                using Process p = Process.Start(psi)!;
                string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                string[] missing = [.. output.Split('\n').Where(l => l.Contains("not found", StringComparison.Ordinal)).Select(l => l.Trim())];
                Console.WriteLine($"{t} ({(withPath ? "LD_LIBRARY_PATH as the image sets it" : "LD_LIBRARY_PATH unset")}): {(missing.Length == 0 ? "all libraries resolve" : "UNRESOLVED: " + string.Join("; ", missing))}");
            }
        }
    }
}
