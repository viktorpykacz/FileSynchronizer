using FileSynchronizer.Core.Engine;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class PatternMatcherExtendedTests
{
    [Theory]
    [InlineData("docs/a/b.txt", "docs/**", true)]
    [InlineData("other/docs/a.txt", "docs/**", false)]
    [InlineData("abc.txt", "a?c.txt", true)]
    [InlineData("abbc.txt", "a?c.txt", false)]
    [InlineData("X.TMP", "*.tmp", true)]
    [InlineData("sub/Thumbs.db", "Thumbs.db", true)]
    [InlineData("$RECYCLE.BIN/x", "$RECYCLE.BIN/*", true)]
    [InlineData("System Volume Information/a", "System Volume Information/*", true)]
    [InlineData("backup/a.zip", "backup/*.zip", true)]
    [InlineData("other/backup/a.zip", "backup/*.zip", false)]
    [InlineData("backup/sub/a.zip", "backup/*.zip", false)]
    [InlineData("backup/sub/a.zip", "backup/**/*.zip", true)]
    [InlineData(@"sub\file.log", "sub/*.log", true)]
    [InlineData("/sub/file.log", "sub/*.log", true)]
    [InlineData("sub/file.log", @"sub\*.log", true)]
    [InlineData("file(1).txt", "file(1).txt", true)]
    public void MatchesAny_ExtendedGlobCases_ReturnsExpected(string relativePath, string pattern, bool expected)
    {
        var result = PatternMatcher.MatchesAny(relativePath, new[] { pattern });

        Assert.Equal(expected, result);
    }

    [Fact]
    public void MatchesAny_EmptyPatternList_ReturnsFalse()
    {
        var result = PatternMatcher.MatchesAny("docs/readme.txt", Array.Empty<string>());

        Assert.False(result);
    }

    [Fact]
    public void MatchesAny_EmptyAndWhitespacePatterns_ReturnsFalse()
    {
        var result = PatternMatcher.MatchesAny("docs/readme.txt", new[] { "", "  " });

        Assert.False(result);
    }

    [Fact]
    public void MatchesAny_MultiplePatternsOnlyLastMatches_ReturnsTrue()
    {
        var patterns = new[] { "*.tmp", "logs/**", "docs/*.md" };

        var result = PatternMatcher.MatchesAny("docs/notes.md", patterns);

        Assert.True(result);
    }
}
