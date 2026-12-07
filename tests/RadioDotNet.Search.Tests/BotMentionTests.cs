namespace RadioDotNet.Search.Tests;

public sealed class BotMentionTests
{
    [Theory]
    [InlineData("@ExampleBot Native AOT", "Native AOT")]
    [InlineData("Native @EXAMPLEBOT AOT", "Native AOT")]
    [InlineData("Native AOT @examplebot", "Native AOT")]
    [InlineData("@ExampleBot,\n сборщик мусора", "сборщик мусора")]
    [InlineData("@ExampleBot: C#", "C#")]
    [InlineData("@ExampleBot Redis @ExampleBot", "Redis")]
    [InlineData("@ExampleBot @OtherBot Redis", "@OtherBot Redis")]
    [InlineData("@ExampleBotExtra Redis", "@ExampleBotExtra Redis")]
    [InlineData("user@ExampleBot.org", "user@ExampleBot.org")]
    [InlineData("/help@ExampleBot", "/help@ExampleBot")]
    [InlineData("@ExampleBot 🦊 .NET", "🦊 .NET")]
    [InlineData("@ExampleBot", "")]
    public void RemovesOnlyOwnStandaloneMention(string text, string expected) =>
        Assert.Equal(expected, BotMention.Remove(text, "ExampleBot"));
}
