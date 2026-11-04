using System.Globalization;
using Bullseye.Tools.Tier2Spike;

// tier2spike open-segment --root <dir> [--gop 1,2,4,10] [--fps 25] [--seconds 40] [--kbps 6000] [--segment 60] [--poll 5]
if (args.Length == 0 || args[0] != "open-segment")
{
    Console.Error.WriteLine("usage: tier2spike open-segment --root <dir> [--gop 1,2,4] [--fps 25] [--seconds 40] [--kbps 6000] [--segment 60] [--poll 5]");
    return 2;
}

string root = Arg("--root") ?? Path.Combine(Path.GetTempPath(), "tier2spike");
double[] gops = (Arg("--gop") ?? "1,2,4").Split(',').Select(s => double.Parse(s, CultureInfo.InvariantCulture)).ToArray();
return OpenSegment.Run(root, gops, Int("--fps", 25), Int("--seconds", 40), Int("--kbps", 6000), Int("--segment", 60), Int("--poll", 5));

string? Arg(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

int Int(string name, int fallback) => Arg(name) is { } v ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;
