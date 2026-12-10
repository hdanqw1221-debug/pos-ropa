using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using PosRopa.Application;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

/// <summary>Proveedor ficticio con autorización/reversión idempotentes y pérdida de respuesta después de confirmar.</summary>
/// <remarks>Con journalPath conserva el estado externo simulado al reiniciar. Su base está separada de la venta local.</remarks>
public sealed class SimulatedIntegratedPaymentProvider(string? journalPath = null) : IIntegratedPaymentProvider
{
    private const string Scope = "payments-simulator";
    private readonly SimulatedProviderJournal _journal = new(journalPath);
    private readonly object _gate = new();
    public string Name => "simulado-pagos";
    public bool IsSimulation => true;
    public bool LoseNextAuthorizationResponse { get; set; }
    public bool RejectNextAuthorization { get; set; }
    public bool LoseNextReversalResponse { get; set; }
    public int AuthorizationCount => _journal.All(Scope).Count(entry => entry.Kind == "authorization" && entry.Result.State == ExternalState.Approved);
    public int ReversalCount => _journal.All(Scope).Count(entry => entry.Kind == "reversal" && entry.Result.State == ExternalState.Compensated);

    public ProviderResult Authorize(IntegratedAuthorization request)
    {
        if (request.OperationId == Guid.Empty || request.AmountMinor <= 0 || request.Currency.Length != 3 || request.CurrencyScale is < 0 or > 4)
            throw new PosException("simulated_request", "Petición de autorización simulada inválida.");
        lock (_gate)
        {
            var result = _journal.GetOrAdd(Scope, request.OperationId, "authorization", request, _ =>
            {
                var reject = RejectNextAuthorization; RejectNextAuthorization = false;
                return reject ? new(ExternalState.Rejected, "", "simulated_decline") :
                    new(ExternalState.Approved, $"SIM-PAY-{SafeReferenceId(request.OperationId)}", "simulated_only");
            });
            if (LoseNextAuthorizationResponse)
            {
                LoseNextAuthorizationResponse = false;
                throw new IOException("Respuesta simulada perdida después de persistir la autorización.");
            }
            return result;
        }
    }

    public ProviderResult Query(Guid operationId) => _journal.All(Scope).SingleOrDefault(entry => entry.Id == operationId)?.Result ??
        new(ExternalState.Pending, "", "not_found");

    public ProviderResult Reverse(IntegratedReversal request)
    {
        lock (_gate)
        {
            var result = _journal.GetOrAdd(Scope, request.OperationId, "reversal", request, entries =>
            {
                var authorization = entries.SingleOrDefault(entry => entry.Id == request.AuthorizationOperationId && entry.Kind == "authorization");
                if (authorization is null || authorization.Result.State != ExternalState.Approved)
                    throw new PosException("simulated_authorization", "No existe una autorización aprobada para revertir.");
                var original = JsonSerializer.Deserialize<IntegratedAuthorization>(authorization.RequestJson)!;
                if (request.OperationId == Guid.Empty || request.AmountMinor != original.AmountMinor || request.Currency != original.Currency)
                    throw new PosException("simulated_reversal", "La reversión debe coincidir con el importe y moneda autorizados.");
                if (entries.Any(entry => entry.Kind == "reversal" && JsonSerializer.Deserialize<IntegratedReversal>(entry.RequestJson)!.AuthorizationOperationId == request.AuthorizationOperationId))
                    throw new PosException("simulated_reversal_exists", "La autorización ya tiene una reversión con otra clave.");
                return new(ExternalState.Compensated, $"SIM-REV-{SafeReferenceId(request.OperationId)}", "simulated_only");
            });
            if (LoseNextReversalResponse)
            {
                LoseNextReversalResponse = false;
                throw new IOException("Respuesta simulada perdida después de persistir la reversión.");
            }
            return result;
        }
    }

    // Los guiones de un GUID pueden unir bloques de dígitos y parecer un PAN válido.
    // Un separador alfabético mantiene cada bloque en un máximo de doce dígitos.
    private static string SafeReferenceId(Guid operationId) => operationId.ToString("D").Replace('-', 'X');
}

/// <summary>Emisor fiscal de demostración, sin validez tributaria. Rechazo y pérdida de respuesta son inyectables.</summary>
public sealed class SimulatedFiscalProvider(string? journalPath = null) : IFiscalProvider
{
    private const string Scope = "fiscal-simulator";
    private readonly SimulatedProviderJournal _journal = new(journalPath);
    private readonly object _gate = new();
    public string Name => "simulado";
    public bool IsSimulation => true;
    public bool RejectNextSubmission { get; set; }
    public bool LoseNextSubmissionResponse { get; set; }
    public int SubmissionCount => _journal.All(Scope).Count;
    public ProviderResult Submit(FiscalProviderRequest request)
    {
        if (request.OperationId == Guid.Empty || request.SaleId == Guid.Empty || request.TotalMinor != request.NetMinor + request.TaxMinor ||
            request.Lines.Sum(line => line.TotalMinor) != request.TotalMinor)
            throw new PosException("simulated_fiscal", "El documento fiscal simulado no cuadra.");
        lock (_gate)
        {
            var result = _journal.GetOrAdd(Scope, request.OperationId, "submission", request, _ =>
            {
                var reject = RejectNextSubmission; RejectNextSubmission = false;
                return reject ? new(ExternalState.Rejected, "", "simulated_billing_required") :
                    new(ExternalState.Approved, $"SIM-FISC-{request.OperationId:D}", "simulated_only");
            });
            if (LoseNextSubmissionResponse)
            {
                LoseNextSubmissionResponse = false;
                throw new IOException("Respuesta fiscal simulada perdida después de registrar el resultado.");
            }
            return result;
        }
    }
    public ProviderResult Query(Guid operationId) => _journal.All(Scope).SingleOrDefault(entry => entry.Id == operationId)?.Result ??
        new(ExternalState.Pending, "", "not_found");
}

internal sealed record SimulatedJournalEntry(Guid Id, string Kind, string Fingerprint, string RequestJson, ProviderResult Result);

/// <summary>Libro externo ficticio. La restricción de clave y el escritor SQLite serializan varios adaptadores de prueba.</summary>
internal sealed class SimulatedProviderJournal
{
    private readonly string? _path;
    private readonly object _gate = new();
    private readonly Dictionary<(string Scope, Guid Id), SimulatedJournalEntry> _memory = [];
    public SimulatedProviderJournal(string? path)
    {
        if (path is null) return;
        _path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS SimulatedProviderJournal(
                Scope TEXT NOT NULL,Id TEXT NOT NULL,Kind TEXT NOT NULL,Fingerprint TEXT NOT NULL,
                RequestJson TEXT NOT NULL,ResultJson TEXT NOT NULL,PRIMARY KEY(Scope,Id));
            """;
        command.ExecuteNonQuery();
    }

    public ProviderResult GetOrAdd(string scope, Guid id, string kind, object request,
        Func<IReadOnlyList<SimulatedJournalEntry>, ProviderResult> factory)
    {
        var json = JsonSerializer.Serialize(request);
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        lock (_gate)
        {
            if (_path is null)
            {
                if (_memory.TryGetValue((scope, id), out var previous)) return Existing(previous, kind, fingerprint);
                var result = factory(_memory.Where(pair => pair.Key.Scope == scope).Select(pair => pair.Value).ToArray());
                _memory.Add((scope, id), new(id, kind, fingerprint, json, result)); return result;
            }
            using var connection = Open(); using var transaction = connection.BeginTransaction(deferred: false);
            var entries = Read(connection, transaction, scope);
            var existing = entries.SingleOrDefault(entry => entry.Id == id);
            if (existing is not null) { transaction.Commit(); return Existing(existing, kind, fingerprint); }
            var next = factory(entries);
            using var command = connection.CreateCommand(); command.Transaction = transaction;
            command.CommandText = "INSERT INTO SimulatedProviderJournal VALUES($scope,$id,$kind,$fingerprint,$request,$result)";
            command.Parameters.AddWithValue("$scope", scope); command.Parameters.AddWithValue("$id", id.ToString());
            command.Parameters.AddWithValue("$kind", kind); command.Parameters.AddWithValue("$fingerprint", fingerprint);
            command.Parameters.AddWithValue("$request", json); command.Parameters.AddWithValue("$result", JsonSerializer.Serialize(next));
            command.ExecuteNonQuery(); transaction.Commit(); return next;
        }
    }
    public IReadOnlyList<SimulatedJournalEntry> All(string scope)
    {
        lock (_gate)
        {
            if (_path is null) return _memory.Where(pair => pair.Key.Scope == scope).Select(pair => pair.Value).ToArray();
            using var connection = Open(); return Read(connection, null, scope);
        }
    }
    private static ProviderResult Existing(SimulatedJournalEntry entry, string kind, string fingerprint) =>
        entry.Kind == kind && entry.Fingerprint == fingerprint ? entry.Result :
            throw new PosException("provider_idempotency", "La clave externa ya pertenece a otra petición.");
    private static IReadOnlyList<SimulatedJournalEntry> Read(SqliteConnection connection, SqliteTransaction? transaction, string scope)
    {
        using var command = connection.CreateCommand(); command.Transaction = transaction;
        command.CommandText = "SELECT Id,Kind,Fingerprint,RequestJson,ResultJson FROM SimulatedProviderJournal WHERE Scope=$scope";
        command.Parameters.AddWithValue("$scope", scope); using var reader = command.ExecuteReader();
        var entries = new List<SimulatedJournalEntry>();
        while (reader.Read()) entries.Add(new(Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3), JsonSerializer.Deserialize<ProviderResult>(reader.GetString(4))!));
        return entries;
    }
    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false, DefaultTimeout = 5 }.ToString());
        connection.Open(); return connection;
    }
}
