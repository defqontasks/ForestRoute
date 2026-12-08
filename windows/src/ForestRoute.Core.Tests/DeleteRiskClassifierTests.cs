using ForestRoute.Core.Exploration;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class DeleteRiskClassifierTests
{
    private static DeleteRiskClassifier Create() => new(@"C:\Windows", @"C:\ProgramData",
        @"D:\Tools\ForestRoute", [@"C:\Program Files", @"C:\Program Files (x86)"]);

    [Theory]
    [InlineData(@"C:\Windows")]
    [InlineData(@"C:\Windows\System32")]
    [InlineData(@"C:\Windows\SysWOW64")]
    [InlineData(@"C:\Windows\WinSxS")]
    [InlineData(@"C:\Windows\System32\DriverStore")]
    [InlineData(@"C:\Windows\System32\DriverStore\FileRepository")]
    [InlineData(@"C:\Windows\Fonts")]
    [InlineData(@"C:\Windows\System32\config")]
    [InlineData(@"C:\Boot")]
    [InlineData(@"D:\EFI")]
    [InlineData(@"C:\Recovery")]
    [InlineData(@"E:\System Volume Information")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender Advanced Threat Protection")]
    [InlineData(@"C:\ProgramData\Microsoft\Crypto")]
    [InlineData(@"C:\ProgramData\Microsoft\SystemCertificates")]
    [InlineData(@"C:\ProgramData\Microsoft\Network")]
    [InlineData(@"C:\ProgramData\Microsoft\Search")]
    [InlineData(@"C:\ProgramData\Microsoft\Provisioning")]
    [InlineData(@"C:\ProgramData\Microsoft\Diagnosis")]
    [InlineData(@"C:\ProgramData\Microsoft\Wlansvc")]
    public void WindowsDirectoriesAndTheirDescendantsWarnIncludingExtendedPaths(string path)
    {
        var classifier = Create();
        foreach (string candidate in new[] { path, path + @"\", path + @"\child\file.dat", @"\\?\" + path })
        {
            var warning = classifier.Classify(candidate);
            Assert.Equal(DeleteRiskLevel.Windows, warning.Level);
            Assert.StartsWith("Can break Windows:", warning.Message);
        }
    }

    [Theory]
    [InlineData(@"C:\pagefile.sys")]
    [InlineData(@"C:\hiberfil.sys")]
    [InlineData(@"C:\swapfile.sys")]
    [InlineData(@"D:\pagefile.sys")]
    [InlineData(@"\\?\C:\HIBERFIL.SYS")]
    public void SystemMemoryFilesWarnAtDriveRoots(string path) =>
        Assert.Equal(DeleteRiskLevel.Windows, Create().Classify(path).Level);

    [Theory]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files\Vendor\app.exe")]
    [InlineData(@"C:\Program Files (x86)")]
    [InlineData(@"C:\Program Files (x86)\Vendor\app.exe")]
    [InlineData(@"\\?\C:\Program Files\Vendor\app.exe")]
    [InlineData(@"\\?\C:\Program Files (x86)\Vendor\app.exe")]
    [InlineData(@"C:\ProgramData\Vendor\settings.db")]
    [InlineData(@"C:\ProgramData\Microsoft\WindowsTools\data.db")]
    public void InstalledApplicationsGetStrongApplicationWarningNotWindowsFatality(string path)
    {
        var warning = Create().Classify(path);
        Assert.Equal(DeleteRiskLevel.Application, warning.Level);
        Assert.StartsWith("May break an application:", warning.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BothProgramFilesRootsAreRecognizedFor32And64BitProcessLocations(bool process32Bit)
    {
        // A 32-bit process reports x86 for ProgramFiles; ProgramW6432 supplies the native folder.
        string programFiles = process32Bit ? @"D:\Apps32" : @"D:\Apps64";
        var classifier = new DeleteRiskClassifier(@"C:\Windows", @"C:\ProgramData", @"D:\ForestRoute",
            [programFiles, @"D:\Apps32", @"D:\Apps64"]);
        foreach (string path in new[] { @"C:\Program Files", @"C:\Program Files (x86)", @"D:\Apps32", @"D:\Apps64" })
            Assert.Equal(DeleteRiskLevel.Application, classifier.Classify(path + @"\app.exe").Level);
    }

    [Fact]
    public void ConventionalProgramFilesFallbackWorksWithOnlyX86KnownFolder()
    {
        var classifier = new DeleteRiskClassifier(@"C:\Windows", @"C:\ProgramData", @"D:\ForestRoute",
            [@"C:\Program Files (x86)", ""]);
        Assert.Equal(DeleteRiskLevel.Application, classifier.Classify(@"C:\Program Files\app.exe").Level);
        Assert.Equal(DeleteRiskLevel.Application, classifier.Classify(@"C:\Program Files (x86)\app.exe").Level);
    }

    [Fact]
    public void ProgramDataRootWarnsBecauseItContainsWindowsManagedData() =>
        Assert.Equal(DeleteRiskLevel.Windows, Create().Classify(@"C:\ProgramData").Level);

    [Theory]
    [InlineData(@"D:\Tools\ForestRoute")]
    [InlineData(@"D:\Tools\ForestRoute\ForestRoute.exe")]
    [InlineData(@"\\?\D:\Tools\ForestRoute\runtimes\library.dll")]
    public void PortableInstallationAndDescendantsNameForestRoute(string path)
    {
        var warning = Create().Classify(path);
        Assert.Equal(DeleteRiskLevel.Application, warning.Level);
        Assert.Contains("ForestRoute's own installation", warning.Message);
    }

    [Fact]
    public void InstallationWarningAlsoWorksInsideProgramFilesAndOnUncPaths()
    {
        foreach (string installation in new[] { @"C:\Program Files\ForestRoute", @"\\server\share\ForestRoute" })
        {
            var classifier = new DeleteRiskClassifier(@"C:\Windows", @"C:\ProgramData", installation, []);
            string path = installation + @"\ForestRoute.exe";
            Assert.Contains("ForestRoute's own installation", classifier.Classify(path).Message);
            if (installation.StartsWith(@"\\"))
                Assert.Equal(classifier.Classify(path), classifier.Classify(@"\\?\UNC\" + path[2..]));
        }
    }

    [Fact]
    public void DefaultClassifierProtectsTheActualRunningDirectory() =>
        Assert.Contains("ForestRoute's own installation", new DeleteRiskClassifier().Classify(AppContext.BaseDirectory).Message);

    [Theory]
    [InlineData(@"c:\wInDoWs\system32\kernel32.dll")]
    [InlineData("C:/Windows/System32/config/SYSTEM")]
    [InlineData(@"C:\Users\..\Windows\System32")]
    [InlineData(@"\\?\C:\Windows\Fonts\font.ttf")]
    public void CaseSeparatorsAndDotSegmentsAreNormalized(string path) =>
        Assert.Equal(DeleteRiskLevel.Windows, Create().Classify(path).Level);

    [Theory]
    [InlineData(@"C:\Users\Owner\Documents\report.docx")]
    [InlineData(@"\\?\C:\Users\Owner\Documents\report.docx")]
    [InlineData(@"C:\Users\Owner\Documents\Windows\notes.txt")]
    [InlineData(@"C:\Users\Owner\Documents\pagefile.sys")]
    [InlineData(@"C:\Windows.old\System32\kernel32.dll")]
    [InlineData(@"C:\WindowsBackup")]
    [InlineData(@"C:\Program Files Backup\app.exe")]
    [InlineData(@"C:\Program Files (x86) Backup\app.exe")]
    [InlineData(@"C:\ProgramDataBackup\Microsoft\Windows")]
    [InlineData(@"C:\Bootleg\file")]
    [InlineData(@"D:\EFI-backup\file")]
    [InlineData(@"C:\RecoveryNotes")]
    [InlineData(@"C:\System Volume Information Backup")]
    [InlineData(@"C:\pagefile.sys.bak")]
    [InlineData(@"D:\Tools\ForestRouteBackup\app.exe")]
    [InlineData(@"C:\Windows\..\Users\Owner\Documents\notes.txt")]
    [InlineData(@"\\server\share\Windows\file")]
    [InlineData(@"\\?\UNC\server\share\Boot\file")]
    public void OrdinaryFilesAndPrefixLookalikesHaveNoKnownWarning(string path)
    {
        var warning = Create().Classify(path);
        Assert.Equal(DeleteRiskLevel.None, warning.Level);
        Assert.Contains("does not mean", warning.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(@"Windows\System32")]
    [InlineData(@"C:Windows")]
    [InlineData(@"\\.\PhysicalDrive0")]
    [InlineData(@"C:\Windows\*")]
    [InlineData("C:\\Windows\\bad\0name")]
    public void UnsupportedPathsDoNotThrowOrClaimSafety(string? path) =>
        Assert.Equal(DeleteRiskWarning.None, Create().Classify(path));
}
