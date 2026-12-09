using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using PosRopa.Application;
using PosRopa.Desktop;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.AdvancedUiSmoke;

/// <summary>Recorre el formulario real con instalaciones ficticias distintas y recuperación sin sobrescritura.</summary>
internal static class DatabaseImportUiSmoke
{
    public static async Task Run(string output, Action<string, bool> check, Action<Window, string> capture)
    {
        var root = Path.Combine(output, "importacion-" + Guid.NewGuid().ToString("N"));
        var sourceRoot = Path.Combine(root, "origen"); var targetRoot = Path.Combine(root, "tienda-abierta");
        var sourcePassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var targetPassword = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        var source = Create(sourceRoot, "Tienda de origen", "original", sourcePassword);
        source.CreateUser(new("cajero", "Cajero ficticio", UserRole.Cashier, sourcePassword));
        var customer = source.SaveCustomer(Guid.NewGuid(), new(Guid.NewGuid(), "Cliente ficticio", "", "", "", "", "", true, DateTimeOffset.UtcNow));
        var variant = source.CreateMatrix(new(new("IMPORT", "Prenda ficticia de recuperación", "Ensayo"), ["M"], ["Negro"], 100m, 20m))[0];
        var location = source.GetInventoryLocations()[0].Id;
        source.AdjustStock(new(Guid.NewGuid(), variant.VariantId, location, InventoryCondition.Salable, 3, 0, "Existencia ficticia", 20m));
        source.OpenShift(Guid.NewGuid(), 0);
        var sale = source.ConfirmSale(new(Guid.NewGuid(), location, [new(variant.VariantId, 1)], [new(TenderKind.Cash, 10000, 10000)], CustomerId: customer.Id));
        var archive = Path.Combine(root, "copia-origen.zip"); new DatabaseBackup().Create(source.DatabasePath, Path.Combine(sourceRoot, "images"), archive);
        var originalHash = Hash(archive);
        var target = Create(targetRoot, "Tienda abierta de ensayo", "destino", targetPassword);
        string? lastError = null;
        async Task<bool> Execute(Action action, Action? success, string? message)
        {
            try { await Task.Run(action); success?.Invoke(); lastError = null; return true; }
            catch (PosException exception) { lastError = exception.Code; return false; }
        }
        var startup = new DataDirectoryPreferences(Path.Combine(root, "preferencia-inicio-ensayo.json"));
        using var control = new DatabaseImportControl(target, Execute, launch: _ => throw new InvalidOperationException("El ensayo no abre otra aplicación."), startup: startup);
        var window = new Window { Width = 1280, Height = 1000, Content = control };
        control.Refresh();
        Field<TextBox>(control, "_source").Text = archive;
        check("Importación: vista previa valida el respaldo desde el formulario", await InvokeBool(control, "InspectAsync"));
        var preview = Field<DatabaseImportPreview>(control, "_preview");
        check("Importación: resumen conserva dos usuarios, una venta, un cliente y una variante", preview.Summary["Users"] == 2 && preview.Summary["Sales"] == 1 && preview.Summary["Customers"] == 1 && preview.Summary["Variants"] == 1);
        check("Importación: tabla presenta el contenido comercial sin datos personales", Field<DataGrid>(control, "_rows").Items.Count == 9);
        capture(window, "database-import-preview.png");
        var restoredRoot = Path.Combine(root, "copia recuperada con espacios");
        Field<TextBox>(control, "_destination").Text = restoredRoot;
        Field<TextBox>(control, "_username").Text = "original";
        Field<PasswordBox>(control, "_password").Password = "Credencial-incorrecta-ficticia";
        check("Importación: una contraseña incorrecta no publica ningún destino", !await InvokeBool(control, "ImportAsync", false) && !Directory.Exists(restoredRoot));
        check("Importación: el formulario borra la contraseña después del intento", Field<PasswordBox>(control, "_password").Password.Length == 0);
        Field<PasswordBox>(control, "_password").Password = sourcePassword;
        check("Importación: administrador del origen recupera una carpeta nueva", await InvokeBool(control, "ImportAsync", false));
        var imported = Field<DatabaseImportResult>(control, "_imported");
        check("Importación: conserva la tienda abierta y guarda antes una copia de seguridad", target.DatabasePath == Path.Combine(targetRoot, "data", "posropa.db") && Directory.EnumerateFiles(Path.Combine(targetRoot, "safety-backups"), "*.zip").Count() == 2);
        var restored = new PosService(new SqlitePosStore(imported.DatabasePath, pooling: false), new Pbkdf2PasswordHasher());
        restored.Login("original", sourcePassword);
        check("Importación: la copia mantiene los usuarios y el ticket original", restored.ListUsers().Count == 2 && restored.ListSales().Single().Id == sale.Id);
        check("Importación: la recuperación no altera el archivo ZIP de origen", Hash(archive) == originalHash);
        check("Importación: abrir la copia requiere una acción posterior explícita", Field<Button>(control, "_open").IsEnabled && !Field<Button>(control, "_import").IsEnabled);
        check("Importación: importar no cambia por sí solo la preferencia de inicio", startup.Load() is null);
        check("Importación: la preferencia explícita persiste la carpeta recuperada para próximos inicios", await InvokeBool(control, "SaveStartupAsync", false) && startup.Load() == imported.Directory);
        ((ScrollViewer)control.Content).ScrollToBottom();
        capture(window, "database-import-completed.png");
        Field<TextBox>(control, "_source").Text = source.DatabasePath;
        check("Importación: también examina una base SQLite del mismo POS", await InvokeBool(control, "InspectAsync") && Field<DatabaseImportPreview>(control, "_preview").SourceKind == DatabaseImportSourceKind.SqliteDatabase);
        Field<TextBox>(control, "_source").Text = target.DatabasePath;
        check("Importación: pide respaldo previo al elegir la base que está abierta", !await InvokeBool(control, "InspectAsync") && lastError == "import_active_source");
        Field<TextBox>(control, "_source").Text = archive;
        await InvokeBool(control, "InspectAsync");
        Field<PasswordBox>(control, "_password").Password = sourcePassword;
        target.LockSession("Ensayo de seguridad de importación"); control.Refresh();
        check("Importación: bloquear la sesión borra credenciales y vista previa", Field<PasswordBox>(control, "_password").Password.Length == 0 && !Field<Button>(control, "_import").IsEnabled);
        window.Close();

        var unconfigured = new PosService(new SqlitePosStore(Path.Combine(root, "primera-ejecucion", "data", "posropa.db"), pooling: false), new Pbkdf2PasswordHasher());
        unconfigured.Initialize();
        using var first = new DatabaseImportControl(unconfigured, Execute, startup: startup);
        var firstWindow = new Window { Width = 1280, Height = 1000, Content = first };
        first.Refresh(); Field<TextBox>(first, "_source").Text = archive;
        check("Importación inicial: permite examinar el origen antes de crear otra tienda", await InvokeBool(first, "InspectAsync") && !unconfigured.IsConfigured);
        Field<TextBox>(first, "_destination").Text = Path.Combine(root, "recuperado-en-primer-inicio");
        Field<TextBox>(first, "_username").Text = "cajero"; Field<PasswordBox>(first, "_password").Password = sourcePassword;
        check("Importación inicial: un cajero del origen no puede autorizar la recuperación", !await InvokeBool(first, "ImportAsync", false) && lastError == "import_administrator");
        Field<TextBox>(first, "_username").Text = "original"; Field<PasswordBox>(first, "_password").Password = sourcePassword;
        check("Importación inicial: exige administrador de la base de origen y conserva el primer inicio actual", await InvokeBool(first, "ImportAsync", false) && !unconfigured.IsConfigured);
        firstWindow.Close();
    }

    private static PosService Create(string root, string name, string username, string password)
    {
        var service = new PosService(new SqlitePosStore(Path.Combine(root, "data", "posropa.db"), pooling: false), new Pbkdf2PasswordHasher());
        service.Initialize(); service.Setup(new(name, "Principal", "Caja", "Terminal", "CO", "COP", 2, "America/Bogota", true, 120, username, "Administrador ficticio", password));
        service.Login(username, password); return service;
    }
    private static string Hash(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
    private static T Field<T>(object control, string name) => (T)(control.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(control) ?? throw new MissingFieldException(name));
    private static async Task<bool> InvokeBool(object control, string name, params object[] arguments)
    {
        try { return await (Task<bool>)control.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, arguments)!; }
        catch (TargetInvocationException exception) when (exception.InnerException is not null) { throw exception.InnerException; }
    }
}
