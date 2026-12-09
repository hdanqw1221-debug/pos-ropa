using PosRopa.Domain;

namespace PosRopa.Application;

public sealed record ReportChoice(Guid Id, string Name);
public sealed record ReportingOptions(IReadOnlyList<ReportChoice> Products, IReadOnlyList<ReportChoice> Variants,
    IReadOnlyList<ReportChoice> Cashiers, IReadOnlyList<ReportChoice> Locations, IReadOnlyList<ReportChoice> Suppliers,
    IReadOnlyList<string> Categories, IReadOnlyList<string> Sizes, IReadOnlyList<string> Colors);
public sealed record ReportDocumentPayment(TenderKind Kind, long AmountMinor, long ReceivedMinor, long ChangeMinor, string Reference);
public sealed record ReportDocumentDetail(Guid Id, string Kind, string Number, DateOnly BusinessDate,
    string Currency, int Scale, Guid? OriginalSaleId, IReadOnlyList<ReportLine> Lines, IReadOnlyList<ReportDocumentPayment> Payments);
public sealed record ShiftReportRow(Guid Id, Guid UserId, string Cashier, Guid RegisterId, DateOnly BusinessDate,
    DateTimeOffset ClosedUtc, long OpeningMinor, long ExpectedMinor, long CountedMinor, long DifferenceMinor, string Reason);
public sealed record ReportExportAuthorization(bool IncludesCosts);
public enum ReportGrouping { Day, Cashier, Product, Category, Size, Color, Variant }
public sealed record GroupedReportRow(string Group, long Quantity, long GrossNetMinor, long DiscountsMinor,
    long NetMinor, long TaxMinor, long TotalMinor, decimal? CostMinor, decimal? GrossProfitMinor);

/// <summary>Agrupa exclusivamente las líneas autorizadas; conserva la misma base histórica del informe.</summary>
public static class ReportGroups
{
    public static IReadOnlyList<GroupedReportRow> Create(OperationsReport report, ReportGrouping grouping) =>
        report.Lines.GroupBy(line => grouping switch
        {
            ReportGrouping.Day => line.BusinessDate.ToString("yyyy-MM-dd"),
            ReportGrouping.Cashier => line.CashierId + " · " + line.Cashier,
            ReportGrouping.Product => line.ProductId + " · " + line.Product,
            ReportGrouping.Category => line.Category,
            ReportGrouping.Size => line.Size,
            ReportGrouping.Color => line.Color,
            _ => line.Sku
        }).OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase).Select(group =>
        {
            decimal? cost = report.CostMinor is null ? null : group.Sum(line => line.CostMinor ?? 0m);
            var net = group.Sum(line => line.NetMinor);
            return new GroupedReportRow(group.Key, group.Sum(line => (long)line.Quantity), group.Sum(line => line.GrossNetMinor),
                group.Sum(line => line.DiscountMinor), net, group.Sum(line => line.TaxMinor), group.Sum(line => line.TotalMinor), cost,
                cost is decimal amount ? net - amount : null);
        }).ToArray();
}
