using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using PosRopa.Application;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Corpus reproducible en una base nueva; nunca utiliza el directorio de datos del operador.</summary>
internal static class PerformanceProbe
{
    internal static void Run(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var isolated = Path.Combine(outputDirectory, "corpus-" + Guid.NewGuid().ToString("N"));
        var service = new PosService(new SqlitePosStore(Path.Combine(isolated, "data", "posropa.db")), new Pbkdf2PasswordHasher());
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)); service.Initialize();
        service.Setup(new("Rendimiento", "Prueba", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 120, "benchmark", "Prueba aislada", password)); service.Login("benchmark", password);
        var sizes = Enumerable.Range(1, 10).Select(value => $"T{value:00}").ToArray();
        var colors = Enumerable.Range(1, 10).Select(value => $"C{value:00}").ToArray();
        var seed = Stopwatch.StartNew();
        for (var model = 1; model <= 100; model++) service.CreateMatrix(new(new($"BENCH{model:000}", $"Modelo {model:000}", "Rendimiento"), sizes, colors, 100m, 20m));
        seed.Stop(); var count = service.SearchCatalog().Count;
        var lookups = new List<double>(); var searches = new List<double>();
        for (var sample = 0; sample < 20; sample++)
        {
            var watch = Stopwatch.StartNew();
            if (service.ResolveBarcode($"BENCH{1 + sample * 5:000}-T01-C01") is null) throw new InvalidOperationException("Código del corpus no resuelto.");
            watch.Stop(); lookups.Add(watch.Elapsed.TotalMilliseconds); watch.Restart();
            _ = service.SearchCatalog($"Modelo {1 + sample * 5:000}"); watch.Stop(); searches.Add(watch.Elapsed.TotalMilliseconds);
        }
        var report = new { Status = count == 10000 ? "passed" : "failed", Variants = count, Models = 100, Samples = 20, SeedMilliseconds = seed.Elapsed.TotalMilliseconds,
            Barcode = Metrics(lookups), Search = Metrics(searches), OS = RuntimeInformation.OSDescription, Runtime = RuntimeInformation.FrameworkDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(), Processors = Environment.ProcessorCount,
            AvailableMemoryBytes = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, Database = service.DatabasePath, MeasuredUtc = DateTimeOffset.UtcNow,
            Scope = "SQLite local; lectura de catálogo completa por consulta; no mide red ni hardware" };
        File.WriteAllText(Path.Combine(outputDirectory, "rendimiento.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        if (count != 10000) throw new InvalidOperationException("Corpus incompleto.");
    }
    private static object Metrics(List<double> samples)
    { var sorted = samples.Order().ToArray(); return new { MinMs = sorted[0], MedianMs = sorted[sorted.Length / 2], P95Ms = sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1], MaxMs = sorted[^1] }; }
}
