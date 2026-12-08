using PosRopa.Domain;

namespace PosRopa.Infrastructure;

public sealed partial class SqlitePosStore
{
    private sealed partial class SqlitePosData
    {
        public Guid? GetOperationBranch(Guid operationId)
        {
            using var command = Command("SELECT BranchId FROM Audit WHERE OperationId=$id AND BranchId IS NOT NULL ORDER BY OccurredUtc,Id LIMIT 1", ("$id", operationId.ToString()));
            return command.ExecuteScalar() is string branch ? Guid.Parse(branch) : null;
        }
        public bool CanUseTerminal(Guid userId)
        {
            // La terminal local original conserva sus operadores; terminales adicionales requieren asignación.
            using var command = Command("""
                SELECT EXISTS(SELECT 1 FROM Users WHERE Id=$user AND Role='Administrator') OR
                EXISTS(SELECT 1 FROM AppState WHERE TerminalId=$terminal) OR
                EXISTS(SELECT 1 FROM AllowedTerminalUsers WHERE TerminalId=$terminal AND UserId=$user)
                """, ("$user", userId.ToString()), ("$terminal", GetProfile()?.TerminalId.ToString()));
            return Convert.ToInt64(command.ExecuteScalar()) == 1;
        }
        public IReadOnlyList<TerminalRegistration> ListTerminals()
        {
            using var command = Command("SELECT t.Id,r.BranchId,t.RegisterId,t.Name FROM Terminals t JOIN Registers r ON r.Id=t.RegisterId ORDER BY t.Name");
            using var reader = command.ExecuteReader(); var rows = new List<TerminalRegistration>();
            while (reader.Read()) rows.Add(new(Guid.Parse(reader.GetString(0)), Guid.Parse(reader.GetString(1)), Guid.Parse(reader.GetString(2)), reader.GetString(3)));
            return rows;
        }
        public void InsertTerminal(TerminalRegistration terminal, string branchName, string registerName, IReadOnlyList<Guid> users)
        {
            var profile = GetProfile()!;
            Write("INSERT INTO Branches(Id,BusinessId,Name) VALUES($id,$business,$name) ON CONFLICT(Id) DO NOTHING", ("$id", terminal.BranchId.ToString()), ("$business", profile.BusinessId.ToString()), ("$name", branchName));
            foreach (var kind in new[] { "Mostrador", "Bodega" })
                Write("INSERT INTO Locations(Id,BranchId,Name,Kind) VALUES($id,$branch,$name,$name) ON CONFLICT(BranchId,Name) DO NOTHING", ("$id", Guid.NewGuid().ToString()), ("$branch", terminal.BranchId.ToString()), ("$name", kind));
            Write("INSERT INTO Registers(Id,BranchId,Name) VALUES($id,$branch,$name)", ("$id", terminal.RegisterId.ToString()), ("$branch", terminal.BranchId.ToString()), ("$name", registerName));
            Write("INSERT INTO Terminals(Id,RegisterId,Name) VALUES($id,$register,$name)", ("$id", terminal.Id.ToString()), ("$register", terminal.RegisterId.ToString()), ("$name", terminal.Name));
            foreach (var user in users) Write("INSERT INTO AllowedTerminalUsers VALUES($terminal,$user)", ("$terminal", terminal.Id.ToString()), ("$user", user.ToString()));
        }
    }
}
