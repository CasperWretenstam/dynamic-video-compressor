namespace Dvc.Core.Compression;

/// <summary>
/// Everything an encode needs, worked out from a request and its probed
/// source (<c>CompressionPlanner.PlanEncode</c>).
/// </summary>
/// <param name="InputPath">The video file to compress.</param>
/// <param name="Source">What probing the source found, for the whole video even when only a part of it is compressed.</param>
/// <param name="Trim">The part of the video to compress, or null for all of it.</param>
/// <param name="Output">The output dimensions, framerate, audio bitrate and preset.</param>
/// <param name="Mode">Whether to encode at a constant quality or aim for a file size.</param>
/// <param name="Warnings">
/// Where the plan departs from the request, such as a target size that
/// allows more bitrate than the source has. Written to be shown to end
/// users.
/// </param>
public sealed record CompressionPlan(
    string InputPath, SourceInfo Source, TrimRange? Trim, OutputSettings Output, EncodeMode Mode,
    IReadOnlyList<string> Warnings)
{
    /// <summary>
    /// How long the output is, in seconds: the part of the video that's
    /// compressed, or all of it. 0 when it depends on the source's duration
    /// and that's unknown.
    /// </summary>
    public double DurationSeconds => Trim is null ? Source.DurationSeconds : Trim.DurationSeconds(Source.DurationSeconds);
}
