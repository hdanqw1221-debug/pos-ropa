using PosRopa.Domain;
using PosRopa.Infrastructure;
using Xunit;

namespace PosRopa.Tests;

public sealed class DatabasePathAuditTests
{
    [Theory]
    [InlineData(@"\\posropa-audit-unreachable.invalid\share\data\posropa.db")]
    [InlineData(@"\\?\UNC\posropa-audit-unreachable.invalid\share\data\posropa.db")]
    [InlineData("//posropa-audit-unreachable.invalid/share/data/posropa.db")]
    public void NetworkDatabaseIsRejectedBeforeCreatingDirectoriesOrContactingTheShare(string path)
    {
        Assert.Equal("database_network", Assert.Throws<PosException>(() => new SqlitePosStore(path)).Code);
    }

    [Fact]
    public void LocalPathValidationNormalizesWithoutCreatingItsDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "PosRopaPathAudit-" + Guid.NewGuid().ToString("N"), "data", "posropa.db");
        Assert.Equal(Path.GetFullPath(path), SqlitePosStore.ValidateLocalDatabasePath(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(path)));
    }
}
