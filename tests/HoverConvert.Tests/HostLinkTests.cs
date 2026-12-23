using System.IO;

namespace HoverConvert.Tests;

public class HostLinkTests
{
    [Theory]
    [InlineData(true, "--hosted")]
    [InlineData(true, "--HOSTED")]
    [InlineData(false)]
    [InlineData(false, "hosted")]
    public void Hosted_mode_needs_the_argument(bool expected, params string[] args) =>
        Assert.Equal(expected, HostLink.IsRequested(args));

    [Fact]
    public void Commands_arrive_in_order_and_the_end_of_the_pipe_closes_the_link()
    {
        var log = new List<string>();
        new HostLink(new StringReader("howto\n\n  Tools \r\nlicenses"), log.Add, () => log.Add("<closed>")).Run();
        Assert.Equal(new[] { "howto", "tools", "licenses", "<closed>" }, log);
    }

    [Fact]
    public void A_broken_pipe_closes_the_link()
    {
        bool closed = false;
        new HostLink(new BrokenReader(), _ => { }, () => closed = true).Run();
        Assert.True(closed);
    }

    private sealed class BrokenReader : TextReader
    {
        public override string? ReadLine() => throw new IOException("The pipe has been ended.");
    }
}
