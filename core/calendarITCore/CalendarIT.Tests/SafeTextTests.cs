using CalendarIT.Infrastructure;

namespace CalendarIT.Tests;

public sealed class SafeTextTests
{
    [Theory]
    [InlineData("", "")]
    [InlineData("a\0b", "ab")]
    [InlineData("\0", "")]
    [InlineData("a\u001b[31mb\u0007", "a[31mb")]
    [InlineData("a\uFFFE\uFFFFb", "ab")]
    public void Clean_DropsWhatPostgresOrXmlCantTake(string text, string expected) =>
        Assert.Equal(expected, SafeText.Clean(text));

    [Fact] // not InlineData: an attribute can't hold half a surrogate pair
    public void Clean_DropsHalfAnEmoji_AndKeepsAWholeOne()
    {
        Assert.Equal("cut ", SafeText.Clean("cut \uD83D"));
        Assert.Equal("x😀", SafeText.Clean("\uDE00\uD83Dx😀"));
    }

    [Fact]
    public void Clean_ReturnsGoodTextAsItIs()
    {
        const string text = "Grüße\tan 😀\r\nalle \uFFFD";
        Assert.Same(text, SafeText.Clean(text));
    }
}
