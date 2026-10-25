namespace Bullseye.Tools.AiSpike;

/// <summary>
/// The spike's entry point. One run prints a block of figures and exits. With no mode it runs every case.
///   --env [--ldd]            environment, ONNX Runtime and the OpenVINO plugin's devices, idle RSS
///   --bench [--model m] [--device d] [--seconds n]
///   --conventions [--model m] [--fixtures]
///   --capture rtsp://host:port/path --out file --seconds n     (a camera's hub units)
///   --decode [--units file ...]
///   --feed-test                 starts the feed server and client as two processes
///   --feed-server / --feed-client                (children of --feed-test)
///   --kestrel-limit
/// </summary>
internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0] : "--all";
        switch (mode)
        {
            case "--env":
                return EnvReport.Run(args);
            case "--bench":
                return ModelBench.Run(args);
            case "--conventions":
                return Conventions.Run(args);
            case "--capture":
                return await Capture.RunAsync(args);
            case "--decode":
                return DecodeBench.Run(args);
            case "--feed-test":
                return await FeedTest.RunAsync(args);
            case "--feed-server":
                return await FeedServerMain.RunAsync(args);
            case "--feed-client":
                return await FeedClientMain.RunAsync(args);
            case "--kestrel-limit":
                return KestrelLimit.Run();
            default:
                int rc = EnvReport.Run(["--env", "--ldd"]);
                rc |= ModelBench.Run(args);
                rc |= Conventions.Run(args);
                rc |= DecodeBench.Run(args);
                rc |= KestrelLimit.Run();
                rc |= await FeedTest.RunAsync(args);
                return rc;
        }
    }
}
