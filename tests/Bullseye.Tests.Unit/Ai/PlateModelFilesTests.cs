using System.Security.Cryptography;
using System.Text;
using Bullseye.Ai.Domain.Detection;
using Bullseye.Ai.Inference;
using Bullseye.Ai.Inference.Plates;

namespace Bullseye.Tests.Unit.Ai;

/// <summary>1f Task 11: the plate models come from the AI host's cache of the models the control host sent, checked by their hash.</summary>
public sealed class PlateModelFilesTests : IDisposable
{
    private readonly string _cache = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "bullseye-plates-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_cache, recursive: true);

    [Fact]
    public void The_reader_entry_brings_its_alphabet_slots_and_pad_and_the_last_sent_is_taken()
    {
        string older = File("older reader"), newer = File("newer reader"), finder = File("finder");
        List(Entry("old-ocr", "plate_ocr", "plate-ocr-slots", older), Entry("finder", "plate_detect", "plate-yolo-e2e", finder), Entry("new-ocr", "plate_ocr", "plate-ocr-slots", newer));

        (ModelEntry reader, string path) = PlateModelFiles.Pick(PlateModelFiles.Entries(_cache), _cache, "plate_ocr", PlateOcrFamily.Name);

        Assert.Equal("new-ocr", reader.Name);
        Assert.Equal(Path.Combine(_cache, newer + ".onnx"), path);
        Assert.Equal(("0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_", 10, "_"), (reader.Alphabet, reader.Slots, reader.Pad));
    }

    [Fact]
    public void A_missing_or_altered_plate_model_fails_its_load_with_the_reason()
    {
        string finder = File("finder");
        List(Entry("finder", "plate_detect", "plate-yolo-e2e", finder));
        System.IO.File.WriteAllText(Path.Combine(_cache, finder + ".onnx"), "changed on disk");

        DetectorLoadException altered = Assert.Throws<DetectorLoadException>(() => PlateModelFiles.Pick(PlateModelFiles.Entries(_cache), _cache, "plate_detect", PlateDetectorFamily.Name));
        DetectorLoadException missing = Assert.Throws<DetectorLoadException>(() => PlateModelFiles.Load(_cache, new DetectorOptions(), default));

        Assert.Contains("SHA-256", altered.Message, StringComparison.Ordinal);
        Assert.Contains("plate_detect", missing.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reader_the_formats_are_not_calibrated_for_is_refused_with_the_one_to_install()
    {
        // A box upgraded from cct-xs-v1 keeps its entry (9 slots, its first output) in the cache.
        string finder = File("finder"), old = File("v1 reader");
        List(Entry("finder", "plate_detect", "plate-yolo-e2e", finder), Entry("fpo-cct-xs-v1", "plate_ocr", "plate-ocr-slots", old, slots: 9, outputs: "[]"));

        DetectorLoadException refused = Assert.Throws<DetectorLoadException>(() => PlateModelFiles.Load(_cache, new DetectorOptions(), default));

        Assert.Contains("install fpo-cct-xs-v2", refused.Message, StringComparison.Ordinal);
        Assert.Throws<DetectorLoadException>(() => PlateModelFiles.Calibrated(PlateModelFiles.Entries(_cache)[1] with { Slots = 10 }));
        PlateModelFiles.Calibrated(PlateModelFiles.Entries(_cache)[1] with { Slots = 10, OutputNames = ["plate"] });
    }

    [Fact]
    public void An_empty_cache_names_the_model_to_install()
    {
        DetectorLoadException none = Assert.Throws<DetectorLoadException>(() => PlateModelFiles.Load(_cache, new DetectorOptions(), default));

        Assert.Contains("install it in the model library", none.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_list_that_cannot_be_read_fails_the_load_in_plain_words()
    {
        System.IO.File.WriteAllText(Path.Combine(_cache, "models.json"), "{ \"models\": [ { \"name\": ");

        DetectorLoadException broken = Assert.Throws<DetectorLoadException>(() => PlateModelFiles.Load(_cache, new DetectorOptions(), default));

        Assert.Contains("Send the models again from the model library", broken.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_sent_ctc_reader_is_checked_by_its_hash_and_loaded_only_when_a_plate_needs_it()
    {
        // Its file is no model: a reader that opened its session here would fail, so it must not.
        string cyrillic = File("cyrillic reader"), other = File("other reader");
        List(Ctc("cyr", cyrillic), Entry("new-ocr", "plate_ocr", "plate-ocr-slots", File("reader")), Ctc("cyr", other), Ctc("cyr-2", cyrillic));

        IReadOnlyList<Bullseye.Ai.Domain.Plates.IPlateSequenceReader> readers = PlateModelFiles.SequenceReaders(PlateModelFiles.Entries(_cache), _cache, new DetectorOptions());

        // One per name, the last sent; in the order sent.
        Assert.Equal(["cyr", "cyr-2"], readers.Select(reader => reader.Model));
        Assert.Equal(("АБВ0123", 0.1), (readers[0].Alphabet, readers[0].Gate));
        foreach (Bullseye.Ai.Domain.Plates.IPlateSequenceReader reader in readers)
        {
            reader.Dispose();
        }

    }

    [Fact]
    public void An_altered_optional_reader_is_left_out_with_a_warning_and_the_plates_still_load_their_own()
    {
        string cyrillic = File("cyrillic reader"), other = File("other reader");
        List(Ctc("cyr", cyrillic), Ctc("cyr-2", other));
        System.IO.File.WriteAllText(Path.Combine(_cache, cyrillic + ".onnx"), "changed on disk");
        var log = new CountingLogger();

        IReadOnlyList<Bullseye.Ai.Domain.Plates.IPlateSequenceReader> readers = PlateModelFiles.SequenceReaders(PlateModelFiles.Entries(_cache), _cache, new DetectorOptions(), log);

        Assert.Equal(["cyr-2"], readers.Select(reader => reader.Model));
        Assert.Equal(1, log.Warnings);
        Assert.Contains("SHA-256", log.Last, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reader_that_cannot_be_opened_is_tried_once_logged_once_and_reads_nothing()
    {
        // No device of the order takes it (a device this build does not know: the unit tests load no runtime), so opening it fails. The plate job goes on with no CTC read, and the next plate does not try again.
        List(Ctc("cyr", File("not a model")));
        var log = new CountingLogger();
        Bullseye.Ai.Domain.Plates.IPlateSequenceReader reader = Assert.Single(
            PlateModelFiles.SequenceReaders(PlateModelFiles.Entries(_cache), _cache, new DetectorOptions { DeviceOrder = ["no-such-device"] }, log));
        var frame = new Bullseye.Ai.Domain.Decode.DecodedFrame(DateTimeOffset.UnixEpoch, 64, 32, new byte[64 * 32 * 3], new Bullseye.Ai.Domain.Frames.GreyPlane(16, 16, new byte[256]));

        for (int plate = 0; plate < 3; plate++)
        {
            Assert.Equal(0, reader.Read(frame, new Bullseye.Ai.Domain.Tier2.PixelRect(4, 4, 40, 10), default).Frames);
        }

        Assert.Equal(1, log.Warnings);
        reader.Dispose();
    }

    /// <summary>Counts the warnings written to it.</summary>
    private sealed class CountingLogger : Microsoft.Extensions.Logging.ILogger
    {
        public int Warnings { get; private set; }

        public string Last { get; private set; } = string.Empty;

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == Microsoft.Extensions.Logging.LogLevel.Warning)
            {
                Warnings++;
                Last = formatter(state, exception);
            }
        }
    }

    [Fact]
    public void A_ctc_entry_without_what_its_family_needs_is_refused()
    {
        List(Ctc("cyr", File("cyrillic reader")));
        ModelEntry entry = PlateModelFiles.Entries(_cache)[0];

        PlateCtcFamily.Check(entry);
        Assert.Throws<DetectorLoadException>(() => PlateCtcFamily.Check(entry with { Alphabet = null }));
        Assert.Throws<DetectorLoadException>(() => PlateCtcFamily.Check(entry with { Alphabet = "AAB" }));
        Assert.Throws<DetectorLoadException>(() => PlateCtcFamily.Check(entry with { Gate = 0 }));
        Assert.Throws<DetectorLoadException>(() => PlateCtcFamily.Check(entry with { ChannelOrder = "rgb" }));
        Assert.Throws<DetectorLoadException>(() => PlateCtcFamily.Check(entry with { TextOrder = "up" }));
        Assert.Throws<DetectorLoadException>(() => PlateCtcFamily.Check(entry with { Std = [0f] }));
    }

    private static string Ctc(string name, string sha) => $$"""
        { "name": "{{name}}", "version": "1", "task": "plate_ocr", "family": "plate-ocr-ctc", "file": "{{sha}}.onnx", "sha256": "{{sha}}",
          "inputWidth": 512, "inputHeight": 64, "resize": "height", "channelOrder": "grey", "scale": 0.003921569, "mean": [0.5], "std": [0.5],
          "classes": [], "outputNames": ["probs"], "alphabet": "АБВ0123", "gate": 0.1, "textOrder": "ltr", "licence": "Apache-2.0" }
        """;

    /// <summary>A model file named by its hash, as the AI host's cache keeps it; returns the hash.</summary>
    private string File(string content)
    {
        string sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        System.IO.File.WriteAllText(Path.Combine(_cache, sha + ".onnx"), content);
        return sha;
    }

    private void List(params string[] entries) =>
        System.IO.File.WriteAllText(Path.Combine(_cache, "models.json"), "{ \"models\": [" + string.Join(",", entries) + "] }");

    private static string Entry(string name, string task, string family, string sha, int slots = 10, string outputs = """["plate"]""") => $$"""
        { "name": "{{name}}", "version": "1", "task": "{{task}}", "family": "{{family}}", "file": "{{sha}}.onnx", "sha256": "{{sha}}",
          "inputWidth": 128, "inputHeight": 64, "resize": "stretch", "channelOrder": "rgb", "scale": 1, "classes": [], "outputNames": {{outputs}},
          "alphabet": "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_", "slots": {{slots}}, "pad": "_", "licence": "MIT" }
        """;
}
