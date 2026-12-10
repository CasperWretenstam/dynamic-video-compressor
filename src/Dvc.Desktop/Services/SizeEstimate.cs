using Dvc.Core.Compression;

namespace Dvc.Desktop.Services;

/// <summary>What an output size estimate (<c>SizeEstimate</c>) is: how sure it is, and why.</summary>
public enum SizeEstimateKind
{
    /// <summary>
    /// An encode aiming for a file size lands just under it, so the size is
    /// the target itself.
    /// </summary>
    UnderTarget,

    /// <summary>
    /// An encode aiming for a file size whose bitrate was lowered to the
    /// source's own, so it comes out at about this size, under the target.
    /// </summary>
    AtSourceBitrate,

    /// <summary>
    /// A quality tier's encode, which can't go over this size but usually
    /// comes out well below it: a limit, not an estimate.
    /// </summary>
    AtMost,
}

/// <summary>
/// Roughly how large a video comes out by a plan, worked out from the plan
/// alone, without encoding anything.
/// </summary>
/// <param name="SizeBytes">The size, in bytes.</param>
/// <param name="Kind">What the size means: a target, an estimate or a limit.</param>
public sealed record SizeEstimate(long SizeBytes, SizeEstimateKind Kind)
{
    /// <summary>
    /// The size a plan's encode comes out at, or null when there's nothing
    /// to go on: a CRF set directly, which has no bitrate limit, or a source
    /// of unknown duration.
    /// </summary>
    public static SizeEstimate? For(CompressionPlan plan)
    {
        var durationSeconds = plan.Source.DurationSeconds;
        var audioBitrateBps = plan.Output.AudioBitrateBps;

        switch (plan.Mode)
        {
            case TargetSizeEncode mode:
            {
                // Below the bitrate the target allows only when it was
                // lowered to the source's own.
                var allowedBitrateBps = durationSeconds > 0
                    ? VideoEncodingCalculator.BitrateFromTargetSize(mode.TargetSizeBytes, durationSeconds, audioBitrateBps)
                    : mode.VideoBitrateBps;
                if (mode.VideoBitrateBps >= allowedBitrateBps)
                {
                    return new SizeEstimate(mode.TargetSizeBytes, SizeEstimateKind.UnderTarget);
                }

                var sizeBytes = Math.Min(mode.TargetSizeBytes, BytesOver(mode.VideoBitrateBps + audioBitrateBps, durationSeconds));
                return new SizeEstimate(sizeBytes, SizeEstimateKind.AtSourceBitrate);
            }

            case ConstantQualityEncode { MaxRateBps: { } maxRateBps } when durationSeconds > 0:
                return new SizeEstimate(BytesOver(maxRateBps + audioBitrateBps, durationSeconds), SizeEstimateKind.AtMost);

            default:
                return null;
        }
    }

    private static long BytesOver(long bitsPerSecond, double durationSeconds) =>
        (long)Math.Round(bitsPerSecond * durationSeconds / 8);
}
