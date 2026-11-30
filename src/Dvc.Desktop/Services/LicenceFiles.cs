namespace Dvc.Desktop.Services;

/// <summary>
/// The licence files installed with the app, in a folder named
/// <c>Licenses</c> next to its exe: the app's own terms and the notices for
/// the third-party components it includes.
/// </summary>
public static class LicenceFiles
{
    /// <summary>The name of the folder next to the app's exe that holds its licence files.</summary>
    public const string FolderName = "Licenses";

    /// <summary>The app's own terms, inside the licence folder.</summary>
    public const string AppLicenceFileName = "LICENSE.txt";

    /// <summary>The notices for the third-party components, inside the licence folder.</summary>
    public const string NoticesFileName = "THIRD-PARTY-NOTICES.txt";

    /// <summary>The folder holding the licence files, whether or not it exists.</summary>
    /// <param name="appFolder">The folder holding the app's own exe.</param>
    public static string Folder(string appFolder) => Path.Combine(appFolder, FolderName);

    /// <summary>
    /// The app's terms and the third-party notices, in that order, read from
    /// the licence folder. A file that's missing or can't be read gives a
    /// document saying so, rather than an exception.
    /// </summary>
    /// <param name="appFolder">The folder holding the app's own exe.</param>
    public static IReadOnlyList<LicenceDocument> Load(string appFolder) =>
    [
        Read("Dynamic Video Compressor", Path.Combine(Folder(appFolder), AppLicenceFileName)),
        Read("Third-party notices", Path.Combine(Folder(appFolder), NoticesFileName)),
    ];

    private static LicenceDocument Read(string title, string path)
    {
        try
        {
            return new LicenceDocument(title, File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new LicenceDocument(title, $"{path} couldn't be read. Reinstalling the app restores it.");
        }
    }
}

/// <summary>One licence file, as the licences window shows it.</summary>
/// <param name="Title">The name of its tab, e.g. "Third-party notices".</param>
/// <param name="Text">The file's text, or a sentence saying it couldn't be read.</param>
public sealed record LicenceDocument(string Title, string Text);
