using System.Text.RegularExpressions;
using Dvc.Desktop.Services;

namespace Dvc.Desktop.Tests;

public class AppVersionTests
{
    [Theory]
    [InlineData("0.3.0", "0.3.0")]
    [InlineData("0.3.0+4f2c9e1a", "0.3.0")]
    [InlineData("0.3.1-alpha.0.4+4f2c9e1a", "0.3.1-alpha.0.4")]
    public void FromInformationalVersion_LeavesOutBuildMetadata(string informationalVersion, string expected)
    {
        Assert.Equal(expected, AppVersion.FromInformationalVersion(informationalVersion));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("+4f2c9e1a")]
    public void FromInformationalVersion_WithoutAVersion_IsUnknown(string? informationalVersion)
    {
        Assert.Equal("unknown", AppVersion.FromInformationalVersion(informationalVersion));
    }

    [Fact]
    public void Current_IsASemanticVersionWithoutBuildMetadata()
    {
        // Set by MinVer from the repository's tags, so the exact value
        // depends on the commit being built.
        Assert.Matches(new Regex(@"^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$"), AppVersion.Current);
    }
}
