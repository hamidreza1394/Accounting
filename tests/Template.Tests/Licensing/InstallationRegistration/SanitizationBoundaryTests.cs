using Infrastructure.Licensing.InstallationRegistration;
using Xunit;

namespace Template.Tests.Licensing.InstallationRegistration;

public sealed class SanitizationBoundaryTests
{
    [Fact]
    public void Sanitize_NeverExceedsTheLimitWhenAddingASeparatorSpace()
    {
        var input = new string('a', 255) + " b";
        var result = InstallationRegistrationProfileMapper.Sanitize(input, 256);

        Assert.NotNull(result);
        Assert.True(result!.Length <= 256);
        Assert.Equal(new string('a', 255), result);
        Assert.DoesNotContain(' ', result);
    }

    [Fact]
    public void Sanitize_ExactLimitIsPreserved()
    {
        var exact = new string('a', 256);
        Assert.Equal(exact, InstallationRegistrationProfileMapper.Sanitize(exact, 256));
    }

    [Fact]
    public void Sanitize_OverLimitIsTruncatedToTheLimit()
    {
        var over = new string('b', 300);
        var result = InstallationRegistrationProfileMapper.Sanitize(over, 256);
        Assert.NotNull(result);
        Assert.Equal(256, result!.Length);
    }

    [Fact]
    public void Sanitize_WhitespaceBeforeTheBoundaryDoesNotAddATrailingSpace()
    {
        var input = new string('a', 255) + "   tail";
        var result = InstallationRegistrationProfileMapper.Sanitize(input, 256);
        Assert.NotNull(result);
        Assert.True(result!.Length <= 256);
        Assert.Equal(new string('a', 255), result);
        Assert.DoesNotContain(' ', result);
    }

    [Fact]
    public void Sanitize_SoftwareLimitAndArchitectureLimitAreRespected()
    {
        Assert.Equal(128, InstallationRegistrationProfileMapper.Sanitize(new string('x', 400), 128)!.Length);
        Assert.Equal(32, InstallationRegistrationProfileMapper.Sanitize(new string('y', 40), 32)!.Length);
        var boundary = InstallationRegistrationProfileMapper.Sanitize(new string('y', 31) + " z", 32);
        Assert.NotNull(boundary);
        Assert.True(boundary!.Length <= 32);
        Assert.Equal(new string('y', 31), boundary);
    }

    [Fact]
    public void Sanitize_PreservesPersianAndUnicodeTextWithoutSemanticChange()
    {
        const string persian = "شرکت نمونه ایرانی — سرور تولید";
        Assert.Equal(persian, InstallationRegistrationProfileMapper.Sanitize(persian, 256));
    }

    [Fact]
    public void Sanitize_RemovesControlCharactersButKeepsUnicodeLetters()
    {
        var result = InstallationRegistrationProfileMapper.Sanitize("شرکت\u0001 نمونه\tسرور", 128);
        Assert.Equal("شرکت نمونه سرور", result);
    }

    [Fact]
    public void Sanitize_HandlesUnicodeAtTheBoundaryWithoutSplittingASurrogatePair()
    {
        var input = new string('a', 255) + "\U0001F680";
        var result = InstallationRegistrationProfileMapper.Sanitize(input, 256);
        Assert.NotNull(result);
        Assert.True(result!.Length <= 256);
        Assert.Equal(new string('a', 255), result);
    }

    [Fact]
    public void MapHardwareAndSoftware_RespectContractMaximumLengths()
    {
        var facts = InstallationRegistrationTestSupport.DefaultFacts with
        {
            CpuModel = new string('c', 255) + " tail",
            OperatingSystemBuild = new string('d', 127) + " tail",
            SqlServerEdition = new string('e', 127) + " tail",
            Architecture = "X64",
        };
        var hardware = InstallationRegistrationProfileMapper.MapHardware(facts);
        var software = InstallationRegistrationProfileMapper.MapSoftware(facts, "1.2.3");

        Assert.NotNull(hardware.CpuModel);
        Assert.True(hardware.CpuModel!.Length <= 256);
        Assert.NotNull(software.OperatingSystemBuild);
        Assert.True(software.OperatingSystemBuild!.Length <= 128);
        Assert.NotNull(software.SqlServerEdition);
        Assert.True(software.SqlServerEdition!.Length <= 128);
        Assert.Equal("X64", software.Architecture);
    }
}
