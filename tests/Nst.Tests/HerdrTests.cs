using Xunit;

namespace Nst.Tests;

public class HerdrTests
{
    [Fact]
    public void Refuses_an_asset_whose_sha256_is_not_the_pinned_one()
    {
        var dir = Path.Combine(Path.GetTempPath(), "nst-" + Guid.NewGuid().ToString("N"));
        Assert.StartsWith("refused herdr-linux-x86_64", Herdr.Place([1, 2, 3], "herdr-linux-x86_64", dir));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Opens_reads_and_closes_a_session_through_the_pinned_herdr()
    {
        Assert.Equal(0, Herdr.Install(TextWriter.Null));
        var session = Herdr.Open(Path.GetTempPath());
        Assert.True(Herdr.Running(session.Name));
        Herdr.Read(session);
        Herdr.Close(session);
        Assert.False(Herdr.Running(session.Name));
    }

    [Fact]
    public void Starts_a_consumer_program_in_a_session_that_stays_open_for_it()
    {
        Assert.Equal(0, Herdr.Install(TextWriter.Null));
        var session = ConsumerSession.Start("echo consumer", Path.GetTempPath());
        try { Assert.True(Herdr.Running(session.Name)); }
        finally { Herdr.Close(session); }
    }
}
