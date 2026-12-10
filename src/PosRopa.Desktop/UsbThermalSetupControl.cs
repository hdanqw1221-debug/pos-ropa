using System.Printing;
using System.Windows;
using System.Windows.Controls;
using PosRopa.Application;

namespace PosRopa.Desktop;

/// <summary>Selecciona una cola real del Windows local y prepara los campos del perfil, sin enviar ni guardar.</summary>
public sealed class UsbThermalSetupControl : UserControl
{
    private readonly ComboBox _queues = new() { MinWidth = 240, MaxWidth = 650, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 8) };
    private readonly Action<PrinterProfile> _apply;
    private readonly Func<IReadOnlyList<string>> _list;
    public UsbThermalSetupControl(Action<PrinterProfile> apply, Func<IReadOnlyList<string>>? list = null)
    {
        _apply = apply; _list = list ?? ListWindowsQueues;
        var panel = new StackPanel { Margin = new Thickness(0, 8, 0, 12) };
        panel.Children.Add(new TextBlock { Text = "T150 USB · Papel de 58 mm", FontSize = 18, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(new TextBlock { Text = "Selecciona su cola instalada en este Windows. Se prepara un perfil de 58 mm sin corte automático; después guarda y ejecuta una prueba.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) });
        panel.Children.Add(_queues);
        var buttons = new WrapPanel(); var refresh = new Button { Content = "Buscar impresoras USB / Windows", Margin = new Thickness(0, 8, 8, 8) };
        refresh.Click += async (_, _) => await ReloadAsync(); buttons.Children.Add(refresh);
        var preset = new Button { Content = "Preparar perfil T150 · 58 mm", Margin = new Thickness(0, 8, 8, 8) };
        preset.Click += (_, _) => ApplySelected(); buttons.Children.Add(preset); panel.Children.Add(buttons); panel.Children.Add(_status);
        Content = panel;
    }
    private async Task ReloadAsync()
    {
        try
        {
            IsEnabled = false; var names = await Task.Run(_list); _queues.ItemsSource = names;
            _queues.SelectedItem = names.FirstOrDefault(name => name.Contains("T150", StringComparison.OrdinalIgnoreCase));
            _status.Text = names.Count == 0 ? "No hay colas instaladas. Conecta la T150 por USB e instala el controlador de su fabricante; luego busca otra vez." : "Elige la cola de la T150, aunque Windows la muestre como POS-58 u otro nombre. No selecciones una impresora PDF.";
        }
        catch (Exception error) when (error is PrintSystemException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { _status.Text = "No se pudieron enumerar las impresoras. Revisa el servicio de impresión de Windows o escribe la cola en el perfil avanzado."; }
        finally { IsEnabled = true; }
    }
    private void ApplySelected()
    {
        if (_queues.SelectedItem is not string name) { _status.Text = "Selecciona la cola de la impresora antes de preparar el perfil."; return; }
        _apply(PeripheralPresets.T150Usb58(name)); _status.Text = "Perfil cargado: 58 mm, USB/cola Windows RAW, 32 columnas y sin corte. Pulsa Guardar perfil y prueba los acentos y el código.";
    }
    private static IReadOnlyList<string> ListWindowsQueues()
    {
        using var server = new LocalPrintServer(); using var queues = server.GetPrintQueues();
        return queues.Select(queue => queue.FullName).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
    }
    internal async Task RunSmokeAsync()
    {
        await ReloadAsync(); ApplySelected();
        if (_queues.SelectedItem is null) throw new InvalidOperationException("No se seleccionó la cola T150 de ensayo.");
    }
}
