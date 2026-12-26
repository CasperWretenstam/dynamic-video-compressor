namespace Dvc.Core.Compression;

/// <summary>
/// What to compress and how, with every setting already resolved: the engine
/// reads no configuration of its own. Exactly one of a target size
/// (<c>TargetSizeBytes</c>), a quality tier (<c>QualityPreference</c>) and a
/// CRF (<c>Crf</c>) is set.
/// </summary>
public sealed record CompressionRequest
{
    /// <summary>The video file to compress.</summary>
    public required string InputPath { get; init; }

    /// <summary>
    /// Where in the video to start, in seconds from its beginning. The first
    /// frame kept is the one at this time, or the next one after it. Null
    /// starts at the beginning.
    /// </summary>
    public double? StartSeconds { get; init; }

    /// <summary>
    /// Where in the video to stop, in seconds from its beginning. The last
    /// frame kept is the one before this time. Null runs to the end.
    /// </summary>
    public double? EndSeconds { get; init; }

    /// <summary>
    /// The file size to stay under, in bytes, encoded at a bitrate derived
    /// from it. Null when a quality tier (<c>QualityPreference</c>) or a CRF
    /// (<c>Crf</c>) is set instead.
    /// </summary>
    public long? TargetSizeBytes { get; init; }

    /// <summary>
    /// The quality tier to encode at, one of the accepted tiers
    /// (<c>QualityPreferenceDefinitions.Tiers</c>). Its CRF is adjusted to
    /// the output resolution, and the bitrate gets a ceiling for unusually
    /// complex footage. Null when a target size (<c>TargetSizeBytes</c>) or
    /// a CRF (<c>Crf</c>) is set instead.
    /// </summary>
    public string? QualityPreference { get; init; }

    /// <summary>
    /// The libx264 CRF (constant rate factor) to encode at, from
    /// <c>EncoderPresetDefinitions.MinCrf</c> to <c>EncoderPresetDefinitions.MaxCrf</c>.
    /// Used exactly as given: unlike a tier's CRF, it isn't shifted to suit
    /// the output resolution, and it gets no bitrate ceiling. Null when a target size (<c>TargetSizeBytes</c>) or
    /// a quality tier (<c>QualityPreference</c>) is set instead.
    /// </summary>
    public int? Crf { get; init; }

    /// <summary>
    /// The output's short side in pixels, used as given, including
    /// upscaling. Null follows the source, lowered to the default cap
    /// (<c>DefaultMaxShortSide</c>) if it's larger.
    /// </summary>
    public int? ShortSide { get; init; }

    /// <summary>
    /// The output framerate, used as given, including raising it. Null
    /// follows the source, lowered to the default cap (<c>DefaultMaxFps</c>)
    /// if it's higher.
    /// </summary>
    public double? Fps { get; init; }

    /// <summary>
    /// The libx264 preset, one of the accepted presets
    /// (<c>EncoderPresetDefinitions.Presets</c>).
    /// </summary>
    public required string EncoderPreset { get; init; }

    /// <summary>
    /// Whether an encode aiming for a file size (<c>TargetSizeBytes</c>)
    /// runs in two passes: slower, but the encoder sees the whole clip's
    /// complexity up front. A quality-tier encode always runs one pass.
    /// </summary>
    public required bool TwoPass { get; init; }

    /// <summary>
    /// Caps the output's short side, in pixels, when no short side
    /// (<c>ShortSide</c>) is requested. Never upscales. Null disables the
    /// cap.
    /// </summary>
    public int? DefaultMaxShortSide { get; init; }

    /// <summary>
    /// Caps the output framerate when no framerate (<c>Fps</c>) is
    /// requested. Never raises it. Null disables the cap.
    /// </summary>
    public double? DefaultMaxFps { get; init; }
}
