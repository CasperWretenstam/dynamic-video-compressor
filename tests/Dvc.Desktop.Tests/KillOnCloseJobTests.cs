using System.Diagnostics;
using System.Runtime.Versioning;
using Dvc.Desktop.Services;

namespace Dvc.Desktop.Tests;

[SupportedOSPlatform("windows")]
public class KillOnCloseJobTests
{
    [WindowsFact]
    public void ClosingTheJob_KillsTheProcessesInIt()
    {
        using var process = StartLongRunningProcess();
        try
        {
            var job = KillOnCloseJob.Create();
            job.Add(process);
            Assert.False(process.HasExited);

            job.Dispose();

            Assert.True(process.WaitForExit(5000), "The process was still running 5 seconds after the job closed.");
        }
        finally
        {
            StopIfRunning(process);
        }
    }

    [WindowsFact]
    public void ClosingTheJob_LeavesProcessesOutsideItRunning()
    {
        using var inside = StartLongRunningProcess();
        using var outside = StartLongRunningProcess();
        try
        {
            var job = KillOnCloseJob.Create();
            job.Add(inside);

            job.Dispose();

            Assert.True(inside.WaitForExit(5000));
            Assert.False(outside.HasExited);
        }
        finally
        {
            StopIfRunning(inside);
            StopIfRunning(outside);
        }
    }

    // Letting new processes outlive the job only affects processes started
    // from then on; one already in the job still ends with it.
    [WindowsFact]
    public void LetNewProcessesOutlive_KeepsTheProcessesAlreadyInTheJobInIt()
    {
        using var process = StartLongRunningProcess();
        try
        {
            var job = KillOnCloseJob.Create();
            job.Add(process);

            job.LetNewProcessesOutlive();
            job.Dispose();

            Assert.True(process.WaitForExit(5000), "The process was still running 5 seconds after the job closed.");
        }
        finally
        {
            StopIfRunning(process);
        }
    }

    // A windowless process that runs for about a minute unless it's killed.
    private static Process StartLongRunningProcess() =>
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"), "-n 60 127.0.0.1")
        {
            CreateNoWindow = true,
            RedirectStandardOutput = true,
        })!;

    private static void StopIfRunning(Process process)
    {
        if (!process.HasExited)
        {
            process.Kill();
        }
    }
}
