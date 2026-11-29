using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Dvc.Desktop.Services;

/// <summary>Asks the user to choose a folder.</summary>
public interface IFolderPicker
{
    /// <summary>
    /// The full path of the folder the user chose, or null if they cancelled
    /// or chose a folder that isn't on this machine.
    /// </summary>
    /// <param name="title">The picker's title, saying what the folder is for.</param>
    /// <param name="startFolder">
    /// The folder the picker opens in. Null, or a folder that doesn't exist,
    /// leaves it to the system.
    /// </param>
    Task<string?> PickFolderAsync(string title, string? startFolder);
}

/// <summary>Asks the user to choose a folder with the system's folder picker.</summary>
/// <param name="owner">The window the picker opens over.</param>
public sealed class FolderPicker(TopLevel owner) : IFolderPicker
{
    public async Task<string?> PickFolderAsync(string title, string? startFolder)
    {
        var storage = owner.StorageProvider;
        var start = startFolder is not null && Directory.Exists(startFolder)
            ? await storage.TryGetFolderFromPathAsync(startFolder)
            : null;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });

        // A remote or virtual location has no local path to save to.
        return folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
    }
}
