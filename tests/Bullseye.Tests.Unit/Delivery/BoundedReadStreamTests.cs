using Bullseye.Media.Delivery;

namespace Bullseye.Tests.Unit.Delivery;

public class BoundedReadStreamTests
{
    private static readonly byte[] Bytes = [.. Enumerable.Range(0, 100).Select(i => (byte)i)];

    [Fact]
    public void Only_the_first_bytes_are_there_however_much_the_file_grows()
    {
        var grows = new MemoryStream();
        grows.Write(Bytes);
        grows.Position = 0;
        using var view = new BoundedReadStream(grows, 40);
        grows.Seek(0, SeekOrigin.End);
        grows.Write(Bytes);
        grows.Position = 0;
        byte[] read = new byte[100];

        Assert.Equal(40, view.Length);
        Assert.Equal(40, view.ReadAtLeast(read, 100, throwOnEndOfStream: false));
        Assert.Equal(Bytes[..40], read[..40]);
        Assert.Equal(0, view.Read(read, 0, 10));
    }

    [Fact]
    public async Task Seeking_works_inside_the_bound_as_a_range_request_needs()
    {
        await using var view = new BoundedReadStream(new MemoryStream(Bytes), 40);
        byte[] read = new byte[10];

        view.Seek(35, SeekOrigin.Begin);
        int got = await view.ReadAtLeastAsync(read, 10, throwOnEndOfStream: false);

        Assert.Equal(5, got);
        Assert.Equal(Bytes[35..40], read[..5]);
        Assert.True(view.CanSeek);
        Assert.False(view.CanWrite);
        Assert.Equal(40, view.Seek(10, SeekOrigin.End));
        Assert.Equal(30, view.Seek(-10, SeekOrigin.End));
    }

    [Fact]
    public void A_bound_beyond_the_file_is_the_files_length()
    {
        using var view = new BoundedReadStream(new MemoryStream(Bytes), 500);

        Assert.Equal(100, view.Length);
    }

    [Fact]
    public void Disposing_the_view_disposes_the_file()
    {
        var file = new MemoryStream(Bytes);
        new BoundedReadStream(file, 10).Dispose();

        Assert.False(file.CanRead);
    }
}
