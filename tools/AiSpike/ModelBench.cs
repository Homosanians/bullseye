using System.Collections.Concurrent;
using System.Diagnostics;

namespace Bullseye.Tools.AiSpike;

/// <summary>Step 2.2: model speed and throughput under concurrency, per model and per runtime.</summary>
internal static class ModelBench
{
    private const string ModelsDir = "/app/models";

    public static IInferenceRuntime? Runtime(string device, string cacheRoot) => device switch
    {
        "ovgpu" => new OpenVinoRuntime("GPU", cacheRoot),
        "ovcpu" => new OpenVinoRuntime("CPU", cacheRoot),
        "ovcpu2" => new OpenVinoRuntime("CPU", cacheRoot, 2),
        "ortcpu1" => new OrtCpuRuntime(1),
        "ortcpu4" => new OrtCpuRuntime(4),
        _ => null,
    };

    public static int Run(string[] args)
    {
        string? only = Arg(args, "--model");
        string? dev = Arg(args, "--device");
        int seconds = int.Parse(Arg(args, "--seconds") ?? "30");
        string modelsDir = Arg(args, "--models") ?? ModelsDir;
        string frame = Arg(args, "--frame") ?? "/app/fixtures/frame_640x360.bgr";
        BgrImage img = Conventions.LoadBgr(frame, 640, 360);
        string[] devices = dev is null ? ["ovgpu", "ovcpu", "ovcpu2", "ortcpu1", "ortcpu4"] : [dev];
        string cacheRoot = Path.Combine(Path.GetTempPath(), "ov-cache");
        Console.WriteLine($"## model speed ({seconds} s per concurrency case, frame {Path.GetFileName(frame)} letterboxed or stretched to each model's input)");
        foreach (ModelSpec m in Catalog.All.Where(m => only is null || m.Name == only))
        {
            string path = Path.Combine(modelsDir, m.File);
            if (!File.Exists(path))
            {
                Console.WriteLine($"[{m.Name}] SKIPPED: {m.File} is not in {modelsDir}");
                continue;
            }

            foreach (string d in devices)
            {
                Case(m, path, d, seconds, img, Path.Combine(cacheRoot, m.Name + "-" + d));
            }
        }

        return 0;
    }

    private static void Case(ModelSpec m, string path, string device, int seconds, BgrImage img, string cacheDir)
    {
        string tag = $"[{m.Name} @ {device}]";
        if (device == "ovgpu")
        {
            OrtHost.RegisterOpenVino();
            if (!OrtHost.EpDevices().Any(d => d.EpName.StartsWith("OpenVINO", StringComparison.Ordinal) && OpenVinoRuntime.DeviceName(d) == "GPU"))
            {
                Console.WriteLine($"{tag} pending: needs an Intel iGPU box (the OpenVINO plugin lists no GPU device here; no /dev/dri)");
                return;
            }
        }

        IInferenceRuntime? rt = Runtime(device, cacheDir);
        if (rt is null)
        {
            Console.WriteLine($"{tag} unknown device");
            return;
        }

        if (Directory.Exists(cacheDir))
        {
            Directory.Delete(cacheDir, true);
        }

        double rssBefore = Sys.RssMb();
        double? drmBefore = Sys.DrmMemoryMb();
        IInferenceSession session;
        var sw = Stopwatch.StartNew();
        try
        {
            session = rt.Load(path);
        }
        catch (Exception e)
        {
            Console.WriteLine($"{tag} DID NOT LOAD: {e.GetType().Name}: {Short(e.Message)}");
            return;
        }

        using (session)
        {
            double coldMs = sw.Elapsed.TotalMilliseconds;
            List<TensorData> inputs = Catalog.Inputs(m, session, img, m.Default, out _);
            try
            {
                // The first inference completes lazy compilation; the warm-up answer is the "first inference" figure.
                sw.Restart();
                session.Run(inputs);
                double firstMs = sw.Elapsed.TotalMilliseconds;
                for (int i = 0; i < 9; i++)
                {
                    session.Run(inputs);
                }

                double rssAfter = Sys.RssMb();
                double? drmAfter = Sys.DrmMemoryMb();
                Console.WriteLine($"{tag} inputs {string.Join(", ", session.Inputs.Select(i => i.Name + "[" + string.Join('x', i.Shape) + "]"))}; outputs {string.Join(", ", session.Outputs.Select(o => o.Name + "[" + string.Join('x', o.Shape) + "]"))}");
                Console.WriteLine($"{tag} session create cold {coldMs:0} ms, first inference {firstMs:0} ms; RSS {rssBefore:0} -> {rssAfter:0} MB; GPU mem (DRM fdinfo) {Fmt(drmBefore)} -> {Fmt(drmAfter)}");

                var times = new List<double>();
                for (int i = 0; i < 200; i++)
                {
                    sw.Restart();
                    session.Run(inputs);
                    times.Add(sw.Elapsed.TotalMilliseconds);
                }

                Console.WriteLine($"{tag} single-thread, 200 runs: {Sys.Percentiles(times)}");
            }
            catch (Exception e)
            {
                Console.WriteLine($"{tag} DID NOT RUN: {e.GetType().Name}: {Short(e.Message)}");
                return;
            }

            // The warm creation: OpenVINO reads its cache_dir; the CPU EP has none, so it is just a second load.
            sw.Restart();
            using (IInferenceSession again = rt.Load(path))
            {
                again.Run(inputs);
                Console.WriteLine($"{tag} session create + first inference, second time (cache_dir warm for OpenVINO): {sw.Elapsed.TotalMilliseconds:0} ms");
            }

            foreach (int threads in new[] { 1, 2, 4 })
            {
                Throughput($"{tag} shared session, {threads} thread(s)", session, inputs, seconds, threads, queue: false);
            }

            Throughput($"{tag} one worker fed by a queue (4 producers)", session, inputs, seconds, 1, queue: true);
        }
    }

    private static void Throughput(string label, IInferenceSession session, List<TensorData> inputs, int seconds, int threads, bool queue)
    {
        long count = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        TimeSpan cpu0 = Sys.CpuTime();
        var wall = Stopwatch.StartNew();
        var workers = new List<Thread>();
        BlockingCollection<int>? q = queue ? new BlockingCollection<int>(8) : null;
        for (int i = 0; i < threads; i++)
        {
            var t = new Thread(() =>
            {
                try
                {
                    if (q is null)
                    {
                        while (!cts.IsCancellationRequested)
                        {
                            session.Run(inputs);
                            Interlocked.Increment(ref count);
                        }
                    }
                    else
                    {
                        foreach (int _ in q.GetConsumingEnumerable(cts.Token))
                        {
                            session.Run(inputs);
                            Interlocked.Increment(ref count);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
            });
            workers.Add(t);
            t.Start();
        }

        if (q is not null)
        {
            for (int i = 0; i < 4; i++)
            {
                var p = new Thread(() =>
                {
                    try
                    {
                        while (!cts.IsCancellationRequested)
                        {
                            q.Add(0, cts.Token);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                    }
                });
                workers.Add(p);
                p.Start();
            }
        }

        foreach (Thread t in workers)
        {
            t.Join();
        }

        double secs = wall.Elapsed.TotalSeconds;
        double cores = (Sys.CpuTime() - cpu0).TotalSeconds / secs;
        Console.WriteLine($"{label}: {count / secs:0.0} inferences/s sustained over {secs:0} s; process CPU {cores:0.00} cores ({cores / Environment.ProcessorCount * 100:0}% of {Environment.ProcessorCount} logical cpus)");
    }

    private static string Fmt(double? v) => v is null ? "n/a" : $"{v:0} MB";

    private static string Short(string s) => s.Length > 300 ? s[..300] : s;

    public static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
