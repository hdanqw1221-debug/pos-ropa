using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using PosRopa.Application;
using PosRopa.Desktop;
using PosRopa.Infrastructure;

namespace PosRopa.AdvancedUiSmoke;

internal static class ProductionUiSmoke
{
    public static async Task Run(string output, Action<string, bool> check, Action<Window, string> capture)
    {
        var directory = Path.Combine(output, "produccion-" + Guid.NewGuid().ToString("N"));
        var service = new PosService(new SqlitePosStore(Path.Combine(directory, "data", "posropa.db")), new Pbkdf2PasswordHasher());
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        await Task.Run(() =>
        {
            service.Initialize(); service.Setup(new("Comercio ficticio de preparación", "Principal", "Caja 01", "Terminal 01", "CO", "COP", 2, "America/Bogota", true, 120, "admin", "Administrador", password));
            service.Login("admin", password);
        });
        async Task<bool> Execute(Action action, Action? success, string? message) { await Task.Run(action); success?.Invoke(); return true; }
        var control = new ProductionReadinessControl(service, Execute);
        var window = new Window { Content = control, Width = 1280, Height = 1000 };
        var run = typeof(ProductionReadinessControl).GetMethod("RunSmokeAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        foreach (var result in await (Task<IReadOnlyList<string>>)run.Invoke(control, [Path.Combine(directory, "backups")])!) check(result, true);
        capture(window, "production-preparation.png"); window.Close();
    }
}
