using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace Dvc.Desktop.Services;

/// <summary>What became of a file sent to the Recycle Bin (<c>IRecycleBin.MoveToRecycleBin</c>).</summary>
public enum RecycleOutcome
{
    /// <summary>The file is in the Recycle Bin, where the user can restore it.</summary>
    Recycled,

    /// <summary>
    /// The file was left where it was, because its drive has no Recycle Bin,
    /// such as a network drive or a USB stick, or the system has none.
    /// </summary>
    NoRecycleBin,

    /// <summary>
    /// The file was left where it was, because the system couldn't move it,
    /// such as when another program has it open.
    /// </summary>
    Failed,
}

/// <summary>Moves files to the Recycle Bin, so the user can get them back.</summary>
public interface IRecycleBin
{
    /// <summary>
    /// Moves the file at <c>path</c> to the Recycle Bin, without asking the
    /// user or showing any window. A file that can't go there is left where
    /// it is, never deleted outright by this app. Never throws.
    /// </summary>
    /// <remarks>
    /// Windows itself still deletes a file outright, rather than recycle it,
    /// when it's bigger than the Recycle Bin can hold, or when the user set
    /// the Recycle Bin to delete files straight away.
    /// </remarks>
    RecycleOutcome MoveToRecycleBin(string path);
}

/// <summary>
/// Moves files to the Windows Recycle Bin with the shell's own file
/// operation, the one Explorer uses. Only files on the computer's own drives
/// are moved: Windows deletes files on other drives outright instead of
/// recycling them, so those are left alone. On other systems nothing is
/// moved.
/// </summary>
public sealed partial class RecycleBin(ILogger<RecycleBin> logger) : IRecycleBin
{
    // SHFileOperation's operation and flags (shellapi.h).
    private const uint FileOperationDelete = 0x0003;
    private const ushort FlagSilent = 0x0004;
    private const ushort FlagNoConfirmation = 0x0010;
    private const ushort FlagAllowUndo = 0x0040;
    private const ushort FlagNoErrorUi = 0x0400;

    public RecycleOutcome MoveToRecycleBin(string path)
    {
        // The shell call below is declared for a 64-bit process.
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
        {
            return RecycleOutcome.NoRecycleBin;
        }

        // The shell only recycles a file given by its full path.
        var fullPath = Path.GetFullPath(path);
        if (!IsOnOwnDrive(fullPath))
        {
            return RecycleOutcome.NoRecycleBin;
        }

        var result = Delete(fullPath, out var aborted);
        if (result != 0 || aborted)
        {
            logger.LogWarning(
                "Could not move {Path} to the Recycle Bin (SHFileOperation returned 0x{Result:X}, aborted: {Aborted})",
                fullPath, result, aborted);
            return RecycleOutcome.Failed;
        }

        logger.LogInformation("Moved {Path} to the Recycle Bin", fullPath);
        return RecycleOutcome.Recycled;
    }

    // Whether the path is on a drive letter of a drive inside the computer
    // (or a USB hard drive, which reports itself the same way), the only
    // kind with a Recycle Bin. A path starting with \\, such as a network
    // share (\\server\share), is ruled out without asking Windows, which can
    // report a share it can't reach as a fixed drive.
    private bool IsOnOwnDrive(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        var isOwnDrive = root is { Length: > 0 }
            && !root.StartsWith(@"\\", StringComparison.Ordinal)
            && new DriveInfo(root).DriveType == DriveType.Fixed;
        if (!isOwnDrive)
        {
            logger.LogInformation("{Path} isn't on a drive with a Recycle Bin", fullPath);
        }

        return isOwnDrive;
    }

    // Asks the shell to delete the file with undo allowed, which moves it to
    // the Recycle Bin, with no confirmation, progress or error windows.
    // Returns 0 on success; aborted is set if the operation was cancelled.
    private static unsafe int Delete(string fullPath, out bool aborted)
    {
        // The list of files is double-null-terminated: the string's own
        // terminator, plus this one.
        fixed (char* from = fullPath + "\0")
        {
            var operation = new ShFileOpStruct
            {
                Func = FileOperationDelete,
                From = from,
                Flags = FlagAllowUndo | FlagNoConfirmation | FlagSilent | FlagNoErrorUi,
            };
            var result = SHFileOperationW(ref operation);
            aborted = operation.AnyOperationsAborted != 0;
            return result;
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHFileOperationW(ref ShFileOpStruct operation);

    // SHFILEOPSTRUCTW as laid out in a 64-bit process, the only kind the app
    // ships as. (A 32-bit process packs it to single bytes instead.)
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct ShFileOpStruct
    {
        public IntPtr Window;
        public uint Func;
        public char* From;
        public char* To;
        public ushort Flags;
        public int AnyOperationsAborted;
        public IntPtr NameMappings;
        public char* ProgressTitle;
    }
}
