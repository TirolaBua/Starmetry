using ScTelemetrie.Core.Update;

namespace ScTelemetrie.Tests;

/// <summary>"Check local": finding the newest local setup and deciding whether it is newer than the installation.</summary>
public class LocalSetupTests
{
    private static readonly DateTime Installed = new(2026, 12, 10, 16, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void HigherVersionIsNewer() =>
        Assert.True(Setup("0.24.0", Installed.AddDays(-1)).IsNewerThan(new Version(0, 23, 0), Installed));

    [Fact]
    public void LowerVersionIsNotNewer() =>
        Assert.False(Setup("0.22.0", Installed.AddDays(1)).IsNewerThan(new Version(0, 23, 0), Installed));

    [Fact]
    public void SameVersionBuiltAfterInstallIsNewer() =>
        Assert.True(Setup("0.23.0", Installed.AddMinutes(5)).IsNewerThan(new Version(0, 23, 0), Installed));

    [Fact]
    public void SameVersionBuiltBeforeInstallIsNotNewer() =>
        Assert.False(Setup("0.23.0", Installed.AddMinutes(-5)).IsNewerThan(new Version(0, 23, 0), Installed));

    [Fact]
    public void SameVersionWithoutInstallTimeIsNotNewer() =>
        Assert.False(Setup("0.23.0", Installed).IsNewerThan(new Version(0, 23, 0), null));

    [Fact]
    public void FindsHighestVersionThenNewestFile()
    {
        var dir = Directory.CreateTempSubdirectory("starmetry-local-").FullName;
        try
        {
            Touch(dir, "Starmetry-Setup-0.22.0.exe", Installed.AddDays(2));
            Touch(dir, "Starmetry-Setup-0.23.0.exe", Installed);
            Touch(dir, "Starmetry-Setup-beta.exe", Installed.AddDays(3));
            Touch(dir, "other.exe", Installed.AddDays(3));
            var s = LocalSetup.FindNewest(dir);
            Assert.NotNull(s);
            Assert.Equal(new Version(0, 23, 0), s.Version);
            Assert.Equal(Installed, s.BuiltUtc);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("/does/not/exist/starmetry")]
    public void NoFolderNoSetup(string? folder) => Assert.Null(LocalSetup.FindNewest(folder));

    private static LocalSetup Setup(string version, DateTime builtUtc) =>
        new(ReleaseInfo.ParseVersion(version)!, "x.exe", builtUtc);

    private static void Touch(string dir, string name, DateTime utc)
    {
        var f = Path.Combine(dir, name);
        File.WriteAllText(f, "");
        File.SetLastWriteTimeUtc(f, utc);
    }
}
