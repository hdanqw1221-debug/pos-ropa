using System.Globalization;
using System.Security.Cryptography;
using PosRopa.Application;

namespace PosRopa.Infrastructure;

/// <summary>PBKDF2-SHA256 versionado, sal aleatoria de 32 bytes y comparación en tiempo constante.</summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    public const int Iterations = 600_000;
    private static readonly byte[] DummySalt = new byte[32];

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(32);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256$v1${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public bool Verify(string password, string encodedHash)
    {
        try
        {
            var parts = encodedHash.Split('$');
            if (parts.Length != 5 || parts[0] != "pbkdf2-sha256" || parts[1] != "v1" ||
                !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var iterations) ||
                iterations is < Iterations or > 2_000_000)
            {
                SimulateVerification(password);
                return false;
            }
            var salt = Convert.FromBase64String(parts[3]);
            var expected = Convert.FromBase64String(parts[4]);
            if (salt.Length != 32 || expected.Length != 32)
            {
                SimulateVerification(password);
                return false;
            }
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            SimulateVerification(password);
            return false;
        }
    }

    public void SimulateVerification(string password) =>
        _ = Rfc2898DeriveBytes.Pbkdf2(password, DummySalt, Iterations, HashAlgorithmName.SHA256, 32);
}
