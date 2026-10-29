using Bullseye.Tools.AudioSpike;

// audiospike: the Phase 1e, Task 1 spike. A throwaway tool; its findings are the 1e spike notes.
//
//   audiospike synth <dir>                 write the synthetic tones (tone8k.wav, tone16k.wav) that inputs.sh encodes
//   audiospike make <inputs> <out>         write every segment of V1, V2, V6, V11-V13 and their manifest.json
//   audiospike serve [--port 18640] [--lan] [--media <dir>] [--inputs <dir>] [--results <dir>]
//                                          the check page (V1-V3, V5, V11, V12) on http://<host>:port and https on port+1;
//                                          --lan listens on every address instead of loopback only
//   audiospike bench [--seconds 30] [--streams 1,16] [--encoders opus,flac,aac] [--ffmpeg <path>]
//                                          V4: CPU, RSS and added latency per encoder, 8 kHz G.711 in, paced in real time
//
// Sound is synthetic only: tones, clicks and seeded noise. Nothing here reads a camera.

if (args.Length == 0 || args[0] is "--help" or "-h")
{
    Console.WriteLine("usage: audiospike synth <dir> | make <inputs> <out> | serve [--port N] [--lan] [--media d] [--inputs d] [--results d] | bench [--seconds N] [--streams 1,16] [--encoders opus,flac,aac] [--ffmpeg path]");
    return args.Length == 0 ? 2 : 0;
}

string? Option(string name, string? fallback = null)
{
    int at = Array.IndexOf(args, name);
    return at >= 0 && at + 1 < args.Length ? args[at + 1] : fallback;
}

switch (args[0])
{
    case "synth" when args.Length >= 2:
        Directory.CreateDirectory(args[1]);
        File.WriteAllBytes(Path.Combine(args[1], "tone8k.wav"), Synth.Wav(Synth.ToneWithClicks(8000, 11), 8000));
        File.WriteAllBytes(Path.Combine(args[1], "tone16k.wav"), Synth.Wav(Synth.ToneWithClicks(16000, 11), 16000));
        return 0;

    case "make" when args.Length >= 3:
        foreach (MadeFile made in Make.Run(args[1], args[2]))
        {
            Console.WriteLine($"{made.File}\t{made.Mime}\t{made.Lines}");
        }

        return 0;

    case "serve":
        await CheckPage.RunAsync(
            port: int.Parse(Option("--port", "18640")!, System.Globalization.CultureInfo.InvariantCulture),
            lan: args.Contains("--lan"),
            media: Option("--media", "media")!,
            inputs: Option("--inputs", "inputs")!,
            results: Option("--results", "results")!,
            TimeProvider.System);
        return 0;

    case "bench":
        var options = new BenchOptions
        {
            Duration = TimeSpan.FromSeconds(double.Parse(Option("--seconds", "30")!, System.Globalization.CultureInfo.InvariantCulture)),
            Streams = Option("--streams", "1,16")!.Split(',').Select(s => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray(),
            Encoders = Option("--encoders", "opus,flac,aac")!.Split(',').Select(BenchOptions.ParseEncoder).ToArray(),
            Ffmpeg = Option("--ffmpeg", "ffmpeg")!,
        };
        Console.WriteLine(Bench.Environment());
        Console.WriteLine(Bench.Header);
        Console.WriteLine(Bench.Rule);
        foreach (BenchRow row in await Bench.RunAsync(options, TimeProvider.System, CancellationToken.None))
        {
            Console.WriteLine(row.ToMarkdown());
        }

        return 0;

    default:
        Console.Error.WriteLine("audiospike: unknown command; see --help");
        return 2;
}
