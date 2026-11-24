using Bullseye.Ai.Domain.Decode;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Testing;
using Bullseye.Tests.Unit.Ai;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>
/// A factory over two families, each a <c>colorblob</c> detector under another name: <c>blob-a</c> (version 1) of family
/// <c>fam-a</c> and <c>blob-b</c> (version 2) of family <c>fam-b</c>. It records every load and every disposal, and which family built
/// each detector.
/// </summary>
internal sealed class FakeDetectorFactory : IDetectorFactory
{
    private readonly Lock _gate = new();

    public FakeDetectorFactory(params string[] refused)
    {
        Refused = [.. refused];
    }

    public static ModelEntry EntryA { get; } = DetectorFactoryTests.ColorBlobEntry with { Name = "blob-a", Version = "1", Family = "fam-a", InputWidth = 512, InputHeight = 288 };

    public static ModelEntry EntryB { get; } = DetectorFactoryTests.ColorBlobEntry with { Name = "blob-b", Version = "2", Family = "fam-b", InputWidth = 384, InputHeight = 384 };

    /// <summary>Names that are known but fail to load, as a model no device can run.</summary>
    public HashSet<string> Refused { get; }

    /// <summary>Names whose load throws something no load should (a bug in a family), not a refusal.</summary>
    public HashSet<string> Throws { get; } = [];

    public List<string> Loads { get; } = [];

    public string? DefaultModel { get; set; } = EntryA.Name;

    /// <summary>Raised by a test as a registry read again (a model sent or taken away) raises it.</summary>
    public long Generation { get; set; }

    /// <summary>A gated load does not stop when cancelled, as a model compiling on a device does not.</summary>
    public bool Unstoppable { get; set; }

    /// <summary>Loads of these names wait until their gate is set, as a slow first load does.</summary>
    public Dictionary<string, ManualResetEventSlim> LoadGates { get; } = [];

    /// <summary>When set, every detection waits until it is set again: the worker stays on one frame.</summary>
    public ManualResetEventSlim? DetectGate { get; set; }

    /// <summary>When set, runs inside every detection: a test's clock moves by what the frame took.</summary>
    public Action? OnDetect { get; set; }

    public List<FakeDetector> Built { get; } = [];

    public IReadOnlyList<string> RefusedDevices => [];

    public IReadOnlyList<ModelEntry> Known => [EntryA, EntryB];

    public IDetector Load(string modelName, CancellationToken cancellation)
    {
        ManualResetEventSlim? held;
        lock (_gate)
        {
            held = LoadGates.GetValueOrDefault(modelName);
        }

        if (Unstoppable)
        {
            held?.Wait(CancellationToken.None);
        }
        else
        {
            held?.Wait(cancellation);
        }
        lock (_gate)
        {
            Loads.Add(modelName);
            ModelEntry entry = Known.FirstOrDefault(e => e.Name == modelName) ?? throw new DetectorLoadException($"No model entry is named {modelName}.");
            if (Throws.Contains(modelName))
            {
                throw new InvalidOperationException($"The family broke loading {modelName}.");
            }

            if (Refused.Contains(modelName))
            {
                throw new DetectorLoadException($"No device could load {modelName}.");
            }

            var detector = new FakeDetector(entry) { Gate = DetectGate, OnDetect = OnDetect };
            Built.Add(detector);
            return detector;
        }
    }

    public int Live
    {
        get
        {
            lock (_gate)
            {
                return Built.Count(d => !d.Disposed);
            }
        }
    }
}

/// <summary>The colorblob detector under a registry entry's name and family, counting its calls.</summary>
internal sealed class FakeDetector(ModelEntry entry) : IDetector
{
    private readonly ColorBlobDetector _inner = new(entry with { Family = ColorBlobFamily.FamilyName });
    private int _calls;

    public string Model => entry.Name;

    public string ModelVersion => entry.Version;

    public string Family => entry.Family;

    public string Device => "fake";

    public int InputWidth => entry.InputWidth;

    public int InputHeight => entry.InputHeight;

    public int Calls => Volatile.Read(ref _calls);

    public bool Disposed { get; private set; }

    /// <summary>When set, each call waits for it.</summary>
    public ManualResetEventSlim? Gate { get; init; }

    /// <summary>Runs inside each call.</summary>
    public Action? OnDetect { get; init; }

    /// <summary>The time of each frame the detector was called with.</summary>
    public List<DateTimeOffset> Seen { get; } = [];

    /// <summary>Set to make every call fail.</summary>
    public bool Broken { get; set; }

    public IReadOnlyList<Detection> Detect(DecodedFrame frame, float floor)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Gate?.Wait();
        OnDetect?.Invoke();
        lock (Seen)
        {
            Seen.Add(frame.At);
        }

        Interlocked.Increment(ref _calls);
        return Broken ? throw new InvalidOperationException("broken") : _inner.Detect(frame, floor);
    }

    public void Dispose() => Disposed = true;
}
