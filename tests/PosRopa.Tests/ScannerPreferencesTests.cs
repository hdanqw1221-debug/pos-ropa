using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class ScannerPreferencesTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "PosRopaScannerTests", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_directory, "scanner-ui.json");

    [Fact]
    public void ANewInstallationUsesEnterWithoutCreatingAFile()
    {
        Assert.Equal(ScannerSuffix.Enter, new ScannerPreferencesStore(FilePath).Load().Suffix);
        Assert.False(File.Exists(FilePath));
    }
    [Fact]
    public void TabPersistsAcrossNewStoreInstancesAndCanBeChangedBackToEnter()
    {
        new ScannerPreferencesStore(FilePath).Save(new(ScannerSuffix.Tab));
        Assert.Equal(ScannerSuffix.Tab, new ScannerPreferencesStore(FilePath).Load().Suffix);
        new ScannerPreferencesStore(FilePath).Save(new());
        Assert.Equal(ScannerSuffix.Enter, new ScannerPreferencesStore(FilePath).Load().Suffix);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }
    [Fact]
    public void InvalidSuffixDoesNotReplaceTheSavedPreference()
    {
        var store = new ScannerPreferencesStore(FilePath); store.Save(new(ScannerSuffix.Tab));
        Assert.Equal("scanner_suffix", Assert.Throws<PosException>(() => store.Save(new((ScannerSuffix)999))).Code);
        Assert.Equal(ScannerSuffix.Tab, store.Load().Suffix);
    }
    [Fact]
    public void CorruptedPreferenceProducesARecoverableMessage()
    {
        Directory.CreateDirectory(_directory); File.WriteAllText(FilePath, "{incompleto");
        var exception = Assert.Throws<PosException>(() => new ScannerPreferencesStore(FilePath).Load());
        Assert.Equal("scanner_preferences", exception.Code); Assert.Contains("Enter", exception.Message);
    }
    [Fact]
    public void PrefixAndDeviceNamePersistAndLegacyJsonLoadsCleanly()
    {
        Directory.CreateDirectory(_directory);
        File.WriteAllText(FilePath, "{\"Suffix\":1}");
        var legacy = new ScannerPreferencesStore(FilePath).Load();
        Assert.Equal(ScannerSuffix.Tab, legacy.Suffix);
        Assert.Equal("", legacy.Prefix);
        Assert.Equal("", legacy.DeviceName);

        var store = new ScannerPreferencesStore(FilePath);
        store.Save(new(ScannerSuffix.Enter, "^SCAN^", "Honeywell 1950G"));
        var loaded = store.Load();
        Assert.Equal(ScannerSuffix.Enter, loaded.Suffix);
        Assert.Equal("^SCAN^", loaded.Prefix);
        Assert.Equal("Honeywell 1950G", loaded.DeviceName);
        Assert.Equal("scanner_prefix", Assert.Throws<PosException>(() => store.Save(new(ScannerSuffix.Enter, new string('X', 25)))).Code);
    }
    public void Dispose()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "PosRopaScannerTests")) + Path.DirectorySeparatorChar;
        if (!Path.GetFullPath(_directory).StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Ruta de ensayo fuera del directorio permitido.");
        if (Directory.Exists(_directory)) Directory.Delete(_directory, recursive: true);
    }
}
