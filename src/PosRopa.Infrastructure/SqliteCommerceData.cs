using System.Globalization;
using System.Text.Json;
using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public sealed partial class SqlitePosStore
{
    private sealed partial class SqlitePosData
    {
        public T? GetState<T>(string kind, Guid id) where T : class
        {
            using var command = Command("SELECT Payload FROM CommerceState WHERE Kind=$kind AND Id=$id", ("$kind", kind), ("$id", id.ToString()));
            return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<T>(json) : null;
        }
        public IReadOnlyList<T> ListState<T>(string kind) where T : class
        {
            using var command = Command("SELECT Payload FROM CommerceState WHERE Kind=$kind ORDER BY Id", ("$kind", kind));
            using var reader = command.ExecuteReader();
            var rows = new List<T>();
            while (reader.Read()) rows.Add(JsonSerializer.Deserialize<T>(reader.GetString(0)) ?? throw new InvalidDataException("Documento vacío."));
            return rows;
        }
        public void SaveState<T>(string kind, Guid id, T value, bool insertOnly = false) where T : class => Write(
            insertOnly ? "INSERT INTO CommerceState(Kind,Id,Payload) VALUES($kind,$id,$payload)" :
            "INSERT INTO CommerceState(Kind,Id,Payload) VALUES($kind,$id,$payload) ON CONFLICT(Kind,Id) DO UPDATE SET Payload=excluded.Payload",
            ("$kind", kind), ("$id", id.ToString()), ("$payload", JsonSerializer.Serialize(value)));
        public OperationResult? GetOperation(Guid id)
        {
            using var command = Command("SELECT UserId,Kind,Fingerprint,ResultJson,OccurredUtc FROM OperationResults WHERE Id=$id", ("$id", id.ToString()));
            using var reader = command.ExecuteReader();
            return reader.Read() ? new(id, Guid.Parse(reader.GetString(0)), reader.GetString(1), reader.GetString(2), reader.GetString(3), DateTimeOffset.Parse(reader.GetString(4), CultureInfo.InvariantCulture)) : null;
        }
        public void AddOperation(OperationResult value) => Write("INSERT INTO OperationResults VALUES($id,$user,$kind,$hash,$result,$utc)",
            ("$id", value.Id.ToString()), ("$user", value.UserId.ToString()), ("$kind", value.Kind),
            ("$hash", value.Fingerprint), ("$result", value.ResultJson), ("$utc", value.OccurredUtc.ToString("O")));
        public long NextNumber(string kind, Guid scopeId)
        {
            Write("INSERT INTO Sequences(Kind,ScopeId,NextValue) VALUES($kind,$scope,1) ON CONFLICT DO NOTHING", ("$kind", kind), ("$scope", scopeId.ToString()));
            using var command = Command("SELECT NextValue FROM Sequences WHERE Kind=$kind AND ScopeId=$scope", ("$kind", kind), ("$scope", scopeId.ToString()));
            var number = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
            Write("UPDATE Sequences SET NextValue=NextValue+1 WHERE Kind=$kind AND ScopeId=$scope", ("$kind", kind), ("$scope", scopeId.ToString()));
            return number;
        }
    }
}
