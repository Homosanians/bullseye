// SCRATCH EXPERIMENT, NEVER COMMIT. Replays scanned boxes through the real ByteTracker under variants; writes the reported tracks.
using System.Globalization;
using System.Text;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Domain.Tracking;

namespace Bullseye.Tests.Component.Ai;

public class DoorwayTrack
{
    [Fact]
    public void Track()
    {
        string? input = Environment.GetEnvironmentVariable("TRACK_IN");
        string? output = Environment.GetEnvironmentVariable("TRACK_OUT");
        if (input is null || output is null) return;
        float minScore = 0.30f;
        // Frames in order with their absolute time.
        var frames = new List<(DateTimeOffset At, List<Detection> Dets)>();
        string? lastKey = null;
        foreach (string line in File.ReadLines(input))
        {
            string[] p = line.Split('\t');
            DateTimeOffset start = DateTimeOffset.ParseExact(p[0][..18], "yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            DateTimeOffset at = start.AddSeconds(double.Parse(p[2], CultureInfo.InvariantCulture));
            string key = p[0] + "#" + p[1];
            if (key != lastKey) { frames.Add((at, [])); lastKey = key; }
            if (p[3] == "F") continue;
            if (p[3] is not ("person" or "animal")) continue;
            frames[^1].Dets.Add(new Detection(new Box(F(p[5]), F(p[6]), F(p[7]), F(p[8])), F(p[4]), p[3], null));
        }

        var text = new StringBuilder();
        foreach (int confirm in new[] { 3, 2, 1 })
        foreach (bool needMove in new[] { true, false })
        {
            long n = 0;
            var tracker = new ByteTracker(ByteTracker.Options.FromMinScore(minScore) with { ConfirmHits = confirm }, () => ++n);
            var confirmBox = new Dictionary<long, Box>();
            var reported = new HashSet<long>();
            foreach (var (at, dets) in frames)
            {
                foreach (TrackUpdate u in tracker.Step(at, dets))
                {
                    if (reported.Contains(u.Number)) continue;
                    bool report = false;
                    if (u.Phase == TrackPhase.Confirmed && !confirmBox.ContainsKey(u.Number))
                    {
                        confirmBox[u.Number] = u.Box;
                        report = !needMove;
                    }
                    else if (needMove && u.Phase == TrackPhase.Updated && u.Matched && confirmBox.TryGetValue(u.Number, out Box b0))
                    {
                        float dx = (u.Box.X1 + u.Box.X2) / 2 - (b0.X1 + b0.X2) / 2, dy = u.Box.Y2 - b0.Y2;
                        report = MathF.Sqrt(dx * dx + dy * dy) >= 0.02f;
                    }
                    if (report)
                    {
                        reported.Add(u.Number);
                        text.Append(CultureInfo.InvariantCulture, $"confirm={confirm} move={(needMove ? "yes" : "no")}\t{u.Start:HH:mm:ss.f}\t{u.At:HH:mm:ss.f}\t{u.Label}\t{u.MaxScore:0.00}\t{u.Box.X1:0.00},{u.Box.Y1:0.00},{u.Box.X2:0.00},{u.Box.Y2:0.00}\n");
                    }
                }
            }
        }
        File.WriteAllText(output, text.ToString());
    }

    private static float F(string s) => float.Parse(s, CultureInfo.InvariantCulture);
}
