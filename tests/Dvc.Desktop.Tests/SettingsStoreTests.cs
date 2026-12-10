using Dvc.Desktop.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dvc.Desktop.Tests;

public class SettingsStoreTests : IDisposable
{
    private readonly TempFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    // In a subfolder, as in AppData, so saving has to create it.
    private string FilePath => Path.Combine(_folder.Path, "Dynamic Video Compressor", "settings.json");

    private SettingsStore CreateStore() => new(NullLogger<SettingsStore>.Instance, FilePath);

    private void WriteFile(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, json);
    }

    [Fact]
    public void WithNoFile_StartsFromTheDefaults()
    {
        var store = CreateStore();

        Assert.Equal(CompressionSettings.Default, store.Current);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Update_SavesSettingsTheNextStoreLoads()
    {
        var settings = new CompressionSettings
        {
            Quality = "HigherQuality",
            MaxShortSide = null,
            MaxFps = 60,
            EncoderPreset = "veryfast",
            Method = CompressionMethod.Quality,
            TargetSizeMb = 9.5m,
            OutputFolder = _folder.Path,
            RecycleOriginals = true,
        };

        CreateStore().Update(settings);

        Assert.Equal(settings, CreateStore().Current);
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void Update_WritesReadableJson()
    {
        CreateStore().Update(CompressionSettings.Default with { MaxShortSide = null });

        var json = File.ReadAllText(FilePath);
        Assert.Contains("\"method\": \"fileSize\"", json);
        Assert.Contains("\"quality\": \"Balanced\"", json);
        Assert.DoesNotContain("aimForFileSize", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"maxShortSide\": null", json);
        Assert.Contains("\"outputFolder\": null", json);
        Assert.Contains("\"recycleOriginals\": false", json);
        Assert.DoesNotContain("resolvedOutputFolder", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("targetSizeBytes", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Update_WhenTheFileCantBeWritten_KeepsTheSettingsForNow()
    {
        // A folder where the file should be makes the write fail.
        Directory.CreateDirectory(FilePath);
        var store = CreateStore();
        var settings = CompressionSettings.Default with { EncoderPreset = "fast" };

        store.Update(settings);

        Assert.Equal(settings, store.Current);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ not json")]
    [InlineData("[1, 2, 3]")]
    [InlineData("null")]
    public void ACorruptFile_GivesTheDefaults(string json)
    {
        WriteFile(json);

        Assert.Equal(CompressionSettings.Default, CreateStore().Current);
    }

    [Fact]
    public void AnInvalidValue_FallsBackForThatSettingAndKeepsTheRest()
    {
        WriteFile("""
            {
              "quality": "Ultra",
              "maxShortSide": 1234,
              "maxFps": 60,
              "encoderPreset": "veryfast",
              "method": "smallest",
              "aimForFileSize": "yes",
              "targetSizeMb": -5,
              "recycleOriginals": 1
            }
            """);

        var settings = CreateStore().Current;

        Assert.Equal(CompressionSettings.Default.Quality, settings.Quality);
        Assert.Equal(CompressionSettings.Default.MaxShortSide, settings.MaxShortSide);
        Assert.Equal(60, settings.MaxFps);
        Assert.Equal("veryfast", settings.EncoderPreset);
        Assert.Equal(CompressionSettings.Default.Method, settings.Method);
        Assert.Equal(CompressionSettings.Default.TargetSizeMb, settings.TargetSizeMb);
        Assert.Equal(CompressionSettings.Default.RecycleOriginals, settings.RecycleOriginals);
    }

    [Theory]
    [InlineData("\"fileSize\"", CompressionMethod.FileSize)]
    [InlineData("\"quality\"", CompressionMethod.Quality)]
    [InlineData("\"Quality\"", CompressionMethod.Quality)]
    public void TheMethod_IsReadByName(string value, CompressionMethod expected)
    {
        WriteFile($$"""{ "method": {{value}} }""");

        Assert.Equal(expected, CreateStore().Current.Method);
    }

    [Theory]
    [InlineData("true", CompressionMethod.FileSize)]
    [InlineData("false", CompressionMethod.Quality)]
    public void AnEarlierVersionsFileSizeCheckBox_GivesTheSameMethod(string aimForFileSize, CompressionMethod expected)
    {
        // Earlier versions stored the method as a check box, and always
        // wrote it, so a file from one has it whatever the user chose.
        WriteFile($$"""{ "quality": "HigherQuality", "aimForFileSize": {{aimForFileSize}}, "targetSizeMb": 25 }""");

        var settings = CreateStore().Current;

        Assert.Equal(expected, settings.Method);
        Assert.Equal("HigherQuality", settings.Quality);
        Assert.Equal(25, settings.TargetSizeMb);
    }

    [Theory]
    [InlineData("\"quality\"", "true", CompressionMethod.Quality)]
    [InlineData("\"bogus\"", "false", CompressionMethod.Quality)]
    [InlineData("\"0\"", "false", CompressionMethod.Quality)]
    [InlineData("1", "true", CompressionMethod.FileSize)]
    public void TheMethod_WinsOverTheCheckBoxUnlessItsInvalid(string method, string aimForFileSize, CompressionMethod expected)
    {
        WriteFile($$"""{ "method": {{method}}, "aimForFileSize": {{aimForFileSize}} }""");

        Assert.Equal(expected, CreateStore().Current.Method);
    }

    [Fact]
    public void TheCustomQualityAndItsCrf_AreKept()
    {
        WriteFile("""{ "quality": "custom", "customCrf": 0 }""");

        var settings = CreateStore().Current;

        Assert.Equal(CompressionSettings.CustomQuality, settings.Quality);
        Assert.Equal(0, settings.CustomCrf);
    }

    [Theory]
    [InlineData("52")]
    [InlineData("-1")]
    [InlineData("22.5")]
    [InlineData("\"23\"")]
    public void ACrfOutOfRange_GetsTheDefault(string crf)
    {
        WriteFile($$"""{ "customCrf": {{crf}} }""");

        Assert.Equal(CompressionSettings.Default.CustomCrf, CreateStore().Current.CustomCrf);
    }

    [Fact]
    public void AMissingSetting_GetsItsDefault()
    {
        WriteFile("""{ "encoderPreset": "medium" }""");

        var settings = CreateStore().Current;

        Assert.Equal(CompressionSettings.Default with { EncoderPreset = "medium" }, settings);
    }

    [Fact]
    public void AnExplicitNullCap_KeepsTheSourcesValue()
    {
        WriteFile("""{ "maxShortSide": null, "maxFps": null }""");

        var settings = CreateStore().Current;

        Assert.Null(settings.MaxShortSide);
        Assert.Null(settings.MaxFps);
    }

    [Fact]
    public void Names_AreMatchedIgnoringCaseAndSpelledAsTheDefinitionsDo()
    {
        WriteFile("""{ "quality": "smallersize", "encoderPreset": "VERYSLOW" }""");

        var settings = CreateStore().Current;

        Assert.Equal("SmallerSize", settings.Quality);
        Assert.Equal("veryslow", settings.EncoderPreset);
    }

    [Theory]
    [InlineData("\"Compressed\"")]
    [InlineData("42")]
    [InlineData("\"\"")]
    public void AnOutputFolderThatIsntAFullPath_GetsTheDefault(string value)
    {
        WriteFile($$"""{ "outputFolder": {{value}}, "encoderPreset": "fast" }""");

        var settings = CreateStore().Current;

        Assert.Null(settings.OutputFolder);
        Assert.Equal("fast", settings.EncoderPreset);
    }

    [Fact]
    public void AnOutputFolderThatNoLongerExists_IsKept()
    {
        // As for a drive that's unplugged for now.
        var folder = Path.Combine(_folder.Path, "Gone");
        CreateStore().Update(TestSettings.SavingTo(folder));

        Assert.Equal(folder, CreateStore().Current.OutputFolder);
    }

    [Fact]
    public void Update_RaisesChangedOnlyWhenTheSettingsDiffer()
    {
        var store = CreateStore();
        var raised = 0;
        store.Changed += (_, _) => raised++;

        store.Update(store.Current);
        store.Update(store.Current with { EncoderPreset = "fast" });

        Assert.Equal(1, raised);
    }
}
