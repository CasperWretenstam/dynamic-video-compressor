using System.Globalization;
using Dvc.Core.Compression;

namespace Dvc.Core.Tests;

public class TrimRangeTests
{
    [Theory]
    // Seeks to a second before the start, then drops that second.
    [InlineData(5.0, 13.0, "-ss 4", "-ss 1 -t 8")]
    [InlineData(5.0, null, "-ss 4", "-ss 1")]
    // Too close to the beginning to seek, so everything before it is dropped.
    [InlineData(0.5, 2.0, null, "-ss 0.5 -t 1.5")]
    [InlineData(1.0, 2.0, null, "-ss 1 -t 1")]
    [InlineData(0.0, 2.0, null, "-t 2")]
    [InlineData(0.0, null, null, null)]
    [InlineData(4.983333, 5.0, "-ss 3.983333", "-ss 1 -t 0.016667")]
    public void Arguments_SeekShortOfTheStartAndDropTheRest(double start, double? end, string? input, string? output)
    {
        var trim = new TrimRange(start, end);

        Assert.Equal(input, trim.InputArguments);
        Assert.Equal(output, trim.OutputArguments);
    }

    [Fact]
    public void Arguments_UseADotWhateverTheLanguage()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("sv-SE");
        try
        {
            var trim = new TrimRange(2.25, 3.5);

            Assert.Equal("-ss 1.25", trim.InputArguments);
            Assert.Equal("-ss 1 -t 1.25", trim.OutputArguments);
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData(2.0, 6.0, 10, 4)]
    [InlineData(2.0, null, 10, 8)]
    [InlineData(2.0, 6.0, 0, 4)]
    [InlineData(2.0, null, 0, 0)]
    public void DurationSeconds_RunsToTheEndOfTheVideoWithoutAnEnd(double start, double? end, double source, double expected)
    {
        Assert.Equal(expected, new TrimRange(start, end).DurationSeconds(source), precision: 10);
    }
}
