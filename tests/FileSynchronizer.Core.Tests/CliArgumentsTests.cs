using FileSynchronizer.Core.Models;
using FileSynchronizer.Core.Services;
using Xunit;

namespace FileSynchronizer.Core.Tests;

public class CliArgumentsTests
{
    [Fact]
    public void Parse_NoArguments_ReturnsInteractiveMode()
    {
        var result = CliArguments.Parse(Array.Empty<string>());

        Assert.Equal(CliMode.Interactive, result.Mode);
        Assert.Null(result.JobSelector);
        Assert.False(result.AssumeYes);
        Assert.False(result.DryRun);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData((object)new[] { "--help" })]
    [InlineData((object)new[] { "-h" })]
    [InlineData((object)new[] { "/?" })]
    [InlineData((object)new[] { "--HELP" })]
    [InlineData((object)new[] { "-H" })]
    [InlineData((object)new[] { "--run", "x", "--help" })]
    [InlineData((object)new[] { "-h", "--run", "x" })]
    [InlineData((object)new[] { "--yes", "/?" })]
    public void Parse_HelpOptionAnywhere_ReturnsHelpWithoutError(string[] args)
    {
        var result = CliArguments.Parse(args);

        Assert.Equal(CliMode.Help, result.Mode);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData((object)new[] { "--run", "Kopia USB" }, "Kopia USB", false, false)]
    [InlineData((object)new[] { "--RUN", "x", "-Y" }, "x", true, false)]
    [InlineData((object)new[] { "--run", "Zadanie", "--yes" }, "Zadanie", true, false)]
    [InlineData((object)new[] { "--run", "Zadanie", "-y" }, "Zadanie", true, false)]
    [InlineData((object)new[] { "--run", "Zadanie", "--dry-run" }, "Zadanie", false, true)]
    [InlineData((object)new[] { "--run", "Zadanie", "--YES", "--DRY-RUN" }, "Zadanie", true, true)]
    [InlineData((object)new[] { "--dry-run", "-y", "--run", "Kopia Dokumentów 2026" }, "Kopia Dokumentów 2026", true, true)]
    public void Parse_ValidRunOptions_ReturnsRunMode(string[] args, string expectedSelector, bool expectedYes, bool expectedDryRun)
    {
        var result = CliArguments.Parse(args);

        Assert.Equal(CliMode.Run, result.Mode);
        Assert.Equal(expectedSelector, result.JobSelector);
        Assert.Equal(expectedYes, result.AssumeYes);
        Assert.Equal(expectedDryRun, result.DryRun);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData((object)new[] { "--run" })]
    [InlineData((object)new[] { "--run", "--yes" })]
    [InlineData((object)new[] { "--run", "-y" })]
    [InlineData((object)new[] { "--run", "--dry-run" })]
    [InlineData((object)new[] { "--run", "" })]
    [InlineData((object)new[] { "--run", "   " })]
    [InlineData((object)new[] { "--yes" })]
    [InlineData((object)new[] { "-y" })]
    [InlineData((object)new[] { "--dry-run" })]
    [InlineData((object)new[] { "--yes", "--dry-run" })]
    [InlineData((object)new[] { "--run", "a", "--run", "b" })]
    public void Parse_InvalidCombinations_ReturnsHelpWithError(string[] args)
    {
        var result = CliArguments.Parse(args);

        Assert.Equal(CliMode.Help, result.Mode);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }

    [Theory]
    [InlineData((object)new[] { "--foo" }, "--foo")]
    [InlineData((object)new[] { "--run", "x", "--bar" }, "--bar")]
    [InlineData((object)new[] { "nieznany" }, "nieznany")]
    public void Parse_UnknownArgument_ReturnsErrorContainingArgumentName(string[] args, string expectedUnknown)
    {
        var result = CliArguments.Parse(args);

        Assert.Equal(CliMode.Help, result.Mode);
        Assert.NotNull(result.Error);
        Assert.Contains(expectedUnknown, result.Error);
    }

    [Fact]
    public void UsageText_ContainsOptionsAndExitCodes()
    {
        var text = CliArguments.UsageText;

        Assert.Contains("--run", text);
        Assert.Contains("--yes", text);
        Assert.Contains("--dry-run", text);
        Assert.Contains("0", text);
        Assert.Contains("1", text);
        Assert.Contains("2", text);
        Assert.Contains("3", text);
        Assert.Contains("4", text);
        Assert.Contains("5", text);

        Assert.Equal(0, CliExitCodes.Success);
        Assert.Equal(1, CliExitCodes.Errors);
        Assert.Equal(2, CliExitCodes.Conflicts);
        Assert.Equal(3, CliExitCodes.Usage);
        Assert.Equal(4, CliExitCodes.ConfirmationRequired);
        Assert.Equal(5, CliExitCodes.JobNotFound);
    }

    [Theory]
    [InlineData("d4f2a1b0-1234-4567-89ab-cdef01234567")]
    [InlineData("D4F2A1B0-1234-4567-89AB-CDEF01234567")]
    [InlineData("{d4f2a1b0-1234-4567-89ab-cdef01234567}")]
    [InlineData("{D4F2A1B0-1234-4567-89AB-CDEF01234567}")]
    [InlineData("d4f2a1b01234456789abcdef01234567")]
    [InlineData("  {D4F2A1B0-1234-4567-89AB-CDEF01234567}  ")]
    public void JobSelector_Find_ById_MatchesFormatsAndCasing(string selector)
    {
        var targetId = Guid.Parse("d4f2a1b0-1234-4567-89ab-cdef01234567");
        var first = new SyncJob { Id = Guid.NewGuid(), Name = "Inne zadanie" };
        var target = new SyncJob { Id = targetId, Name = "Kopia USB" };

        var found = JobSelector.Find(new[] { first, target }, selector, out var error);

        Assert.Same(target, found);
        Assert.Null(error);
    }

    [Fact]
    public void JobSelector_Find_ById_DisambiguatesDuplicateNames()
    {
        var job1 = new SyncJob { Id = Guid.NewGuid(), Name = "Kopia USB" };
        var job2 = new SyncJob { Id = Guid.NewGuid(), Name = "Kopia USB" };

        var found = JobSelector.Find(new[] { job1, job2 }, job2.Id.ToString("B").ToUpperInvariant(), out var error);

        Assert.Same(job2, found);
        Assert.Null(error);
    }

    [Theory]
    [InlineData("Kopia USB")]
    [InlineData("kopia usb")]
    [InlineData("KOPIA USB")]
    [InlineData("  kopia usb  ")]
    public void JobSelector_Find_ByName_IgnoresCaseAndSurroundingWhitespace(string selector)
    {
        var other = new SyncJob { Name = "Dokumenty" };
        var target = new SyncJob { Name = "Kopia USB" };

        var found = JobSelector.Find(new[] { other, target }, selector, out var error);

        Assert.Same(target, found);
        Assert.Null(error);
    }

    [Fact]
    public void JobSelector_Find_AmbiguousName_ReturnsNullAndAmbiguousError()
    {
        var job1 = new SyncJob { Name = "Kopia USB" };
        var job2 = new SyncJob { Name = "kopia usb " };

        var found = JobSelector.Find(new[] { job1, job2 }, "Kopia USB", out var error);

        Assert.Null(found);
        Assert.NotNull(error);
        Assert.Contains("niejednoznaczn", error, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Brak takiego zadania")]
    [InlineData("00000000-0000-0000-0000-000000000001")]
    public void JobSelector_Find_NotFound_ReturnsNullAndErrorWithSelector(string selector)
    {
        var jobs = new[] { new SyncJob { Name = "Kopia USB" } };

        var found = JobSelector.Find(jobs, selector, out var error);

        Assert.Null(found);
        Assert.NotNull(error);
        Assert.Contains(selector, error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t")]
    public void JobSelector_Find_EmptySelector_ReturnsNullAndError(string selector)
    {
        var jobs = new[] { new SyncJob { Name = "Kopia USB" } };

        var found = JobSelector.Find(jobs, selector, out var error);

        Assert.Null(found);
        Assert.False(string.IsNullOrWhiteSpace(error));
    }
}
