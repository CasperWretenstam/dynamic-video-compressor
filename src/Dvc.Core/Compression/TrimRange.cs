using System.Globalization;

namespace Dvc.Core.Compression;

/// <summary>
/// The part of a source video to compress. The first frame kept is the one
/// at the start time, or the next one after it, and the last is the one
/// before the end time.
/// </summary>
/// <param name="StartSeconds">Where the part starts, in seconds from the start of the video.</param>
/// <param name="EndSeconds">
/// Where the part ends, in seconds from the start of the video. Null runs to
/// the end of the video.
/// </param>
public sealed record TrimRange(double StartSeconds, double? EndSeconds)
{
    /// <summary>
    /// How long the part is, in seconds. 0 when it runs to the end of a
    /// video whose duration is unknown.
    /// </summary>
    /// <param name="sourceDurationSeconds">The whole video's duration. Zero or less means unknown.</param>
    public double DurationSeconds(double sourceDurationSeconds)
    {
        var end = EndSeconds ?? sourceDurationSeconds;
        return end > 0 ? end - StartSeconds : 0;
    }

    // ffmpeg can seek in the file before decoding, which is fast, or decode
    // and drop frames up to the start, which is exact. In some files the fast
    // seek alone lands on the wrong frame, so it stops this far short of the
    // start, and the frames in between are dropped.
    internal const double SeekMarginSeconds = 1;

    /// <summary>
    /// How far ffmpeg seeks in the file before it starts decoding, in
    /// seconds. Short of the start, or 0 when the start is too close to the
    /// beginning to seek at all.
    /// </summary>
    internal double SeekSeconds => Math.Max(0, StartSeconds - SeekMarginSeconds);

    /// <summary>
    /// The ffmpeg options that go before the input: the seek in the file, or
    /// null when there's none.
    /// </summary>
    internal string? InputArguments => SeekSeconds > 0 ? $"-ss {Format(SeekSeconds)}" : null;

    /// <summary>
    /// The ffmpeg options that go with the output: how much to drop after the
    /// seek, and how much to keep after that. Null when neither is needed.
    /// </summary>
    internal string? OutputArguments
    {
        get
        {
            var drop = StartSeconds > 0 ? $"-ss {Format(StartSeconds - SeekSeconds)}" : null;
            var keep = EndSeconds is { } end ? $"-t {Format(end - StartSeconds)}" : null;
            return drop is null && keep is null ? null : string.Join(' ', new[] { drop, keep }.OfType<string>());
        }
    }

    // ffmpeg reads times in whole microseconds, with a dot whatever the
    // system's language.
    private static string Format(double seconds) => seconds.ToString("0.######", CultureInfo.InvariantCulture);
}
