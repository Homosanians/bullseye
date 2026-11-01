using Bullseye.Diagnostics;

namespace Bullseye.Tests.Unit.Diagnostics;

/// <summary>Reading the host's small files.</summary>
public class HostFilesTests
{
    [Fact]
    public void A_file_that_does_not_exist_reads_as_null()
    {
        Assert.Null(HostFiles.Read(Path.Combine(Path.GetTempPath(), "bullseye-no-such-file", "x")));
    }
}
