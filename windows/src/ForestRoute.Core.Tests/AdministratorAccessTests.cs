using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using ForestRoute.Core.Permissions;
using Xunit;

namespace ForestRoute.Core.Tests;

public sealed class AdministratorAccessTests
{
    // An absolute path with spaces exercises the same executable-name handling as the workspace.
    private static readonly string Executable = Path.Combine(Path.GetTempPath(), "Forest Route", "ForestRoute.exe");

    [Theory]
    [InlineData(AdministratorStatus.Standard, true, "Running with standard access")]
    [InlineData(AdministratorStatus.Elevated, false, "Running as administrator")]
    [InlineData(AdministratorStatus.Unknown, false, "Administrator status unavailable")]
    public void PermissionGuidanceMatchesSessionWithoutLaunchingAnything(
        AdministratorStatus status, bool canRestart, string statusText)
    {
        int launches = 0;
        var access = new AdministratorAccess(status, () => Executable, _ => { launches++; return true; });
        var notice = new FolderAccessNotice(access.Status);
        Assert.Equal(canRestart, access.CanRestart);
        Assert.Equal(canRestart, notice.CanRestart);
        Assert.Equal(statusText, notice.StatusText);
        Assert.Contains("Disk Cleaner tools and the rest of ForestRoute remain available", notice.Availability);
        Assert.Contains("totals may be incomplete", notice.Availability);
        Assert.Contains("does not change folder permissions", notice.Availability);
        Assert.Equal(0, launches);
    }

    [Fact]
    public void ExplanationsDoNotPromiseFullAccessAndDescribeRestartConsequences()
    {
        var standard = new FolderAccessNotice(AdministratorStatus.Standard);
        Assert.Contains("Standard access cannot read", standard.Explanation);
        Assert.Contains("some protected folders may still be inaccessible", standard.Explanation);
        Assert.Contains("Windows administrator (UAC) prompt", standard.RestartExplanation);
        Assert.Contains("including any scan in progress", standard.RestartExplanation);
        Assert.Contains("Cancelling the prompt keeps this session running", standard.RestartExplanation);
        Assert.Contains("never requests elevation automatically", standard.RestartExplanation);
        Assert.Contains("even as administrator", new FolderAccessNotice(AdministratorStatus.Elevated).Explanation);
        Assert.StartsWith("1 folder was skipped", standard.Summary(1));
        Assert.StartsWith("2 folders were skipped", standard.Summary(2));
    }

    [Theory]
    [InlineData(AdministratorStatus.Elevated, AdministratorRestartResult.AlreadyElevated)]
    [InlineData(AdministratorStatus.Unknown, AdministratorRestartResult.Unavailable)]
    public async Task SessionsThatCannotRestartNeitherLaunchNorExit(
        AdministratorStatus status, AdministratorRestartResult expected)
    {
        var access = new AdministratorAccess(status, () => throw new Exception("Must not resolve executable"),
            _ => throw new Exception("Must not launch"));
        Assert.Equal(expected, await access.RestartAsync(() => throw new Exception("Must not exit")));
    }

    [Fact]
    public async Task SuccessfulExplicitRestartUsesRunasForThisExecutableThenExits()
    {
        ProcessStartInfo? launched = null;
        var events = new List<string>();
        var access = new AdministratorAccess(AdministratorStatus.Standard, () => Executable, start =>
        {
            launched = start;
            events.Add("launch");
            return true;
        });

        Assert.Equal(AdministratorRestartResult.Started, await access.RestartAsync(() => events.Add("exit")));
        Assert.Equal(["launch", "exit"], events);
        Assert.NotNull(launched);
        Assert.Equal(Executable, launched.FileName);
        Assert.Equal(Path.GetDirectoryName(Executable), launched.WorkingDirectory);
        Assert.True(launched.UseShellExecute);
        Assert.Equal("runas", launched.Verb);
        Assert.Empty(launched.Arguments);
        Assert.Empty(launched.ArgumentList);
    }

    [Theory]
    [InlineData(1223, AdministratorRestartResult.Cancelled)]
    [InlineData(2, AdministratorRestartResult.Failed)]
    [InlineData(5, AdministratorRestartResult.Failed)]
    [InlineData(740, AdministratorRestartResult.Failed)]
    public async Task UacCancellationOrWindowsFailureKeepsSessionAndAllowsRetry(
        int errorCode, AdministratorRestartResult expected)
    {
        int attempts = 0, exits = 0;
        var access = new AdministratorAccess(AdministratorStatus.Standard, () => Executable, _ =>
        {
            if (++attempts == 1) throw new Win32Exception(errorCode);
            return true;
        });
        Assert.Equal(expected, await access.RestartAsync(() => exits++));
        Assert.Equal(0, exits);
        Assert.Equal(AdministratorRestartResult.Started, await access.RestartAsync(() => exits++));
        Assert.Equal(2, attempts);
        Assert.Equal(1, exits);
    }

    [Fact]
    public async Task NoProcessReturnedKeepsCurrentSession()
    {
        var access = new AdministratorAccess(AdministratorStatus.Standard, () => Executable, _ => false);
        Assert.Equal(AdministratorRestartResult.Failed,
            await access.RestartAsync(() => throw new Exception("Must not exit")));
    }

    [Fact]
    public async Task ManagedLaunchFailuresDoNotThrowOrExit()
    {
        Exception[] failures = [new InvalidOperationException(), new IOException(), new UnauthorizedAccessException(),
            new SecurityException(), new ArgumentException(), new NotSupportedException()];
        foreach (var failure in failures)
        {
            var access = new AdministratorAccess(AdministratorStatus.Standard, () => Executable, _ => throw failure);
            Assert.Equal(AdministratorRestartResult.Failed,
                await access.RestartAsync(() => throw new Exception("Must not exit")));
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ForestRoute.exe")]
    [InlineData("ForestRoute.dll")]
    public async Task MissingOrRelativeExecutableCannotLaunchOrExit(string? executable)
    {
        var access = new AdministratorAccess(AdministratorStatus.Standard, () => executable,
            _ => throw new Exception("Must not launch"));
        Assert.Equal(AdministratorRestartResult.Failed,
            await access.RestartAsync(() => throw new Exception("Must not exit")));
    }

    [Fact]
    public async Task PendingUacDoesNotBlockCallerOrAllowDuplicatePrompts()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        int launches = 0, exits = 0;
        var access = new AdministratorAccess(AdministratorStatus.Standard, () => Executable, _ =>
        {
            Interlocked.Increment(ref launches);
            entered.SetResult();
            if (!release.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("Test did not release launch");
            throw new Win32Exception(1223);
        });
        Task<AdministratorRestartResult> pending = access.RestartAsync(() => exits++);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.False(pending.IsCompleted);
            Assert.Equal(AdministratorRestartResult.Busy, await access.RestartAsync(() => exits++));
            Assert.Equal(1, launches);
            Assert.Equal(0, exits);
        }
        finally { release.Set(); }
        Assert.Equal(AdministratorRestartResult.Cancelled, await pending);
        Assert.Equal(0, exits);
    }
}
