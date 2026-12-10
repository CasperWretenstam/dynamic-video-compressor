namespace Dvc.Core.Compression;

/// <summary>The outcome of a successful encode.</summary>
/// <param name="Warnings">
/// Where the encode departed from the plan, such as an output that needed
/// re-encoding to fit its target size. Written to be shown to end users.
/// </param>
/// <param name="OutputSizeBytes">The output file's size, in bytes.</param>
/// <param name="VideoBitrateBps">
/// The video bitrate, in bps, an encode aiming for a file size finally used,
/// lower than planned if the output needed re-encoding to fit. Null for a
/// constant-quality encode, which has no set bitrate.
/// </param>
public sealed record CompressionResult(IReadOnlyList<string> Warnings, long OutputSizeBytes, long? VideoBitrateBps = null);
