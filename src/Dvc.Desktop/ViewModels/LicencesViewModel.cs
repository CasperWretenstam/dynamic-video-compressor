using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dvc.Desktop.Services;

namespace Dvc.Desktop.ViewModels;

/// <summary>
/// The licences window: the app's terms and the third-party notices, one tab
/// each, and a button that opens the folder holding every licence file.
/// </summary>
/// <param name="documents">The documents to show (<c>LicenceFiles.Load</c>).</param>
/// <param name="folder">The folder holding the licence files (<c>LicenceFiles.Folder</c>).</param>
public partial class LicencesViewModel(IReadOnlyList<LicenceDocument> documents, string folder, IFileManager fileManager)
    : ObservableObject
{
    /// <summary>The documents, one tab each, in the order they're shown.</summary>
    public IReadOnlyList<LicenceDocument> Documents { get; } = documents;

    /// <summary>
    /// Why the licence folder couldn't be opened, after Open folder
    /// (<c>OpenFolderCommand</c>) failed; null otherwise.
    /// </summary>
    [ObservableProperty]
    public partial string? Message { get; set; }

    /// <summary>Opens the folder holding the licence files in the system's file manager.</summary>
    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (!Directory.Exists(folder))
        {
            Message = $"{folder} is missing. Reinstalling the app restores it.";
            return;
        }

        Message = await fileManager.OpenFolderAsync(folder) ? null : $"{folder} couldn't be opened.";
    }
}
