using System.Windows;
using System.Net.Http;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PosRopa.Domain;
using PosRopa.Infrastructure;

namespace PosRopa.Desktop;

/// <summary>Cliente WPF central. La pérdida de conexión conserva el borrador y jamás abre una base local.</summary>
public sealed class RemoteWindow : Window
{
    private readonly Uri _server;
    private readonly Guid _terminal;
    private readonly DiagnosticLog _log;
    private readonly ContentControl _content = new();
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Padding = new Thickness(16), Background = new SolidColorBrush(Color.FromRgb(237, 242, 247)) };
    private readonly TextBlock _identity = new() { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox _username = new() { MaxLength = 40 };
    private readonly PasswordBox _password = new() { MaxLength = 128 };
    private readonly Button _logout = new() { Content = "Cerrar sesión · Ctrl+L", Margin = new Thickness(18, 0, 0, 0), Visibility = Visibility.Collapsed };
    private readonly Button _pending = new() { Content = "Consultar operaciones pendientes", Margin = new Thickness(8, 16, 0, 16), Visibility = Visibility.Collapsed };
    private PosHttpClient _client;
    private RemoteOperationsUiAdapter? _adapter;
    private SalesPosControl? _salesPos;
    private CashRegisterControl? _cashRegister;
    private SalesHistoryControl? _salesHistory;
    private OperationsControl? _operations;
    private string _workspacePage = "sales";
    private readonly WrapPanel _navBar = new() { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new Thickness(22, 0, 22, 10) };
    private readonly Dictionary<string, Button> _navButtons = [];
    private bool _busy;
    private bool _protectRequested;

    public RemoteWindow(Uri server, Guid terminalId, DiagnosticLog log)
    {
        if (terminalId == Guid.Empty) throw new ArgumentException("Configura el identificador de una terminal registrada.", nameof(terminalId));
        _server = server; _terminal = terminalId; _log = log; _client = CreateClient();
        Title = "POS Ropa · Terminal central"; Width = 1280; Height = 850; MinWidth = 1000; MinHeight = 700;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = new SolidColorBrush(Color.FromRgb(245, 247, 251));
        var root = new DockPanel(); var header = new DockPanel { Background = new SolidColorBrush(Color.FromRgb(24, 48, 68)), LastChildFill = true, Margin = new Thickness(0, 0, 0, 18) };
        _logout.Click += async (_, _) => await EndSessionAsync();
        _pending.Click += async (_, _) =>
        {
            var recovery = "";
            if (await RunAsync(() => recovery = RecoverPending(), null, "Operaciones pendientes consultadas.")) _status.Text = recovery;
        };
        DockPanel.SetDock(_logout, Dock.Right); header.Children.Add(_logout); header.Children.Add(_identity);
        DockPanel.SetDock(_pending, Dock.Right); header.Children.Insert(1, _pending);
        header.Margin = new Thickness(0, 0, 0, 15); _identity.Margin = new Thickness(20, 16, 20, 16); _logout.Margin = new Thickness(16);
        DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
        DockPanel.SetDock(_navBar, Dock.Top); root.Children.Add(_navBar);
        DockPanel.SetDock(_status, Dock.Bottom); root.Children.Add(_status);
        _content.Margin = new Thickness(22, 0, 22, 18); root.Children.Add(_content); Content = root;
        foreach (var (key, label) in new[] { ("sales", "Ventas (POS)"), ("cash", "Caja y arqueo"), ("history", "Historial y cambios"), ("operations", "Operación completa") })
        {
            var btn = new Button { Content = label, Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 4) };
            btn.Click += (_, _) => NavigateRemote(key);
            _navButtons[key] = btn;
            _navBar.Children.Add(btn);
        }
        ShowLogin();
        _password.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && !_busy && _client.Session is null) { e.Handled = true; await LoginAsync(); }
        };
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.L && Keyboard.Modifiers == ModifierKeys.Control)
            { e.Handled = true; await ProtectAsync(); }
        };
        SystemEvents.SessionSwitch += SessionSwitch;
        SystemEvents.PowerModeChanged += PowerModeChanged;
        Closing += (_, e) => { if (_busy) { e.Cancel = true; _status.Text = "Espera el resultado de la operación antes de cerrar la terminal."; } };
        Closed += (_, _) =>
        {
            SystemEvents.SessionSwitch -= SessionSwitch; SystemEvents.PowerModeChanged -= PowerModeChanged;
            _client.Dispose(); _adapter = null; _operations = null; _salesPos = null; _cashRegister = null; _salesHistory = null;
        };
    }

    private PosHttpClient CreateClient() => new(_server, allowLoopbackHttp: _server.IsLoopback && _server.Scheme == Uri.UriSchemeHttp,
        operationJournalPath: Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PosRopa", $"network-pending-{_terminal:D}.json"));
    private void ShowLogin()
    {
        _adapter = null; _operations = null; _salesPos = null; _cashRegister = null; _salesHistory = null;
        _logout.Visibility = _pending.Visibility = _navBar.Visibility = Visibility.Collapsed;
        _identity.Text = $"POS Ropa · CENTRAL · {_server.GetLeftPart(UriPartial.Authority)}";
        var form = new StackPanel { Width = 400, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        if (_username.Parent is Panel usernameParent) usernameParent.Children.Remove(_username);
        if (_password.Parent is Panel passwordParent) passwordParent.Children.Remove(_password);
        form.Children.Add(new TextBlock { Text = "Conecta esta caja", FontSize = 28, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 14) });
        form.Children.Add(new TextBlock { Text = "Los cobros y las existencias se confirman en el servidor. Se requiere conexión con el servidor de tu tienda.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 14) });
        form.Children.Add(new TextBlock { Text = $"Terminal registrada: {_terminal:D}", FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) });
        AddField(form, "Usuario", _username); AddField(form, "Contraseña", _password);
        var button = new Button { Content = "Iniciar sesión central", Margin = new Thickness(0, 18, 0, 12) };
        button.Click += async (_, _) => await LoginAsync(); form.Children.Add(button);
        _password.Clear(); _content.Content = form; _content.Visibility = Visibility.Visible; _username.Focus();
    }
    private async Task LoginAsync()
    {
        var username = _username.Text.Trim(); var password = _password.Password; _password.Clear();
        ServerLoginResponse? login = null;
        var recovery = "";
        if (await RunAsync(() =>
        {
            login = _client.LoginAsync(new(username, password, _terminal)).GetAwaiter().GetResult();
            recovery = RecoverPending();
            _adapter = new RemoteOperationsUiAdapter(_client, login);
        }, () => ShowOperations(login!), "Sesión conectada con el servidor.") && recovery.Length > 0) _status.Text = recovery;
    }
    private void ShowOperations(ServerLoginResponse login)
    {
        _operations = new OperationsControl(_adapter!, RunAsync); _operations.Refresh();
        _salesPos = new SalesPosControl(_adapter!, RunAsync, NavigateRemote);
        _cashRegister = new CashRegisterControl(_adapter!, RunAsync, NavigateRemote);
        _salesHistory = new SalesHistoryControl(_adapter!, RunAsync, NavigateRemote);
        _navBar.Visibility = Visibility.Visible;
        _logout.Visibility = _pending.Visibility = Visibility.Visible;
        _identity.Text = $"{login.Profile.StoreName} · {login.Profile.BranchName} · {login.Profile.RegisterName} · {login.Session.DisplayName} · CENTRAL";
        Title = $"{login.Profile.StoreName} · {login.Profile.RegisterName} · Servidor central";
        NavigateRemote("sales");
    }

    private void NavigateRemote(string key)
    {
        if (_adapter is null) return;
        if (_workspacePage == "sales" && key != "sales" && _salesPos?.HasPendingCart == true &&
            !UiDialogs.Confirm(this, "Ticket en curso", "Tienes prendas pendientes en Ventas. ¿Deseas cambiar de vista?", "Cambiar", "Seguir en Ventas"))
            return;
        _workspacePage = key;
        foreach (var pair in _navButtons)
        {
            var active = pair.Key == key;
            pair.Value.Background = new SolidColorBrush(active ? Color.FromRgb(8, 126, 134) : Color.FromRgb(229, 236, 243));
            pair.Value.Foreground = active ? Brushes.White : new SolidColorBrush(Color.FromRgb(24, 48, 68));
        }
        switch (key)
        {
            case "sales": _salesPos!.Refresh(); _content.Content = _salesPos; _salesPos.FocusSearchInput(); break;
            case "cash": _cashRegister!.Refresh(); _content.Content = _cashRegister; break;
            case "history": _salesHistory!.Refresh(); _content.Content = _salesHistory; break;
            default: _operations!.Refresh(); _content.Content = _operations; break;
        }
    }
    private string RecoverPending()
    {
        var pending = _client.PendingOperations; var resolved = new List<string>(); var unknown = new List<Guid>();
        foreach (var operation in pending.Take(20))
        {
            var status = _client.ResolvePendingOperationAsync(operation.OperationId).GetAwaiter().GetResult();
            if (status is null) { unknown.Add(operation.OperationId); continue; }
            _adapter?.AcknowledgeResolved(operation.OperationId);
            string? number = null;
            try
            {
                using var result = JsonDocument.Parse(status.ResultJson);
                number = result.RootElement.TryGetProperty("Number", out var property) ? property.GetString() : null;
            }
            catch (JsonException) { }
            resolved.Add(number is null ? $"{status.Kind}: {status.OperationId}" : $"{status.Kind}: {number}");
        }
        var text = resolved.Count == 0 ? "" : "Resultados recuperados: " + string.Join("; ", resolved) + ". ";
        if (unknown.Count > 0) text += "Sin resultado confirmado todavía: " + string.Join(", ", unknown) + ". Conserva estos identificadores y revisa el servidor; no reconstruyas el cobro con otro identificador. ";
        if (pending.Count > 20) text += "Hay más pendientes; vuelve a consultar.";
        return text.Length == 0 ? "Sin operaciones pendientes de esta sesión, servidor y terminal." : text;
    }
    private async Task<bool> RunAsync(Action operation, Action? success = null, string? successMessage = null)
    {
        if (_busy) return false;
        _busy = true; _content.IsEnabled = _logout.IsEnabled = false;
        _status.Text = "Consultando el servidor…";
        try
        {
            await Task.Run(() => { operation(); _adapter?.Reload(); });
            if (!_protectRequested) { success?.Invoke(); _status.Text = successMessage ?? "Operación completada en el servidor."; }
            return true;
        }
        catch (Exception exception)
        {
            if (exception is OperationUncertainException uncertain) _status.Text = uncertain.Message;
            else if (exception is PosException business) _status.Text = business.Message;
            else _status.Text = $"No se pudo completar la operación. Identificador de diagnóstico: {_log.Write(exception)}";
            if (_client.Session is null || _operations is null)
            { _client.Dispose(); _client = CreateClient(); ShowLogin(); }
            return false;
        }
        finally
        {
            _busy = false; _content.IsEnabled = _logout.IsEnabled = true;
            if (_protectRequested) await EndSessionAsync();
        }
    }
    private async Task ProtectAsync()
    {
        _protectRequested = true; _content.Visibility = Visibility.Collapsed;
        _status.Text = "Sesión protegida. La operación en curso conserva su identificador y se resolverá en el servidor.";
        if (!_busy) await EndSessionAsync();
    }
    private async Task EndSessionAsync()
    {
        if (_busy) { _protectRequested = true; _content.Visibility = Visibility.Collapsed; return; }
        _busy = true; _content.Visibility = Visibility.Collapsed; _logout.IsEnabled = false;
        try { await _client.LogoutAsync(); }
        catch (Exception exception) when (exception is PosException or HttpRequestException or OperationCanceledException) { _log.Write(exception); }
        finally
        {
            _client.Dispose(); _client = CreateClient(); _protectRequested = false; _busy = false;
            _content.IsEnabled = _logout.IsEnabled = true; ShowLogin(); _status.Text = "Sesión cerrada. Autentícate para continuar.";
        }
    }
    private void SessionSwitch(object sender, SessionSwitchEventArgs e)
    { if (e.Reason != SessionSwitchReason.SessionUnlock) Dispatcher.BeginInvoke(async () => await ProtectAsync()); }
    private void PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    { if (e.Mode is PowerModes.Suspend or PowerModes.Resume) Dispatcher.BeginInvoke(async () => await ProtectAsync()); }
    private static void AddField(Panel panel, string label, FrameworkElement input)
    {
        panel.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 5) }); panel.Children.Add(input);
    }

    /// <summary>Prueba de presentación contra un servidor de ensayo ya provisionado; no confirma ventas.</summary>
    public async Task<IReadOnlyList<string>> RunSmokeAsync(string username, string password)
    {
        var login = await _client.LoginAsync(new(username, password, _terminal));
        _adapter = new RemoteOperationsUiAdapter(_client, login);
        await Task.Run(_adapter.Reload); ShowOperations(login);
        NavigateRemote("operations");
        return await _operations!.RunDraftSmokeAsync();
    }
}
