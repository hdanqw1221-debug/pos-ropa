using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

/// <summary>Metadatos mínimos de una escritura remota pendiente; no contiene contenido de venta ni credenciales.</summary>
public sealed record PendingRemoteOperation(string Server, Guid UserId, Guid TerminalId, Guid OperationId,
    string Path, string Fingerprint, DateTimeOffset StartedUtc);

/// <summary>Diario atómico compartido por procesos de una misma cuenta de Windows.</summary>
/// <remarks>Un mutex por ruta protege leer-modificar-reemplazar. El archivo temporal se vacía a disco antes de renombrarlo.
/// El diario conserva operaciones de otros usuarios y servidores; quien lo consume debe filtrar las tres claves de ámbito.</remarks>
public sealed class RemoteOperationJournal
{
    private readonly string _path;
    private readonly string _mutexName;
    public RemoteOperationJournal(string path)
    {
        _path = Path.GetFullPath(path);
        _mutexName = "PosRopa.RemoteJournal." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant())));
    }
    public IReadOnlyList<PendingRemoteOperation> Read() => Locked(() => Load().ToArray());
    public bool BeforeSend(PendingRemoteOperation operation) => Locked(() =>
    {
        var values = Load(); var prior = values.SingleOrDefault(value => Same(value, operation));
        if (prior is not null)
        {
            if (prior.Fingerprint != operation.Fingerprint || prior.Path != operation.Path)
                throw new PosException("operation_conflict", "La operación pendiente tiene otro contenido. Resuélvela antes de cambiar su identificador.");
            return true;
        }
        if (values.Count >= 10000) throw new PosException("pending_limit", "El diario de operaciones pendientes está lleno. Consulta sus resultados antes de continuar.");
        values.Add(operation); Save(values); return false;
    });
    public void Complete(PendingRemoteOperation operation) => Locked(() =>
    {
        var values = Load(); if (values.RemoveAll(value => Same(value, operation)) > 0) Save(values); return true;
    });
    private static bool Same(PendingRemoteOperation left, PendingRemoteOperation right) => left.Server == right.Server && left.UserId == right.UserId && left.TerminalId == right.TerminalId && left.OperationId == right.OperationId;
    private List<PendingRemoteOperation> Load()
    {
        if (!File.Exists(_path)) return [];
        try { return JsonSerializer.Deserialize<List<PendingRemoteOperation>>(File.ReadAllText(_path)) ?? throw new JsonException(); }
        catch (JsonException) { throw new PosException("pending_journal", "El diario de operaciones no se puede leer. Conserva el archivo y consulta al administrador antes de cobrar."); }
    }
    private T Locked<T>(Func<T> operation)
    {
        using var mutex = new Mutex(false, _mutexName); var acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(5)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired) throw new PosException("pending_busy", "Otra terminal está actualizando el diario. Vuelve a intentarlo.");
            return operation();
        }
        finally { if (acquired) mutex.ReleaseMutex(); }
    }
    private void Save(IReadOnlyList<PendingRemoteOperation> operations)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { JsonSerializer.Serialize(stream, operations); stream.Flush(flushToDisk: true); }
            File.Move(temporary, _path, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
