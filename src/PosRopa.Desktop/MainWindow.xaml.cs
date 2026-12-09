using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using PosRopa.Application;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Presentación WPF: captura entradas y llama a los mismos casos de uso que las pruebas.</summary>
public partial class MainWindow : Window
{
    private readonly PosService _service;
    private readonly DiagnosticLog _log;
    private readonly DispatcherTimer _timer;
    private readonly bool _autoInitialize;
    private readonly CatalogControl _catalog;
    private readonly PosOperationsUiAdapter _uiAdapter;
    private readonly SalesPosControl _salesPos;
    private readonly CashRegisterControl _cashRegister;
    private readonly SalesHistoryControl _salesHistory;
    private readonly OperationsControl _operations;
    private readonly AdvancedOperationsControl _advanced;
    private readonly DatabaseImportControl _databaseImport;
    private bool _busy;
    private string _page = "home";

    public MainWindow(PosService service, DiagnosticLog log, bool autoInitialize = true, ICatalogImageStore? imageStore = null)
    {
        InitializeComponent();
        _service = service;
        _log = log;
        _autoInitialize = autoInitialize;
        var imgStore = imageStore ?? new CatalogImageStore(Path.Combine(Path.GetDirectoryName(service.DatabasePath)!, "..", "images"));
        _catalog = new CatalogControl(service, imgStore, RunAsync);
        CatalogHost.Content = _catalog;
        _uiAdapter = new PosOperationsUiAdapter(service, imgStore);
        _salesPos = new SalesPosControl(_uiAdapter, RunAsync, p => Navigate(p));
        SalesPosHost.Content = _salesPos;
        _cashRegister = new CashRegisterControl(_uiAdapter, RunAsync, p => Navigate(p));
        CashRegisterHost.Content = _cashRegister;
        _salesHistory = new SalesHistoryControl(_uiAdapter, RunAsync, p => Navigate(p));
        SalesHistoryHost.Content = _salesHistory;
        _operations = new OperationsControl(_uiAdapter, RunAsync);
        OperationsHost.Content = _operations;
        _advanced = new AdvancedOperationsControl(service, RunAsync);
        AdvancedHost.Content = _advanced;
        _databaseImport = new DatabaseImportControl(service, RunAsync, () => { Navigate("advanced"); _advanced.SelectPage("backup"); });
        DatabaseImportHost.Content = _databaseImport;
        NewRole.ItemsSource = Enum.GetValues<UserRole>().Select(role => new RoleOption(role, Permissions.RoleLabel(role))).ToList();
        NewRole.SelectedValue = UserRole.Cashier;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) =>
        {
            if (_busy) return;
            if (_service.CheckInactivity() && ShellPanel.Visibility == Visibility.Visible)
            {
                ClearPasswords();
                Render();
                Message("Sesión bloqueada por inactividad. Introduce tu contraseña para continuar.");
            }
        };
        if (autoInitialize)
        {
            Loaded += async (_, _) =>
            {
                await RunAsync(_service.Initialize, Render, "Base de datos lista.");
                _timer.Start();
            };
            SystemEvents.SessionSwitch += OnWindowsSessionSwitch;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
        }
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control && !_busy)
            {
                args.Handled = true;
                ProtectSession("Bloqueo manual por teclado");
            }
            else if (!_busy) _service.RegisterActivity();
        };
        PreviewMouseDown += (_, _) => { if (!_busy) _service.RegisterActivity(); };
        Closing += (_, args) =>
        {
            if (_busy) { args.Cancel = true; Message("Espera a que termine la operación para cerrar."); }
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _databaseImport.Dispose();
            if (_autoInitialize)
            {
                SystemEvents.SessionSwitch -= OnWindowsSessionSwitch;
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                try { _service.Logout(); }
                catch (Exception exception) { _log.Write(exception); }
            }
        };
    }

    private void OnWindowsSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason != SessionSwitchReason.SessionUnlock)
            Dispatcher.BeginInvoke(() => ProtectSession("Cambio o bloqueo de sesión de Windows"));
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume)
            Dispatcher.BeginInvoke(() => ProtectSession("Suspensión o reanudación de Windows"));
    }

    private void ProtectSession(string reason)
    {
        if (_service.GetSession() is null) return;
        try { _service.LockSession(reason); ClearPasswords(); Render(); Message("Sesión bloqueada. Los datos confirmados se conservan."); }
        catch (Exception exception)
        {
            // LockSession cambia el estado antes de la auditoría: incluso sin disco la pantalla queda protegida.
            ClearPasswords();
            ShellPanel.Visibility = Visibility.Collapsed;
            AuthPanel.Visibility = Visibility.Visible;
            SetupForm.Visibility = LoadingForm.Visibility = Visibility.Collapsed;
            LoginForm.Visibility = Visibility.Visible;
            ShowException(exception);
        }
    }

    private async Task<bool> RunAsync(Action operation, Action? success = null, string? successMessage = null)
    {
        if (_busy) return false;
        _busy = true;
        AuthPanel.IsEnabled = ShellPanel.IsEnabled = false;
        Message("Procesando…");
        try
        {
            await Task.Run(operation);
            success?.Invoke();
            if (_page == "advanced" && _service.GetPublicProfile() is { } profile)
                ModeBadge.Text = profile.IsDemo ? "DEMO · LOCAL" : "LOCAL";
            Message(successMessage ?? "Operación completada.");
            return true;
        }
        catch (Exception exception)
        {
            if (_service.GetSession()?.IsLocked == true)
            {
                ClearPasswords();
                Render();
            }
            ShowException(exception);
            return false;
        }
        finally
        {
            _busy = false;
            AuthPanel.IsEnabled = ShellPanel.IsEnabled = true;
        }
    }

    private void ShowException(Exception exception)
    {
        if (exception is PosException business) Message(business.Message, true);
        else
        {
            var id = _log.Write(exception);
            Message($"No se pudo completar la operación. Conserva este identificador y consulta los registros: {id}", true);
        }
    }

    private void Message(string value, bool error = false)
    {
        MessageText.Text = value;
        MessageText.Foreground = new SolidColorBrush(error ? Color.FromRgb(158, 43, 41) : Color.FromRgb(55, 87, 108));
        MessageBanner.Background = new SolidColorBrush(error ? Color.FromRgb(255, 235, 233) : Color.FromRgb(237, 242, 247));
    }

    private void Render()
    {
        var profile = _service.GetPublicProfile();
        var session = _service.GetSession();
        LoadingForm.Visibility = Visibility.Collapsed;
        if (profile is null)
        {
            AuthPanel.Visibility = SetupForm.Visibility = Visibility.Visible;
            LoginForm.Visibility = ShellPanel.Visibility = Visibility.Collapsed;
            return;
        }
        if (session is null || session.IsLocked)
        {
            AuthPanel.Visibility = LoginForm.Visibility = Visibility.Visible;
            SetupForm.Visibility = ShellPanel.Visibility = Visibility.Collapsed;
            var locked = session?.IsLocked == true;
            LoginEyebrow.Text = locked ? "SESIÓN PROTEGIDA" : "BIENVENIDO A TU TIENDA";
            LoginTitle.Text = locked ? "Continúa donde estabas" : "Inicia tu sesión";
            LoginSubtitle.Text = locked ? $"{session!.DisplayName} · {profile.StoreName}" : profile.StoreName;
            LoginUsername.IsReadOnly = locked;
            LoginUsername.Text = locked ? session!.Username : LoginUsername.Text;
            LoginButton.Content = locked ? "Desbloquear mi sesión" : "Entrar a mi tienda";
            SwitchUserButton.Visibility = locked ? Visibility.Visible : Visibility.Collapsed;
            LoginPassword.Focus();
            return;
        }
        AuthPanel.Visibility = Visibility.Collapsed;
        ShellPanel.Visibility = Visibility.Visible;
        SidebarStore.Text = profile.StoreName;
        SidebarUser.Text = session.DisplayName;
        SidebarRole.Text = session.RoleLabel;
        ModeBadge.Text = profile.IsDemo ? "DEMO · LOCAL" : "LOCAL";
        Title = $"{profile.StoreName} — POS Ropa";
        UsersNav.Visibility = HomeUsersButton.Visibility = Visible(_service.HasPermission(Permissions.UsersManage));
        SettingsNav.Visibility = HomeSettingsButton.Visibility = Visible(_service.HasPermission(Permissions.SettingsManage));
        AuditNav.Visibility = Visible(_service.HasPermission(Permissions.AuditRead));
        DatabaseImportNav.Visibility = HomeDatabaseImportButton.Visibility = Visible(CanImportDatabase());
        var canSell = _service.HasPermission(Permissions.Sell);
        var canCash = canSell || _service.HasPermission(Permissions.CashClose) || _service.HasPermission(Permissions.CashMove);
        var canAdvanced = _service.HasPermission(Permissions.SettingsManage) || _service.HasPermission(Permissions.InventoryAdjust) || _service.HasPermission(Permissions.Discount) || _service.HasPermission(Permissions.CashClose) || _service.HasPermission(Permissions.Backup) || _service.HasPermission(Permissions.IntegrationsManage) || _service.HasPermission(Permissions.Returns);
        var canOperations = canCash || _service.HasPermission(Permissions.InventoryAdjust) || _service.HasPermission(Permissions.Returns) || _service.HasPermission(Permissions.CustomersManage) || _service.HasPermission(Permissions.ReportsRead) || _service.HasPermission(Permissions.Backup) || _service.HasPermission(Permissions.DrawerOpen) || _service.HasPermission(Permissions.SettingsManage);
        SalesNav.Visibility = HomeSalesButton.Visibility = Visible(canSell);
        HistoryNav.Visibility = HomeHistoryButton.Visibility = Visible(canSell);
        CashNav.Visibility = HomeCashButton.Visibility = Visible(canCash);
        OperationsNav.Visibility = HomeOperationsButton.Visibility = Visible(canOperations);
        AdvancedNav.Visibility = HomeAdvancedButton.Visibility = Visible(canAdvanced);
        CatalogNav.Visibility = HomeCatalogButton.Visibility = Visible(_service.HasPermission(Permissions.CatalogManage) || canSell);
        Navigate(_page);
    }

    private void Navigate(string page)
    {
        if (page == "database-import" && !CanImportDatabase()) page = "home";
        if (page == "users" && !_service.HasPermission(Permissions.UsersManage) ||
            page == "settings" && !_service.HasPermission(Permissions.SettingsManage) ||
            page == "audit" && !_service.HasPermission(Permissions.AuditRead) ||
            page is "sales" or "history" && !_service.HasPermission(Permissions.Sell) ||
            page == "cash" && !(_service.HasPermission(Permissions.Sell) || _service.HasPermission(Permissions.CashClose) || _service.HasPermission(Permissions.CashMove))) page = "home";
        _page = page;
        HomePage.Visibility = Visible(page == "home");
        UsersPage.Visibility = Visible(page == "users");
        SettingsPage.Visibility = Visible(page == "settings");
        AuditPage.Visibility = Visible(page == "audit");
        PasswordPage.Visibility = Visible(page == "password");
        CatalogHost.Visibility = Visible(page == "catalog");
        MainScroll.Visibility = Visible(page is not ("operations" or "sales" or "cash" or "history" or "advanced" or "database-import"));
        SalesPosHost.Visibility = Visible(page == "sales");
        CashRegisterHost.Visibility = Visible(page == "cash");
        SalesHistoryHost.Visibility = Visible(page == "history");
        OperationsHost.Visibility = Visible(page == "operations");
        AdvancedHost.Visibility = Visible(page == "advanced");
        DatabaseImportHost.Visibility = Visible(page == "database-import");
        foreach (var button in new[] { HomeNav, SalesNav, CashNav, HistoryNav, CatalogNav, OperationsNav, AdvancedNav, DatabaseImportNav, UsersNav, SettingsNav, AuditNav, PasswordNav })
            button.Background = new SolidColorBrush((string)button.Tag == page ? Color.FromRgb(8, 126, 134) : Color.FromRgb(33, 57, 78));
        var profile = _service.GetPublicProfile()!;
        switch (page)
        {
            case "catalog": PageTitle.Text = "Prendas, tallas y colores"; _catalog.Refresh(); break;
            case "sales": PageTitle.Text = "Ventas (POS)"; _salesPos.Refresh(); _salesPos.FocusSearchInput(); break;
            case "cash": PageTitle.Text = "Caja y arqueo"; _cashRegister.Refresh(); break;
            case "history": PageTitle.Text = "Historial de ventas y cambios"; _salesHistory.Refresh(); break;
            case "operations": PageTitle.Text = "Operación de tienda"; _operations.Refresh(); break;
            case "advanced": PageTitle.Text = "Gestión operativa"; _advanced.Refresh(); break;
            case "database-import": PageTitle.Text = "Importar datos y respaldos"; _databaseImport.Refresh(); break;
            case "users": PageTitle.Text = "Personas y accesos"; UsersGrid.ItemsSource = _service.ListUsers(); break;
            case "settings": PageTitle.Text = "Configuración de tienda"; FillSettings(profile); break;
            case "audit":
                PageTitle.Text = "Actividad del sistema";
                var zone = TimeZoneInfo.FindSystemTimeZoneById(profile.TimeZoneId);
                var names = _service.HasPermission(Permissions.UsersManage)
                    ? _service.ListUsers().ToDictionary(user => user.Id, user => user.Username)
                    : new Dictionary<Guid, string>();
                AuditGrid.ItemsSource = _service.ListAudit().Select(entry => new AuditRow(
                    TimeZoneInfo.ConvertTime(entry.OccurredUtc, zone).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture),
                    entry.Action, entry.Reason, entry.OperationId.ToString(),
                    entry.UserId is Guid actor && names.TryGetValue(actor, out var name) ? name : entry.UserId?.ToString() ?? "Sin cuenta")).ToList();
                break;
            case "password": PageTitle.Text = "Mi contraseña"; ClearPasswords(); break;
            default:
                PageTitle.Text = "Tu tienda, de un vistazo";
                var dashboard = _service.GetDashboard();
                HomeBranch.Text = profile.BranchName;
                HomeRegister.Text = profile.RegisterName;
                HomeCurrency.Text = profile.CurrencyCode;
                HomeScale.Text = $"{profile.CurrencyScale} decimales";
                HomeUsers.Text = dashboard.ActiveUsers.ToString(CultureInfo.InvariantCulture);
                HomeZone.Text = profile.TimeZoneId;
                break;
        }
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "0.4.0";
        FooterText.Text = $"POS Ropa · {version}   /   {profile.TerminalName}   /   Bloqueo tras {profile.InactivityMinutes} min";
    }

    private void FillSettings(StoreProfile profile)
    {
        SettingsStore.Text = profile.StoreName;
        SettingsBranch.Text = profile.BranchName;
        SettingsRegister.Text = profile.RegisterName;
        SettingsTerminal.Text = profile.TerminalName;
        SettingsCountry.Text = profile.CountryCode;
        SettingsCurrency.Text = profile.CurrencyCode;
        SettingsScale.Text = profile.CurrencyScale.ToString(CultureInfo.InvariantCulture);
        SettingsZone.Text = profile.TimeZoneId;
        SettingsDemo.IsChecked = profile.IsDemo;
        SettingsInactivity.Text = profile.InactivityMinutes.ToString(CultureInfo.InvariantCulture);
        DatabasePathText.Text = _service.DatabasePath;
    }

    private static Visibility Visible(bool condition) => condition ? Visibility.Visible : Visibility.Collapsed;
    private bool CanImportDatabase() => _service.GetSession() is { IsLocked: false, Role: UserRole.Administrator } &&
        _service.HasPermission(Permissions.Backup) && _service.HasPermission(Permissions.Restore);
    private static int Number(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1;

    private async void Setup_Click(object sender, RoutedEventArgs e) => await CompleteSetupAsync();
    private void SetupImport_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _service.IsConfigured) return;
        using var control = new DatabaseImportControl(_service, RunAsync);
        var area = SystemParameters.WorkArea;
        var dialog = new Window { Owner = this, Title = "Importar base existente de POS Ropa", Width = Math.Min(1040, area.Width), Height = Math.Min(800, area.Height),
            MinWidth = Math.Min(900, area.Width), MinHeight = Math.Min(640, area.Height), WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = new SolidColorBrush(Color.FromRgb(244, 247, 251)), Content = control };
        control.Margin = new Thickness(20); control.Refresh();
        dialog.Closing += (_, args) => { if (control.IsBusy) args.Cancel = true; };
        dialog.ShowDialog();
    }
    private Task<bool> CompleteSetupAsync()
    {
        if (SetupPassword.Password != SetupConfirm.Password) { Message("Las contraseñas no coinciden.", true); return Task.FromResult(false); }
        var request = new SetupRequest(SetupStore.Text, SetupBranch.Text, SetupRegister.Text, SetupTerminal.Text,
            SetupCountry.Text, SetupCurrency.Text, Number(SetupScale.Text), SetupZone.Text, SetupDemo.IsChecked == true,
            Number(SetupInactivity.Text), SetupUsername.Text, SetupDisplayName.Text, SetupPassword.Password);
        return RunAsync(() => _service.Setup(request), () =>
        {
            LoginUsername.Text = request.AdminUsername.Trim();
            ClearPasswords(); Render();
        }, "Tienda configurada. Inicia sesión con el administrador que acabas de crear.");
    }

    private async void Login_Click(object sender, RoutedEventArgs e) => await CompleteLoginAsync();
    private async void LoginPassword_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { e.Handled = true; await CompleteLoginAsync(); }
    }
    private Task<bool> CompleteLoginAsync()
    {
        var username = LoginUsername.Text;
        var password = LoginPassword.Password;
        var locked = _service.GetSession()?.IsLocked == true;
        LoginPassword.Clear();
        return RunAsync(() => { if (locked) _service.UnlockSession(password); else _service.Login(username, password); }, Render, "Sesión iniciada.");
    }

    private void Lock_Click(object sender, RoutedEventArgs e) => ProtectSession("Bloqueo manual");
    private async void Logout_Click(object sender, RoutedEventArgs e)
    {
        await RunAsync(_service.Logout, () => { ClearPasswords(); _page = "home"; Render(); }, "Sesión cerrada.");
    }

    private async void Navigate_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page })
        {
            if (_page == "sales" && page != "sales" && _salesPos.HasPendingCart &&
                !UiDialogs.Confirm(this, "Ticket en curso", "Tienes prendas pendientes en Ventas sin cobrar. ¿Deseas salir de Ventas (el borrador se conserva mientras no vacíes o cierres)?", "Salir de Ventas", "Quedarme aquí"))
                return;
            await RunAsync(() => _service.RegisterActivity(), () => Navigate(page));
        }
    }

    private void UsersGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var user = UsersGrid.SelectedItem as UserSummary;
        UserStateButton.IsEnabled = user is not null;
        UserStateButton.Content = user is null ? "Selecciona una cuenta" : user.Active ? "Desactivar cuenta" : "Activar cuenta";
    }

    private async void CreateUser_Click(object sender, RoutedEventArgs e) => await CompleteCreateUserAsync();
    private Task<bool> CompleteCreateUserAsync()
    {
        if (NewRole.SelectedValue is not UserRole role) { Message("Selecciona un rol.", true); return Task.FromResult(false); }
        var request = new CreateUserRequest(NewUsername.Text, NewDisplayName.Text, role, NewPassword.Password);
        return RunAsync(() => _service.CreateUser(request), () =>
        {
            NewUsername.Clear(); NewDisplayName.Clear(); NewPassword.Clear(); Navigate("users");
        }, "Usuario creado. Entrega su acceso de forma privada.");
    }

    private async void UserState_Click(object sender, RoutedEventArgs e)
    {
        if (UsersGrid.SelectedItem is not UserSummary user) return;
        var reason = UserStateReason.Text;
        await RunAsync(() => _service.SetUserActive(user.Id, !user.Active, reason), () =>
        {
            UserStateReason.Clear(); Render();
        }, "Estado de la cuenta actualizado.");
    }

    private async void SaveSettings_Click(object sender, RoutedEventArgs e)
    {
        var request = new SettingsRequest(SettingsStore.Text, SettingsBranch.Text, SettingsRegister.Text, SettingsTerminal.Text,
            SettingsCountry.Text, SettingsCurrency.Text, Number(SettingsScale.Text), SettingsZone.Text,
            SettingsDemo.IsChecked == true, Number(SettingsInactivity.Text));
        await RunAsync(() => _service.UpdateSettings(request), Render, "Configuración guardada.");
    }

    private async void Diagnostics_Click(object sender, RoutedEventArgs e)
    {
        StoreDiagnostics? result = null;
        await RunAsync(() => result = _service.GetDiagnostics(), () => DiagnosticsText.Text =
            $"Integridad: {result!.Integrity} · Esquema {result.SchemaVersion} · {result.Users} cuentas · {result.Locations} ubicaciones");
    }

    private async void ChangePassword_Click(object sender, RoutedEventArgs e)
    {
        if (ChangedPassword.Password != ChangedConfirm.Password) { Message("Las contraseñas nuevas no coinciden.", true); return; }
        var current = CurrentPassword.Password;
        var next = ChangedPassword.Password;
        await RunAsync(() => _service.ChangePassword(current, next), ClearPasswords, "Contraseña actualizada. Las demás sesiones deberán autenticarse de nuevo.");
    }

    private void ClearPasswords()
    {
        foreach (var box in new[] { SetupPassword, SetupConfirm, LoginPassword, NewPassword, CurrentPassword, ChangedPassword, ChangedConfirm }) box.Clear();
        _databaseImport.Reset();
    }

    /// <summary>Ensayo de presentación sin ventana visible, con base y contraseñas aleatorias aisladas.</summary>
    internal async Task RunSmokeAsync(string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var checks = new List<string>();
        _service.Initialize();
        Render();
        Assert(SetupForm.Visibility == Visibility.Visible && SetupImportButton.Visibility == Visibility.Visible,
            "Primera ejecución ofrece importar una base existente del mismo POS");
        Capture("01-configuracion-inicial.png");
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
        SetupUsername.Text = "admin.demo";
        SetupDisplayName.Text = "Administración Demo";
        SetupPassword.Password = SetupConfirm.Password = password;
        Assert(await CompleteSetupAsync(), "Asistente de primera ejecución");
        Capture("02-acceso.png");
        LoginPassword.Password = password;
        Assert(await CompleteLoginAsync(), "Inicio de sesión desde formulario");
        Capture("03-inicio.png");
        Assert(SidebarScroll.ScrollableHeight == 0, "Panel lateral completo sin recorte en resolución estándar");
        Assert(DatabaseImportNav.Visibility == Visibility.Visible, "Administrador dispone del acceso Importar datos y respaldos");
        Navigate("database-import");
        Assert(DatabaseImportHost.Visibility == Visibility.Visible, "El acceso abre la ventana de importación y recuperación");
        Capture("datos-importacion.png");
        Navigate("home");
        var rootElement = (FrameworkElement)Content;
        rootElement.Measure(new Size(1000, 700));
        rootElement.Arrange(new Rect(0, 0, 1000, 700));
        rootElement.UpdateLayout();
        var passwordBottom = PasswordNav.TransformToAncestor(ShellPanel).Transform(new Point(0, PasswordNav.ActualHeight)).Y;
        var footerTop = SidebarFooter.TransformToAncestor(ShellPanel).Transform(new Point(0, 0)).Y;
        Assert(passwordBottom <= footerTop, "Navegación lateral visible sin superposición en tamaño mínimo");
        Navigate("users");
        foreach (var pair in new[] { ("cajero.ana", "Ana Demo"), ("cajero.luis", "Luis Demo") })
        {
            NewUsername.Text = pair.Item1; NewDisplayName.Text = pair.Item2;
            NewRole.SelectedValue = UserRole.Cashier; NewPassword.Password = password;
            Assert(await CompleteCreateUserAsync(), "Alta de " + pair.Item1);
        }
        Assert(UsersGrid.Items.Count == 3, "Tres cuentas persistidas y visibles");
        Capture("04-usuarios.png");
        Navigate("catalog");
        checks.AddRange(await _catalog.RunSmokeAsync(outputDirectory));
        Capture("09-catalogo.png");
        checks.AddRange(await RunOperationsSmokeAsync(outputDirectory, Capture));
        Navigate("advanced");
        foreach (var page in new[] { "policy", "prices", "counts", "denominations", "printer", "backup", "integrations" })
        {
            _advanced.SelectPage(page);
            Capture("gestion-" + page + ".png");
            Assert(AdvancedHost.Visibility == Visibility.Visible, "Navegación a gestión: " + page);
        }
        Navigate("settings");
        var diagnostics = _service.GetDiagnostics();
        DiagnosticsText.Text = $"Integridad: {diagnostics.Integrity} · Esquema {diagnostics.SchemaVersion} · {diagnostics.Users} cuentas · {diagnostics.Locations} ubicaciones";
        Assert(diagnostics.Integrity == "ok", "Integridad SQLite desde caso de uso");
        Capture("05-configuracion.png");
        Navigate("audit");
        Assert(AuditGrid.Items.Count >= 4, "Auditoría mostrada con fecha local");
        Capture("06-auditoria.png");
        ProtectSession("Ensayo de bloqueo de interfaz");
        Assert(ShellPanel.Visibility == Visibility.Collapsed && LoginUsername.IsReadOnly, "Panel protegido al bloquear");
        Capture("07-bloqueo.png");
        LoginPassword.Password = password;
        Assert(await CompleteLoginAsync(), "Desbloqueo desde formulario");
        _service.Logout(); _page = "home"; Render();
        LoginUsername.Text = "cajero.ana"; LoginPassword.Password = password;
        Assert(await CompleteLoginAsync(), "Acceso como cajero");
        Assert(UsersNav.Visibility == Visibility.Collapsed && SettingsNav.Visibility == Visibility.Collapsed && AuditNav.Visibility == Visibility.Collapsed,
            "Acciones administrativas ocultas al cajero");
        Assert(DatabaseImportNav.Visibility == Visibility.Collapsed, "La importación de base no se ofrece al cajero");
        Assert(SalesNav.Visibility == Visibility.Visible && CashNav.Visibility == Visibility.Visible,
            "Accesos directos de Ventas y Caja visibles al cajero");
        Navigate("sales");
        Assert(SalesPosHost.Visibility == Visibility.Visible && PageTitle.Text == "Ventas (POS)",
            "Acceso directo abre Ventas (POS)");
        var snapShot = _uiAdapter.GetSnapshot();
        Assert(!snapShot.ShiftSummary.Contains("Esperado", StringComparison.OrdinalIgnoreCase) &&
               !snapShot.ShiftSummary.Contains("Diferencia", StringComparison.OrdinalIgnoreCase),
            "Ventas oculta esperado y diferencia al operador");
        var firstCode = snapShot.Variants.FirstOrDefault()?.Codes.FirstOrDefault() ?? snapShot.Variants.First().Sku;
        Assert(_salesPos.ScanOrSelectCode(firstCode) && _salesPos.HasPendingCart,
            "Ventas (POS): lectura agrega prenda al carrito sin abrir cobro directo");
        CaptureAt("pos-cajero-1366x768.png", 1366, 768);
        CaptureAt("pos-cajero-1920x1080.png", 1920, 1080);
        CaptureAt("pos-cajero-1280x720.png", 1280, 720);
        CaptureAt("pos-cajero-1280x720-dpi125.png", 1024, 576);
        Navigate("cash");
        Assert(CashRegisterHost.Visibility == Visibility.Visible && PageTitle.Text == "Caja y arqueo",
            "Acceso directo abre Caja y arqueo");
        CaptureAt("caja-1366x768.png", 1366, 768);
        Navigate("history");
        Assert(SalesHistoryHost.Visibility == Visibility.Visible && PageTitle.Text == "Historial de ventas y cambios",
            "Acceso directo abre Historial y cambios");
        CaptureAt("historial-1366x768.png", 1366, 768);
        Navigate("home");
        Capture("08-inicio-cajero.png");
        Navigate("catalog");
        Assert(_catalog.ManageTabs.Visibility == Visibility.Collapsed && _catalog.CostColumn.Visibility == Visibility.Collapsed, "Cajero consulta catálogo sin costos ni acciones administrativas");
        Capture("10-catalogo-cajero.png");
        Navigate("advanced"); _advanced.SelectPage("denominations");
        Assert(AdvancedNav.Visibility == Visibility.Visible, "Cajero accede al conteo por denominaciones con su permiso de cierre");
        Capture("gestion-cajero.png");
        File.WriteAllText(Path.Combine(outputDirectory, "resultado-ui.json"), JsonSerializer.Serialize(new
        {
            Status = "passed", Checks = checks, Mode = "WPF offscreen, no hardware", Database = _service.DatabasePath
        }, new JsonSerializerOptions { WriteIndented = true }));

        void Assert(bool condition, string name)
        {
            if (!condition) throw new InvalidOperationException("Fallo en ensayo WPF: " + name);
            checks.Add(name);
        }
        void Capture(string name) => CaptureAt(name, 1240, 850);
        void CaptureAt(string name, int width, int height)
        {
            var element = (FrameworkElement)Content;
            element.Measure(new Size(width, height));
            element.Arrange(new Rect(0, 0, width, height));
            element.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(outputDirectory, name));
            encoder.Save(file);
        }
    }

    private sealed record RoleOption(UserRole Role, string Label);
    private sealed record AuditRow(string LocalTime, string Action, string Reason, string OperationId, string UserId);
}
