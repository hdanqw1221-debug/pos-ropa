namespace PosRopa.Infrastructure;

/// <summary>Errores técnicos correlacionados sin mensajes, parámetros SQL, contraseñas ni secretos.</summary>
public sealed class DiagnosticLog(string directory)
{
    private readonly object _gate = new();
    public Guid Write(Exception exception)
    {
        var operation = Guid.NewGuid();
        try
        {
            lock (_gate)
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, $"errores-{DateTime.UtcNow:yyyyMMdd}.log");
                var line = $"{DateTimeOffset.UtcNow:O} operación={operation} tipo={exception.GetType().FullName}{Environment.NewLine}{exception.StackTrace}{Environment.NewLine}";
                File.AppendAllText(path, line);
            }
        }
        catch (IOException) { /* El fallo del registro no oculta el identificador del incidente. */ }
        catch (UnauthorizedAccessException) { }
        return operation;
    }
}
