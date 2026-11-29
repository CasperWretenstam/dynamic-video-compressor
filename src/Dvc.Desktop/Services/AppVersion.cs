using System.Reflection;

namespace Dvc.Desktop.Services;

/// <summary>The app's version, as set at build time from its release tag.</summary>
public static class AppVersion
{
    /// <summary>
    /// The version this build of the app reports: "0.3.0" for a build of the
    /// <c>desktop/v0.3.0</c> release tag, or a pre-release such as
    /// "0.3.1-alpha.0.4" for a build four commits after it.
    /// </summary>
    public static string Current { get; } = FromInformationalVersion(
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>
    /// The version to show from an assembly's informational version, without
    /// the build metadata after a "+" (the .NET SDK appends the commit hash).
    /// </summary>
    /// <param name="informationalVersion">The informational version, or null if the assembly has none.</param>
    /// <returns>The version, or "unknown" if there's none.</returns>
    public static string FromInformationalVersion(string? informationalVersion)
    {
        var version = informationalVersion?.Split('+')[0].Trim();
        return string.IsNullOrEmpty(version) ? "unknown" : version;
    }
}
