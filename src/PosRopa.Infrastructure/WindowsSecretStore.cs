using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PosRopa.Application;

namespace PosRopa.Infrastructure;

/// <summary>Secretos protegidos con DPAPI CurrentUser; no se guardan valores en configuración ni registros.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsSecretStore(string directory) : ISecretStore
{
    public void Save(string key, string value)
    {
        var path = PathFor(key);
        Directory.CreateDirectory(directory);
        var clear = Encoding.UTF8.GetBytes(value);
        try
        {
            var encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try { File.WriteAllBytes(temporary, encrypted); File.Move(temporary, path, true); }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public string? Read(string key)
    {
        var path = PathFor(key);
        if (!File.Exists(path)) return null;
        var clear = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
        try { return Encoding.UTF8.GetString(clear); }
        finally { CryptographicOperations.ZeroMemory(clear); }
    }

    public void Delete(string key) => File.Delete(PathFor(key));

    private string PathFor(string key)
    {
        if (!Regex.IsMatch(key, "^[a-zA-Z0-9._-]{1,80}$", RegexOptions.CultureInvariant))
            throw new ArgumentException("Identificador de secreto inválido.", nameof(key));
        return Path.Combine(directory, key + ".secret");
    }
}
