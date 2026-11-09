using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Bullseye.Ai.Host;
using Bullseye.Contracts.Ai;
using Google.Protobuf;

namespace Bullseye.Tests.Unit.AiHost;

/// <summary>The AI host's cache of the models the control host sends it (1d Task 18b): its own folder, hash before rename.</summary>
public sealed class SentModelsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "bullseye-sent-" + Guid.NewGuid().ToString("N"));
    private int _reloads;

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_sent_model_with_its_hash_is_kept_under_its_hash_and_listed()
    {
        using var sent = new SentModels(_directory, () => _reloads++);
        byte[] file = [.. Enumerable.Range(0, 5000).Select(i => (byte)i)];

        PutModelReply reply = await sent.PutAsync(Parts(Entry("alpha", file), file, chunk: 1024), CancellationToken.None);

        Assert.True(reply.Accepted, reply.Refused);
        string sha256 = Convert.ToHexStringLower(SHA256.HashData(file));
        Assert.Equal(file, await File.ReadAllBytesAsync(Path.Combine(_directory, sha256 + ".onnx")));
        Assert.Equal([("alpha", sha256)], sent.List());
        JsonNode list = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(_directory, "models.json")))!;
        Assert.Equal(sha256 + ".onnx", list["models"]![0]!["file"]!.GetValue<string>());
        Assert.Equal(1, _reloads);
    }

    [Fact]
    public async Task A_sent_model_whose_hash_differs_or_whose_size_is_wrong_is_not_kept()
    {
        using var sent = new SentModels(_directory, () => _reloads++);
        byte[] file = [.. Enumerable.Range(0, 3000).Select(i => (byte)i)];
        byte[] other = [.. file];
        other[10] ^= 1;

        PutModelReply differs = await sent.PutAsync(Parts(Entry("alpha", file), other, chunk: 700), CancellationToken.None);
        PutModelReply longer = await sent.PutAsync(Parts(Entry("alpha", file), [.. file, 1], chunk: 700), CancellationToken.None);
        PutModelReply shorter = await sent.PutAsync(Parts(Entry("alpha", file), file[..^1], chunk: 700), CancellationToken.None);

        Assert.False(differs.Accepted);
        Assert.False(longer.Accepted);
        Assert.False(shorter.Accepted);
        Assert.Empty(Directory.GetFiles(_directory));
        Assert.Equal(0, _reloads);
    }

    [Theory]
    [InlineData("../escape")]
    [InlineData("..")]
    [InlineData(".hidden")]
    [InlineData("a/b")]
    public async Task A_name_that_could_be_a_path_is_refused(string name)
    {
        using var sent = new SentModels(_directory, () => _reloads++);
        byte[] file = [1, 2, 3];

        PutModelReply reply = await sent.PutAsync(Parts(Entry(name, file), file, chunk: 2), CancellationToken.None);

        Assert.False(reply.Accepted);
        Assert.False(Directory.Exists(_directory) && Directory.EnumerateFileSystemEntries(_directory).Any());
    }

    [Fact]
    public async Task Over_its_capacity_the_cache_takes_out_the_oldest_unused_model_never_the_one_in_use()
    {
        byte[] a = new byte[400];
        byte[] b = [.. Enumerable.Repeat((byte)1, 400)];
        byte[] c = [.. Enumerable.Repeat((byte)2, 400)];
        byte[] d = [.. Enumerable.Repeat((byte)3, 900)];
        using var sent = new SentModels(_directory, () => _reloads++, inUse: () => "a", capacity: 1000);
        Assert.True((await sent.PutAsync(Parts(Entry("a", a), a, chunk: 100), CancellationToken.None)).Accepted);
        Assert.True((await sent.PutAsync(Parts(Entry("b", b), b, chunk: 100), CancellationToken.None)).Accepted);

        // c needs room: b, the oldest not in use, goes; a, in use, stays.
        Assert.True((await sent.PutAsync(Parts(Entry("c", c), c, chunk: 100), CancellationToken.None)).Accepted);
        Assert.Equal(["a", "c"], sent.List().Select(model => model.Name));

        // d cannot fit beside the model in use: refused, and nothing else changes.
        PutModelReply refused = await sent.PutAsync(Parts(Entry("d", d), d, chunk: 100), CancellationToken.None);
        Assert.False(refused.Accepted);
        Assert.Equal(["a", "c"], sent.List().Select(model => model.Name));
        Assert.Equal(2, Directory.GetFiles(_directory, "*.onnx").Length);
    }

    [Fact]
    public async Task Removing_a_model_deletes_its_file_and_keeps_the_others()
    {
        using var sent = new SentModels(_directory, () => _reloads++);
        byte[] a = [1, 2, 3, 4];
        byte[] b = [5, 6, 7];
        Assert.True((await sent.PutAsync(Parts(Entry("a", a), a, chunk: 4), CancellationToken.None)).Accepted);
        Assert.True((await sent.PutAsync(Parts(Entry("b", b), b, chunk: 4), CancellationToken.None)).Accepted);

        Assert.True(await sent.RemoveAsync("a", CancellationToken.None));
        Assert.False(await sent.RemoveAsync("a", CancellationToken.None));

        Assert.Equal(["b"], sent.List().Select(model => model.Name));
        Assert.Equal([Convert.ToHexStringLower(SHA256.HashData(b)) + ".onnx"], Directory.GetFiles(_directory, "*.onnx").Select(Path.GetFileName));
    }

    private static string Entry(string name, byte[] file) =>
        new JsonObject
        {
            ["name"] = name,
            ["version"] = "1",
            ["family"] = "yolo",
            ["file"] = "whatever.onnx",
            ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(file)),
        }.ToJsonString();

    private static async IAsyncEnumerable<ModelPart> Parts(string entry, byte[] file, int chunk)
    {
        long size = JsonNode.Parse(entry)!["sha256"] is null ? 0 : file.Length;
        yield return new ModelPart { EntryJson = entry, Size = Math.Max(size, 0) };
        await Task.Yield();
        for (int at = 0; at < file.Length; at += chunk)
        {
            yield return new ModelPart { Chunk = ByteString.CopyFrom(file, at, Math.Min(chunk, file.Length - at)) };
        }
    }
}
