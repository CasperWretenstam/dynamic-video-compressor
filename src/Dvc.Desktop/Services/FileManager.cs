using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Microsoft.Extensions.Logging;

namespace Dvc.Desktop.Services;

/// <summary>Opens files and folders in the system's file manager, such as Windows Explorer.</summary>
public interface IFileManager
{
    /// <summary>
    /// Opens the folder holding the file at <c>path</c>, with the file
    /// selected where the system supports that. Returns whether the file
    /// manager could be started.
    /// </summary>
    Task<bool> ShowFileAsync(string path);

    /// <summary>Opens <c>folder</c>, which must exist. Returns whether the file manager could be started.</summary>
    Task<bool> OpenFolderAsync(string folder);
}

/// <summary>
/// Opens files and folders in the system's file manager: Explorer on
/// Windows, and whatever the system opens folders with elsewhere.
/// </summary>
/// <param name="owner">The window whose launcher opens folders.</param>
public sealed class FileManager(TopLevel owner, ILogger<FileManager> logger) : IFileManager
{
    public async Task<bool> ShowFileAsync(string path)
    {
        // Only Explorer can be asked to select a file; elsewhere the folder
        // opens without a selection.
        if (!OperatingSystem.IsWindows())
        {
            return await OpenFolderAsync(Path.GetDirectoryName(path)!);
        }

        try
        {
            // Explorer reads its own command line: the quoted path goes
            // straight after the comma.
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));
            return explorer is not null;
        }
        catch (Win32Exception ex)
        {
            logger.LogWarning(ex, "Could not start Explorer to show {Path}", path);
            return false;
        }
    }

    public async Task<bool> OpenFolderAsync(string folder)
    {
        var opened = owner.Launcher is { } launcher && await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(folder));
        if (!opened)
        {
            logger.LogWarning("Could not open {Folder} in the file manager", folder);
        }

        return opened;
    }
}
