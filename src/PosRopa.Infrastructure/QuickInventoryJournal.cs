using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public sealed record PendingQuickInventory(QuickProductRequest? Product, StockAdjustmentRequest? Stock);

/// <summary>Solicitud local completa conservada antes de escribir; una respuesta perdida se recupera con el mismo ID.</summary>
public sealed class QuickInventoryJournal(string path)
{
    private readonly string _path = Path.GetFullPath(path);
    private readonly string _mutexName = "PosRopa.QuickInventory." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
    public PendingQuickInventory? Read() => Locked(Load);
    private PendingQuickInventory? Load()
    {
        if (!File.Exists(_path)) return null;
        try
        {
            if (new FileInfo(_path).Length > 65536) throw new JsonException();
            var pending = JsonSerializer.Deserialize<PendingQuickInventory>(File.ReadAllText(_path)) ?? throw new JsonException();
            if ((pending.Product is null) == (pending.Stock is null)) throw new JsonException();
            return pending;
        }
        catch (JsonException) { throw new PosException("quick_journal", "No se puede leer la entrada pendiente. Conserva el archivo y revisa su resultado antes de registrar otra."); }
    }
    public void Begin(PendingQuickInventory pending) => Locked(() =>
    {
        var existing = Load();
        if (existing is not null) { Same(existing, pending); return true; }
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { JsonSerializer.Serialize(stream, pending); stream.Flush(true); }
            try { File.Move(temp, _path, overwrite: false); }
            catch (IOException) when (File.Exists(_path)) { Same(Load()!, pending); }
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
        return true;
    });
    public void Complete(PendingQuickInventory pending) => Locked(() =>
    {
        var existing = Load(); if (existing is null) return true;
        Same(existing, pending); File.Delete(_path);
        return true;
    });
    private T Locked<T>(Func<T> action)
    {
        using var mutex = new Mutex(false, _mutexName); var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); } catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new PosException("quick_pending", "Otra instancia está guardando una entrada. Vuelve a intentarlo.");
            return action();
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
    private static void Same(PendingQuickInventory left, PendingQuickInventory right)
    {
        if (left != right) throw new PosException("quick_pending", "Hay otra entrada pendiente de este usuario. Vuelve a abrir el formulario y resuélvela primero.");
    }
}
