using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class DataDirectoryPreferencesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "PosRopaStartup-" + Guid.NewGuid().ToString("N"));
    [Fact]
    public void ExplicitDirectorySurvivesApplicationUpdatesAndMissingDiskNeverCreatesAnEmptyReplacement()
    {
        var data = Path.Combine(_root, "tienda"); Directory.CreateDirectory(Path.Combine(data, "data"));
        var database = Path.Combine(data, "data", "posropa.db"); File.WriteAllText(database, "fixture");
        var settings = Path.Combine(_root, "preferences", "startup.json");
        var preferences = new DataDirectoryPreferences(settings); Assert.Null(preferences.Load());
        preferences.Save(data);
        Assert.Equal(Path.GetFullPath(data), new DataDirectoryPreferences(settings).Load());
        File.Delete(database);
        Assert.Equal("data_directory_missing", Assert.Throws<PosException>(() => preferences.Load()).Code);
        Assert.False(File.Exists(database));
        Assert.True(File.Exists(settings));
    }
    [Fact]
    public void InvalidSelectionOrSettingsNeverSilentlyFallsBackToAnotherStore()
    {
        var path = Path.Combine(_root, "startup.json"); Directory.CreateDirectory(_root);
        var preferences = new DataDirectoryPreferences(path);
        Assert.Equal("data_directory_missing", Assert.Throws<PosException>(() => preferences.Save(Path.Combine(_root, "inexistente"))).Code);
        Assert.False(Directory.Exists(Path.Combine(_root, "inexistente")));
        File.WriteAllText(path, "{invalid}");
        Assert.Equal("data_directory_setting", Assert.Throws<PosException>(() => preferences.Load()).Code);
    }
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
