using System.Text.Json.Nodes;
using Dvc.Desktop.Services;

namespace Dvc.Desktop.Tests;

public class LicenceFilesTests : IDisposable
{
    private readonly TempFolder _appFolder = new();

    public void Dispose() => _appFolder.Dispose();

    [Fact]
    public void Load_ReadsTheAppsTermsThenTheNotices()
    {
        var folder = Directory.CreateDirectory(LicenceFiles.Folder(_appFolder.Path)).FullName;
        File.WriteAllText(Path.Combine(folder, "LICENSE.txt"), "the terms");
        File.WriteAllText(Path.Combine(folder, "THIRD-PARTY-NOTICES.txt"), "the notices");

        var documents = LicenceFiles.Load(_appFolder.Path);

        Assert.Equal(
            [new LicenceDocument("Dynamic Video Compressor", "the terms"), new LicenceDocument("Third-party notices", "the notices")],
            documents);
    }

    [Fact]
    public void Load_WithoutTheFolder_SaysEachFileCouldNotBeRead()
    {
        var documents = LicenceFiles.Load(_appFolder.Path);

        var licence = Path.Combine(_appFolder.Path, "Licenses", "LICENSE.txt");
        var notices = Path.Combine(_appFolder.Path, "Licenses", "THIRD-PARTY-NOTICES.txt");
        Assert.Equal(
            [$"{licence} couldn't be read. Reinstalling the app restores it.", $"{notices} couldn't be read. Reinstalling the app restores it."],
            documents.Select(document => document.Text));
    }

    // The app's build copies its licence files next to it, and this test
    // project's build copies them on next to the tests.
    [Fact]
    public void TheBuildShipsTheAppsTermsAndNotices()
    {
        var documents = LicenceFiles.Load(AppContext.BaseDirectory);

        Assert.Contains("THE DESKTOP APP", documents[0].Text);
        Assert.Contains("GNU General Public License", documents[1].Text);
        foreach (var file in new[] { "dotnet-runtime.txt", "skiasharp-harfbuzzsharp.txt", "communitytoolkit-mvvm.txt" })
        {
            Assert.True(File.Exists(Path.Combine(LicenceFiles.Folder(AppContext.BaseDirectory), file)), $"{file} is missing");
        }
    }

    // Every package the app ships code from (from its own dependency file)
    // has to be named in the notices, by its own name or a shorter prefix
    // of it ("Avalonia" for Avalonia.Win32, "Microsoft.Extensions" for
    // Microsoft.Extensions.Logging). Adding a package without a notice fails
    // here.
    [Fact]
    public void TheNoticesNameEveryPackageTheAppShips()
    {
        var notices = LicenceFiles.Load(AppContext.BaseDirectory)[1].Text;
        var deps = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Dvc.Desktop.deps.json")))!;
        var target = deps["targets"]![deps["runtimeTarget"]!["name"]!.GetValue<string>()]!.AsObject();

        var shipped = target
            .Where(library => deps["libraries"]![library.Key]!["type"]!.GetValue<string>() == "package")
            .Where(library => library.Value!.AsObject().Any(asset => asset.Key is "runtime" or "native" or "runtimeTargets"))
            .Select(library => library.Key.Split('/')[0])
            .ToList();

        Assert.NotEmpty(shipped);
        var unnamed = shipped.Where(id => !Prefixes(id).Any(prefix => notices.Contains(prefix, StringComparison.Ordinal)));
        Assert.Empty(unnamed);
    }

    // "A.B.C" gives "A.B.C", "A.B" and "A", leaving out a bare "Microsoft"
    // or "System", which the notices mention for other reasons.
    private static IEnumerable<string> Prefixes(string id)
    {
        var parts = id.Split('.');
        return Enumerable.Range(1, parts.Length)
            .Select(count => string.Join('.', parts.Take(count)))
            .Where(prefix => prefix is not ("Microsoft" or "System"));
    }
}
