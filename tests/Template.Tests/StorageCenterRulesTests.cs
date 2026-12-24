using Domain;
using Xunit;

namespace Template.Tests;

public sealed class StorageCenterRulesTests
{
    [Theory]
    [InlineData("  انبار   مركزي ", "انبار مرکزی")]
    [InlineData("الف\tب\nج", "الف ب ج")]
    [InlineData(null, "")]
    public void CleanUnifiesLettersAndSpaces(string? input, string expected) =>
        Assert.Equal(expected, StorageCenterRules.Clean(input));

    [Theory]
    [InlineData("", true)]
    [InlineData("031-35720000", true)]
    [InlineData("09131234567", true)]
    [InlineData("31-35720000", false)]
    [InlineData("031--35720000", false)]
    [InlineData("031-3572", false)]
    [InlineData("031-35720000\n", false)]
    public void PhoneFollowsTheApprovedPattern(string input, bool valid) =>
        Assert.Equal(valid, StorageCenterRules.IsPhone(input));

    [Fact]
    public void NextCodeFillsTheFirstGap_AndStopsWhenFull()
    {
        Assert.Equal("02", StorageCenterRules.NextCode(new HashSet<string> { "01", "03" }, 2));
        Assert.Null(StorageCenterRules.NextCode(Enumerable.Range(1, 9).Select(x => x.ToString()).ToHashSet(), 1));
    }
}
