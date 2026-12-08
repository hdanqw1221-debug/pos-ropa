namespace PosRopa.Domain;

public sealed record TerminalRegistration(Guid Id, Guid BranchId, Guid RegisterId, string Name);
public sealed record OperationStatus(Guid OperationId, string Kind, string ResultJson, DateTimeOffset OccurredUtc);
