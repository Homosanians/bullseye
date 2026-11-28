using Bullseye.Media.Domain;
using Bullseye.Media.Retention;

namespace Bullseye.Tests.Unit.Retention;

/// <summary>
/// The seeded pseudo-random snapshots and policies the retention property and golden tests share. A seed always gives the same
/// footage and the same policy, so a plan recorded for a seed can be compared with the plan of a later planner.
/// </summary>
internal static class PlanFixtures
{
    internal static readonly string[] CameraIds = ["gate", "yard", "porch", "gantry"];
    internal static readonly StreamRole[] Streams = [StreamRole.Main, StreamRole.Sub];

    internal static CameraRetention RandomCamera(Random random)
    {
        int total = random.Next(1, 41);
        int eventDays = random.Next(3) == 0 ? random.Next(1, 61) : total;
        return new CameraRetention
        {
            TotalDays = total,
            Tiered = random.Next(2) == 0,
            HighQualityDays = random.Next(1, total + 1),
            EventMode = random.Next(4) == 0 ? EventFootageMode.Off : EventFootageMode.Days,
            EventHighQualityDays = eventDays,
            EventLowQualityDays = eventDays,
        };
    }

    internal static (RetentionSnapshot Snapshot, RetentionPolicy Policy) Generate(int seed)
    {
        var random = new Random(seed);
        string[] cameras = CameraIds[..random.Next(1, CameraIds.Length + 1)];
        int slots = random.Next(1, 60);
        DateTimeOffset oldest = Footage.Now.AddDays(-random.Next(1, 45));
        TimeSpan step = (Footage.Now - oldest) / slots;
        bool evenLengths = random.Next(2) == 0;

        var segments = new List<RecordedSegment>();
        foreach (string camera in cameras)
        {
            int bitrate = random.Next(4) == 0 ? 10 : 1;
            foreach (StreamRole stream in Streams)
            {
                for (int i = 0; i < slots; i++)
                {
                    if (random.Next(4) > 0)
                    {
                        segments.Add(new RecordedSegment(
                            new SegmentId(camera, stream, oldest + (step * i)),
                            evenLengths ? Footage.Minute : TimeSpan.FromSeconds(random.Next(0, 90)),
                            random.Next(0, 500) * bitrate / (stream == StreamRole.Sub ? 5 : 1)));
                    }
                }
            }
        }

        var events = new List<RecordedEvent>();
        int eventCount = random.Next(0, 12);
        for (int i = 0; i < eventCount; i++)
        {
            DateTimeOffset start = oldest + ((Footage.Now - oldest) * random.NextDouble());
            events.Add(new RecordedEvent(
                CameraIds[random.Next(CameraIds.Length)],
                start,
                random.Next(5) == 0 ? null : start.AddSeconds(random.Next(0, 7200)),
                random.Next(4) > 0,
                TimeSpan.FromSeconds(random.Next(0, 60)),
                TimeSpan.FromSeconds(random.Next(0, 60))));
        }

        // Some ranges end exactly on the first instant of a stored segment, or begin exactly at its end.
        int aligned = segments.Count > 0 ? random.Next(0, 4) : 0;
        for (int i = 0; i < aligned; i++)
        {
            RecordedSegment at = segments[random.Next(segments.Count)];
            TimeSpan pre = TimeSpan.FromSeconds(random.Next(0, 60));
            TimeSpan post = TimeSpan.FromSeconds(random.Next(0, 60));
            bool endsOnStart = random.Next(2) == 0;
            DateTimeOffset end = endsOnStart ? at.Id.StartUtc - post : at.Id.StartUtc + at.Duration + pre + TimeSpan.FromSeconds(random.Next(0, 600));
            DateTimeOffset start = endsOnStart ? end.AddSeconds(-random.Next(0, 600)) : at.Id.StartUtc + at.Duration + pre;
            events.Add(new RecordedEvent(at.Id.CameraId, start, end, true, pre, post));
        }

        var locked = new List<LockedRange>();
        int lockCount = random.Next(2) == 0 ? random.Next(1, 4) : 0;
        for (int i = 0; i < lockCount && segments.Count > 0; i++)
        {
            // Around a stored segment, so that most locks hold something, and sometimes over several.
            SegmentId anchor = segments[random.Next(segments.Count)].Id;
            DateTimeOffset start = anchor.StartUtc.AddSeconds(random.Next(-30, 30));
            locked.Add(new LockedRange(anchor.CameraId, start, start + (step * (3 * random.NextDouble()))));
        }

        if (segments.Count > 0 && random.Next(4) == 0)
        {
            RecordedSegment at = segments[random.Next(segments.Count)];
            locked.Add(random.Next(2) == 0
                ? new LockedRange(at.Id.CameraId, at.Id.StartUtc.AddSeconds(-random.Next(0, 600)), at.Id.StartUtc)
                : new LockedRange(at.Id.CameraId, at.Id.StartUtc + at.Duration, (at.Id.StartUtc + at.Duration).AddSeconds(random.Next(0, 600))));
        }

        // Now and then a few rows that make no sense: a segment the planner must leave alone and count,
        // or an event or lock that makes it hold back a whole camera.
        if (segments.Count > 0 && random.Next(5) == 0)
        {
            int bad = random.Next(1, 4);
            for (int i = 0; i < bad; i++)
            {
                RecordedSegment near = segments[random.Next(segments.Count)];
                segments.Add(random.Next(5) switch
                {
                    0 => near with { SizeBytes = near.SizeBytes + random.Next(0, 50) },
                    1 => new RecordedSegment(near.Id with { StartUtc = near.Id.StartUtc.AddTicks(-1 - i) }, Footage.Minute, -random.Next(1, 500)),
                    2 => new RecordedSegment(near.Id with { StartUtc = near.Id.StartUtc.AddTicks(-10 - i) }, -Footage.Minute, random.Next(0, 500)),

                    // A malformed twin: the same id as a good row.
                    3 => near with { SizeBytes = -random.Next(1, 500) },
                    _ => near with { Duration = -Footage.Minute, SizeBytes = random.Next(0, 1000) },
                });
            }
        }

        if (random.Next(5) == 0)
        {
            string camera = CameraIds[random.Next(CameraIds.Length)];
            DateTimeOffset start = oldest + ((Footage.Now - oldest) * random.NextDouble());
            switch (random.Next(3))
            {
                case 0:
                    events.Add(new RecordedEvent(camera, start, start.AddTicks(-1), random.Next(2) == 0, Footage.PreRoll, Footage.PostRoll));
                    break;
                case 1:
                    events.Add(new RecordedEvent(camera, start, null, true, TimeSpan.FromTicks(-1), Footage.PostRoll));
                    break;
                default:
                    locked.Add(new LockedRange(camera, start, start.AddSeconds(-1)));
                    break;
            }
        }

        long total = Math.Max(1, segments.GroupBy(s => s.Id).Sum(g => g.Max(s => Math.Max(0, s.SizeBytes))));
        long limit = random.Next(3) switch
        {
            0 => total,
            1 => Math.Max(1, (long)(total * random.NextDouble() / 20)),
            _ => Math.Max(1, (long)(total * random.NextDouble())),
        };
        var policy = new RetentionPolicy
        {
            Global = RandomCamera(random),
            Cameras = CameraIds.Where(_ => random.Next(2) == 0).ToDictionary(c => c, _ => RandomCamera(random), StringComparer.Ordinal),
            SpaceLimitBytes = random.Next(5) == 0 ? limit * 2 : limit,
        };
        var snapshot = new RetentionSnapshot
        {
            Segments = Shuffled(random, segments),
            Events = Shuffled(random, events),
            Locked = Shuffled(random, locked),
            FilesystemCapacityBytes = policy.SpaceLimitBytes != limit ? limit : (random.Next(2) == 0 ? null : limit * 3),
        };
        return (snapshot, policy);
    }

    internal static List<T> Shuffled<T>(Random random, IEnumerable<T> items)
    {
        List<T> list = [.. items];
        for (int i = list.Count - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }

        return list;
    }

    /// <summary>
    /// <see cref="Generate"/>'s snapshot for the seed under the space strategy, with a policy drawn from its own random sequence (so
    /// <see cref="Generate"/> stays as it was): an age limit or none, every event mode, quality and share, both splits, and on some cameras
    /// Events only with its hold and the time it began. It never sets a cell cap.
    /// </summary>
    internal static (RetentionSnapshot Snapshot, RetentionPolicy Policy) GenerateSpace(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy days) = Generate(seed);
        var random = new Random(unchecked((seed * 7919) + 104_729));
        var policy = days with
        {
            Strategy = RetentionStrategy.Space,
            Global = RandomSpaceCamera(random),
            Cameras = CameraIds.Where(_ => random.Next(2) == 0).ToDictionary(c => c, _ => RandomSpaceCamera(random), StringComparer.Ordinal),
        };
        return (snapshot, policy);
    }

    /// <summary>
    /// <see cref="Generate"/>'s snapshot for the seed under the days strategy, with a policy drawn from its own random sequence (so
    /// <see cref="Generate"/> and <see cref="GenerateSpace"/> stay as they were): every event mode, quality and share, the share's own split,
    /// and on some cameras Events only with its hold and the time it began. The global retention never holds, as the wire never sends a
    /// hold there. It never sets a cell cap.
    /// </summary>
    internal static (RetentionSnapshot Snapshot, RetentionPolicy Policy) GenerateDaysShare(int seed)
    {
        (RetentionSnapshot snapshot, RetentionPolicy days) = Generate(seed);
        var random = new Random(unchecked((seed * 6007) + 7_368_787));
        var policy = days with
        {
            Global = RandomDaysCamera(random) with { EventsOnlyHold = null, EventsOnlySince = null },
            Cameras = CameraIds.Where(_ => random.Next(2) == 0).ToDictionary(c => c, _ => RandomDaysCamera(random), StringComparer.Ordinal),
        };
        return (snapshot, policy);
    }

    private static CameraRetention RandomDaysCamera(Random random)
    {
        CameraRetention camera = RandomCamera(random);
        bool eventsOnly = random.Next(3) == 0;
        return camera with
        {
            EventMode = (EventFootageMode)random.Next(3),
            EventQuality = (EventFootageQuality)random.Next(3),
            EventSpacePercent = random.Next(1, 91),
            EventQualityOwn = random.Next(2) == 0,
            EventHighQualityShare = random.Next(10, 91),
            EventsOnlyHold = eventsOnly ? TimeSpan.FromHours(random.Next(1, 72)) : null,
            EventsOnlySince = eventsOnly ? Footage.Now.AddHours(-random.Next(0, 24 * 30)) : null,
        };
    }

    private static CameraRetention RandomSpaceCamera(Random random)
    {
        CameraRetention camera = RandomCamera(random);
        bool eventsOnly = random.Next(4) == 0;
        return camera with
        {
            MaxDays = random.Next(3) == 0 ? null : random.Next(1, 41),
            EventMode = (EventFootageMode)random.Next(3),
            EventQuality = (EventFootageQuality)random.Next(3),
            EventSpacePercent = random.Next(1, 91),
            EventQualityOwn = random.Next(2) == 0,
            EventHighQualityShare = random.Next(10, 91),
            HighQualityShare = random.Next(10, 91),
            QualitySplit = (QualitySplit)random.Next(2),
            EventsOnlyHold = eventsOnly ? TimeSpan.FromHours(random.Next(1, 72)) : null,
            EventsOnlySince = eventsOnly ? Footage.Now.AddHours(-random.Next(0, 24 * 30)) : null,
        };
    }
}
