using ReapDeep.Ingestion.Capture;

namespace ReapDeep.UnitTests;

public class IdempotencyKeyTests
{
    [Theory]
    [InlineData(" import-abc ", "import-abc")]
    [InlineData("a", "a")]
    [InlineData("!~", "!~")]
    public void Keys_are_trimmed_visible_ascii(string header, string key)
    {
        Assert.True(IdempotencyKey.TryParse(header, out var parsed));
        Assert.Equal(key, parsed);
    }

    [Theory]
    [InlineData(" ")]
    [InlineData("a b")]
    [InlineData("çalışma")]
    [InlineData("tab\there")]
    public void Other_keys_are_refused(string header) => Assert.False(IdempotencyKey.TryParse(header, out _));

    [Fact]
    public void A_missing_header_means_no_key_and_long_keys_are_refused()
    {
        Assert.True(IdempotencyKey.TryParse(null, out var none));
        Assert.Null(none);
        Assert.True(IdempotencyKey.TryParse(new string('k', IdempotencyKey.MaxLength), out _));
        Assert.False(IdempotencyKey.TryParse(new string('k', IdempotencyKey.MaxLength + 1), out _));
    }
}
