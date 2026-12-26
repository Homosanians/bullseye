// SCRATCH EXPERIMENT, NEVER COMMIT. Runs the detector over local private footage and writes every box.
using System.Globalization;
using System.Text;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Inference;

namespace Bullseye.Tests.Component.Ai;

public class DoorwayScan
{
    [Fact]
    public void Scan()
    {
        string? input = Environment.GetEnvironmentVariable("SCAN_FILES"); // a file listing clip paths, one per line
        string? output = Environment.GetEnvironmentVariable("SCAN_OUT");
        if (input is null || output is null || DetectorRig.ModelsDirectory is null) return;
        int fps = int.Parse(Environment.GetEnvironmentVariable("SCAN_FPS") ?? "4", CultureInfo.InvariantCulture);
        string model = Environment.GetEnvironmentVariable("SCAN_MODEL") ?? "yolo26n";
        using IDetector detector = DetectorRig.Load(model, [InferenceRuntimes.Cpu]);
        using var writer = new StreamWriter(output, append: false, Encoding.UTF8);
        foreach (string clip in File.ReadAllLines(input).Where(l => l.Trim().Length > 0))
        {
            string name = Path.GetFileName(clip);
            int index = 0;
            foreach (var frame in DetectorRig.Frames(clip, fps))
            {
                double t = index / (double)fps;
                writer.Write(string.Create(CultureInfo.InvariantCulture, $"{name}\t{index}\t{t:0.000}\tF\n"));
                foreach (var d in detector.Detect(frame, 0.1f))
                {
                    writer.Write(string.Create(CultureInfo.InvariantCulture,
                        $"{name}\t{index}\t{t:0.000}\t{d.Label}\t{d.Score:0.000}\t{d.Box.X1:0.0000}\t{d.Box.Y1:0.0000}\t{d.Box.X2:0.0000}\t{d.Box.Y2:0.0000}\n"));
                }
                index++;
            }
            writer.Flush();
        }
    }
}
