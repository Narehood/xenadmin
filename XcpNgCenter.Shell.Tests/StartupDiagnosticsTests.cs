using XcpNgCenter.Shell.Services;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

public sealed class StartupDiagnosticsTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("startup-tests-");

    [Fact]
    public void FailureBeforeAvaloniaReportsStageAndCauseWithoutProfileData()
    {
        var diagnostics = new StartupDiagnostics(() => _root.FullName);
        string? report = null;
        var exit = Program.StartApplication(["private-argument"], diagnostics,
            _ => throw new TypeInitializationException("Application",
                new FileNotFoundException("private-hostname")), message => report = message);

        Assert.Equal(1, exit);
        var path = Path.Combine(_root.FullName, "startup-crash.log");
        Assert.Contains(path, report);
        Assert.Contains("FileNotFoundException", report);
        var trace = File.ReadAllText(Path.Combine(_root.FullName, "startup-trace.log"));
        var crash = File.ReadAllText(path);
        Assert.Contains("desktop-initializing", crash);
        Assert.Contains("TypeInitializationException", crash);
        Assert.Contains("FileNotFoundException", crash);
        Assert.Contains("process-start", trace);
        Assert.Contains("fatal", trace);
        Assert.DoesNotContain("private-", trace + crash + report);
    }

    [Fact]
    public void UnwritableLogFolderCannotPreventStartupOrMaskAnError()
    {
        var file = Path.Combine(_root.FullName, "blocked");
        File.WriteAllText(file, "original");
        var diagnostics = new StartupDiagnostics(() => file);
        Assert.Equal(7, Program.StartApplication([], diagnostics, _ => 7, Assert.Fail));
        string? report = null;
        Assert.Equal(1, Program.StartApplication([], diagnostics,
            _ => throw new InvalidOperationException(), message => report = message));
        Assert.Contains("could not be written", report);
        Assert.Equal("original", File.ReadAllText(file));
    }

    [Fact]
    public void FailuresAfterWindowStartupAreNotMisreportedAsStartupFailures()
    {
        var diagnostics = new StartupDiagnostics(() => _root.FullName);
        var expected = new InvalidOperationException();
        var actual = Assert.Throws<InvalidOperationException>(() =>
            Program.StartApplication([], diagnostics, _ =>
            {
                diagnostics.MarkReady();
                throw expected;
            }, Assert.Fail));
        Assert.Same(expected, actual);
        Assert.False(File.Exists(Path.Combine(_root.FullName, "startup-crash.log")));
    }

    [Fact]
    public void TraceRotatesOnceAtTheSizeLimit()
    {
        var path = Path.Combine(_root.FullName, "startup-trace.log");
        File.WriteAllText(path, new string('x', 130 * 1024));
        new StartupDiagnostics(() => _root.FullName).Trace("process-start");
        Assert.Contains("process-start", File.ReadAllText(path));
        Assert.True(new FileInfo(path).Length < 1024);
        Assert.Equal(130 * 1024, new FileInfo(path + ".previous").Length);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
