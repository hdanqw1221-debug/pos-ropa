using System.Security.Cryptography;
using System.Text.RegularExpressions;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

/// <summary>Copia imágenes PNG/JPEG a una carpeta local usando una clave de contenido, sin rutas externas persistidas.</summary>
public sealed class CatalogImageStore(string directory) : ICatalogImageStore
{
    public string Save(string sourcePath)
    {
        if (!File.Exists(sourcePath) || new FileInfo(sourcePath).Length is < 8 or > 10 * 1024 * 1024)
            throw new PosException("image_file", "Elige una imagen PNG o JPEG de hasta 10 MB.");
        var bytes = File.ReadAllBytes(sourcePath);
        var png = bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        var jpeg = bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255;
        if (!png && !jpeg) throw new PosException("image_file", "El archivo no tiene formato PNG o JPEG.");
        var key = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() + (png ? ".png" : ".jpg");
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, key);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temporary, bytes); File.Move(temporary, target, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return key;
    }
    public string? Resolve(string? key)
    {
        if (key is null || !Regex.IsMatch(key, @"\A[a-f0-9]{64}\.(png|jpg)\z")) return null;
        var path = Path.Combine(directory, key);
        return File.Exists(path) ? Path.GetFullPath(path) : null;
    }
}
