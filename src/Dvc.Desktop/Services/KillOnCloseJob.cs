using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Dvc.Desktop.Services;

/// <summary>
/// A Windows job object that kills every process in it once it's closed. A
/// process started by one already in the job joins the job too.
/// </summary>
/// <remarks>
/// The app puts its own process in one at startup (<c>AddCurrentProcess</c>),
/// so ffmpeg and ffprobe end with the app however it ends, even when it's
/// killed outright and gets no chance to stop them itself.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed partial class KillOnCloseJob : IDisposable
{
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private const uint JobObjectLimitSilentBreakawayOk = 0x1000;

    // The job holding the app's own process. Closing it would kill the app,
    // so it's kept open, and reachable so it's never finalized, for the rest
    // of the process's life. Windows closes it when the process ends, which
    // kills whatever the app started that's still running.
    private static KillOnCloseJob? s_currentProcessJob;

    private readonly SafeJobHandle _handle;

    private KillOnCloseJob(SafeJobHandle handle) => _handle = handle;

    /// <summary>A new job with no processes in it.</summary>
    /// <remarks>Throws <c>Win32Exception</c> if Windows refuses to create or set up the job.</remarks>
    public static KillOnCloseJob Create()
    {
        var handle = CreateJobObject(IntPtr.Zero, null);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new Win32Exception(error);
        }

        var job = new KillOnCloseJob(handle);
        try
        {
            job.SetLimits(JobObjectLimitKillOnJobClose);
        }
        catch
        {
            job.Dispose();
            throw;
        }

        return job;
    }

    /// <summary>
    /// Puts the app's own process in a new job that stays open until the app
    /// ends, so every process the app starts from then on is killed when the
    /// app ends, however it ends. Call it before starting any process; later
    /// calls do nothing.
    /// </summary>
    /// <remarks>
    /// Throws <c>Win32Exception</c> if Windows refuses. A process can be in
    /// nested jobs on Windows 8 and later, so it works when whatever started
    /// the app already put it in a job, as Visual Studio can.
    /// </remarks>
    public static void AddCurrentProcess()
    {
        if (s_currentProcessJob is not null)
        {
            return;
        }

        var job = Create();
        try
        {
            using var process = Process.GetCurrentProcess();
            job.Add(process);
        }
        catch
        {
            // Nothing is in the job yet, so closing it kills nothing.
            job.Dispose();
            throw;
        }

        s_currentProcessJob = job;
    }

    /// <summary>
    /// Puts a running process in the job. Processes it starts from then on
    /// join the job too.
    /// </summary>
    /// <remarks>Throws <c>Win32Exception</c> if Windows refuses.</remarks>
    public void Add(Process process)
    {
        if (!AssignProcessToJobObject(_handle, process.SafeHandle))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    /// <summary>
    /// Keeps the processes the app starts from now on out of the job it put
    /// itself in (<c>AddCurrentProcess</c>), so they run on after the app
    /// ends. Processes already in the job stay in it, and still end with the
    /// app. For handing over to a program that has to outlive the app, such
    /// as its updater. Does nothing if the app isn't in a job.
    /// </summary>
    /// <remarks>Throws <c>Win32Exception</c> if Windows refuses.</remarks>
    public static void LetNewProcessesOutliveTheApp() => s_currentProcessJob?.LetNewProcessesOutlive();

    /// <summary>
    /// Keeps processes the job's members start from now on out of the job,
    /// so they run on after it's closed.
    /// </summary>
    /// <remarks>Throws <c>Win32Exception</c> if Windows refuses.</remarks>
    public void LetNewProcessesOutlive() => SetLimits(JobObjectLimitKillOnJobClose | JobObjectLimitSilentBreakawayOk);

    /// <summary>Closes the job, killing every process still in it.</summary>
    public void Dispose() => _handle.Dispose();

    // Replaces the job's limits with the given flags. A job's limits can be
    // changed while processes are in it.
    private void SetLimits(uint limitFlags)
    {
        var limits = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation { LimitFlags = limitFlags },
        };
        if (!SetInformationJobObject(
                _handle, JobObjectExtendedLimitInformationClass, limits,
                (uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>()))
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateJobObjectW", SetLastError = true,
        StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeJobHandle CreateJobObject(IntPtr jobAttributes, string? name);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetInformationJobObject(
        SafeJobHandle job, int infoClass, in JobObjectExtendedLimitInformation info, uint infoLength);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AssignProcessToJobObject(SafeJobHandle job, SafeProcessHandle process);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr handle);

    // A job object's handle, closed when disposed or finalized.
    private sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeJobHandle() : base(ownsHandle: true)
        {
        }

        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    // The Win32 structs SetInformationJobObject takes, laid out as in the
    // Windows headers (JOBOBJECT_BASIC_LIMIT_INFORMATION, IO_COUNTERS and
    // JOBOBJECT_EXTENDED_LIMIT_INFORMATION). Only LimitFlags is set.
    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }
}
