using System.Globalization;
using Bullseye.Tools.PlateFixtures;

// platefixtures plates --seed 1 --count 500 --out <dir> [--width 640 --height 480 --min-height 10 --max-height 60]
//   vehicle pictures as PNG, and labels.csv: index,text,spaced,x0,y0,x1,y1,plate_height
// platefixtures clip --seed 1 --width 2560 --height 1440 --frames 250 [--labels <file>] | ffmpeg -f rawvideo -pix_fmt rgb24 -s 2560x1440 -i - ...
//   raw rgb24 frames on stdout, the plate's bounds per frame in the labels file
if (args.Length == 0 || args[0] is not ("plates" or "clip"))
{
    await Console.Error.WriteLineAsync("usage: platefixtures plates|clip --seed n ... (see Program.cs)").ConfigureAwait(false);
    return 2;
}

int seed = Int("--seed", 1);
CultureInfo inv = CultureInfo.InvariantCulture;
if (args[0] == "plates")
{
    int count = Int("--count", 500), width = Int("--width", 640), height = Int("--height", 480);
    int minHeight = Int("--min-height", 10), maxHeight = Int("--max-height", 60);
    string outDir = Arg("--out") ?? "plates";
    Directory.CreateDirectory(outDir);
    using var labels = new StreamWriter(Path.Combine(outDir, "labels.csv"));
    await labels.WriteLineAsync("index,text,spaced,x0,y0,x1,y1,plate_height").ConfigureAwait(false);
    for (int i = 0; i < count; i++)
    {
        // Heights are spread evenly over the range, so accuracy can be read against plate height.
        int plateHeight = minHeight + (int)Math.Round((maxHeight - minHeight) * (i / (double)Math.Max(1, count - 1)));
        PlateSample sample = PlateRenderer.RenderVehicle(seed, i, width, height, plateHeight);
        await using (FileStream file = File.Create(Path.Combine(outDir, string.Create(inv, $"{i:0000}.png"))))
        {
            Png.Write(file, sample.Image);
        }

        Box b = sample.Plate;
        await labels.WriteLineAsync(string.Create(inv, $"{i},{sample.Text},{sample.Spaced},{b.X0:0.0},{b.Y0:0.0},{b.X1:0.0},{b.Y1:0.0},{plateHeight}")).ConfigureAwait(false);
    }

    return 0;
}
else
{
    int width = Int("--width", 1920), height = Int("--height", 1080), frames = Int("--frames", 250);
    var clip = new ClipRenderer(seed, width, height, frames);
    string? labelsPath = Arg("--labels");
    using StreamWriter? labels = labelsPath is null ? null : new StreamWriter(labelsPath);
    if (labels is not null)
    {
        await labels.WriteLineAsync(string.Create(inv, $"# text {clip.Text}; frame,x0,y0,x1,y1")).ConfigureAwait(false);
    }

    var frame = new byte[width * height * 3];
    await using Stream stdout = Console.OpenStandardOutput();
    for (int i = 0; i < frames; i++)
    {
        Box b = clip.Render(i, frame);
        await stdout.WriteAsync(frame).ConfigureAwait(false);
        if (labels is not null)
        {
            await labels.WriteLineAsync(string.Create(inv, $"{i},{b.X0:0.0},{b.Y0:0.0},{b.X1:0.0},{b.Y1:0.0}")).ConfigureAwait(false);
        }
    }

    return 0;
}

string? Arg(string name)
{
    int i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
}

int Int(string name, int fallback) => Arg(name) is { } v ? int.Parse(v, CultureInfo.InvariantCulture) : fallback;
