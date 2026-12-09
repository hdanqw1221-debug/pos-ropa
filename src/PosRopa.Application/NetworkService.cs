using System.Text.Json.Nodes;
using PosRopa.Domain;

namespace PosRopa.Application;

public partial interface IPosData
{
    bool CanUseTerminal(Guid userId);
    Guid? GetOperationBranch(Guid operationId);
    IReadOnlyList<TerminalRegistration> ListTerminals();
    void InsertTerminal(TerminalRegistration terminal, string branchName, string registerName, IReadOnlyList<Guid> users);
}
public sealed partial class PosService
{
    public void EnsureTerminalAccess()
    {
        lock (_gate) store.Read(data => { Require(data); return true; });
    }
    public IReadOnlyList<TerminalRegistration> ListTerminals()
    {
        lock (_gate) return store.Read(data => { Require(data, Permissions.SettingsManage); return data.ListTerminals(); });
    }
    public TerminalRegistration RegisterTerminal(Guid operationId, Guid branchId, string branchName,
        string registerName, string terminalName, IReadOnlyList<Guid> allowedUsers) => Mutate(Permissions.SettingsManage,
            "terminal.registrada", operationId, new { operationId, branchId, branchName, registerName, terminalName, allowedUsers }, (data, actor) =>
    {
        if (branchId == Guid.Empty) branchId = Guid.NewGuid();
        branchName = Required(branchName, "sucursal", 80); registerName = Required(registerName, "caja", 80); terminalName = Required(terminalName, "terminal", 80);
        if (allowedUsers is null || allowedUsers.Count > 1000 || allowedUsers.Any(id => data.GetUser(id) is not { Active: true })) throw new PosException("users", "Selecciona usuarios activos para esta terminal.");
        var value = new TerminalRegistration(Guid.NewGuid(), branchId, Guid.NewGuid(), terminalName);
        data.InsertTerminal(value, branchName, registerName, allowedUsers.Distinct().ToArray()); return value;
    });
    public OperationStatus? GetOperationStatus(Guid operationId)
    {
        lock (_gate) return store.Read(data =>
        {
            var actor = Require(data); var result = data.GetOperation(operationId);
            if (result is null && data.GetInventoryOperation(operationId) is { } inventory)
                result = new(operationId, inventory.UserId, inventory.Kind, inventory.PayloadHash, inventory.ResultJson, DateTimeOffset.MinValue);
            if (result is null) return null;
            if (result.UserId != actor.Id) throw new PosException("forbidden", "La operación pertenece a otro usuario.");
            if (data.GetOperationBranch(operationId) != data.GetProfile()!.BranchId)
                throw new PosException("forbidden", "La operación pertenece a otra sucursal o no tiene contexto verificable.");
            var json = JsonNode.Parse(result.ResultJson)!;
            if (!data.HasPermission(actor.Role, Permissions.CostsRead)) Redact(json);
            return new OperationStatus(operationId, result.Kind, json.ToJsonString(), result.OccurredUtc);
        });
    }
    private static void Redact(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(pair => pair.Key).ToArray())
                if (key.Contains("Cost", StringComparison.OrdinalIgnoreCase)) obj[key] = 0;
                else if (obj[key] is JsonNode child) Redact(child);
        }
        else if (node is JsonArray array) foreach (var child in array.OfType<JsonNode>()) Redact(child);
    }
}
