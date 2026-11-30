using Dvc.Desktop.Services;
using Dvc.Desktop.ViewModels;

namespace Dvc.Desktop.Tests;

public class LicencesViewModelTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static readonly LicenceDocument[] Documents = [new("Terms", "the terms")];

    [Fact]
    public async Task OpenFolder_OpensTheLicenceFolder()
    {
        var fileManager = new FakeFileManager();
        var viewModel = new LicencesViewModel(Documents, _folder.Path, fileManager);

        await viewModel.OpenFolderCommand.ExecuteAsync(null);

        Assert.Equal([_folder.Path], fileManager.OpenedFolders);
        Assert.Null(viewModel.Message);
    }

    [Fact]
    public async Task OpenFolder_WhenTheFolderIsMissing_SaysSo()
    {
        var fileManager = new FakeFileManager();
        var missing = Path.Combine(_folder.Path, "Licenses");
        var viewModel = new LicencesViewModel(Documents, missing, fileManager);

        await viewModel.OpenFolderCommand.ExecuteAsync(null);

        Assert.Empty(fileManager.OpenedFolders);
        Assert.Equal($"{missing} is missing. Reinstalling the app restores it.", viewModel.Message);
    }

    [Fact]
    public async Task OpenFolder_WhenTheFileManagerFails_SaysSo()
    {
        var viewModel = new LicencesViewModel(Documents, _folder.Path, new FakeFileManager { Fails = true });

        await viewModel.OpenFolderCommand.ExecuteAsync(null);

        Assert.Equal($"{_folder.Path} couldn't be opened.", viewModel.Message);
    }
}
