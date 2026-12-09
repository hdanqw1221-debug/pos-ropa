using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PosRopa.Domain;

namespace PosRopa.Desktop;

/// <summary>Resultado capturado en el diálogo de descuento con o sin autorización de supervisor.</summary>
public sealed record DiscountModalResult(
    bool IsPercent,
    decimal FixedAmount,
    int BasisPoints,
    string SupervisorUsername,
    string SupervisorPassword,
    string Reason,
    bool UsedSupervisorCredentials);

/// <summary>Diálogos modales coherentes con el sistema visual de POS Ropa.</summary>
public static class UiDialogs
{
    public static bool Confirm(Window? owner, string title, string message, string confirmText = "Confirmar", string cancelText = "Cancelar")
    {
        var accepted = false;
        var window = BaseDialog(owner, title, 460);
        var stack = new StackPanel { Margin = new Thickness(24) };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = InkBrush() });
        stack.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), Margin = new Thickness(0, 12, 0, 22), LineHeight = 20 });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var cancel = SecondaryButton(cancelText, () => { accepted = false; window.DialogResult = false; });
        var confirm = PrimaryButton(confirmText, () => { accepted = true; window.DialogResult = true; });
        cancel.Margin = new Thickness(0, 0, 10, 0);
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        stack.Children.Add(buttons);
        window.Content = stack;
        window.ShowDialog();
        return accepted;
    }

    public static string? PromptReason(Window? owner, string title, string description, string placeholder = "", bool required = true, string confirmText = "Continuar")
    {
        string? value = null;
        var window = BaseDialog(owner, title, 480);
        var stack = new StackPanel { Margin = new Thickness(24) };
        stack.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = InkBrush() });
        stack.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), Margin = new Thickness(0, 8, 0, 14) });
        var input = new TextBox { MaxLength = 200, Text = placeholder };
        var error = new TextBlock { Foreground = DangerBrush(), FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        stack.Children.Add(input);
        stack.Children.Add(error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = SecondaryButton("Cancelar", () => window.DialogResult = false);
        cancel.Margin = new Thickness(0, 0, 10, 0);
        var accept = PrimaryButton(confirmText, () =>
        {
            var clean = input.Text.Trim();
            if (required && clean.Length == 0)
            {
                error.Text = "Escribe el motivo obligatorio para continuar.";
                error.Visibility = Visibility.Visible;
                input.Focus();
                return;
            }
            value = clean;
            window.DialogResult = true;
        });
        buttons.Children.Add(cancel);
        buttons.Children.Add(accept);
        stack.Children.Add(buttons);
        window.Content = stack;
        window.Loaded += (_, _) => { input.Focus(); input.SelectAll(); };
        window.ShowDialog();
        return value;
    }

    public static Guid? PromptLocationPicker(Window? owner, IReadOnlyList<UiLocation> locations, Guid currentId)
    {
        Guid? chosen = null;
        var window = BaseDialog(owner, "Ubicación de salida de la terminal", 460);
        var stack = new StackPanel { Margin = new Thickness(24) };
        stack.Children.Add(new TextBlock { Text = "Ubicación de salida asignada", FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = InkBrush() });
        stack.Children.Add(new TextBlock { Text = "Las ventas de esta terminal descontarán inventario vendible de esta ubicación. El cambio queda auditado.", TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), Margin = new Thickness(0, 8, 0, 14) });
        var combo = new ComboBox { ItemsSource = locations, DisplayMemberPath = nameof(UiLocation.Name), SelectedValuePath = nameof(UiLocation.Id), SelectedValue = currentId };
        stack.Children.Add(combo);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        var cancel = SecondaryButton("Cancelar", () => window.DialogResult = false);
        cancel.Margin = new Thickness(0, 0, 10, 0);
        var save = PrimaryButton("Guardar ubicación", () =>
        {
            if (combo.SelectedValue is Guid id) { chosen = id; window.DialogResult = true; }
        });
        buttons.Children.Add(cancel); buttons.Children.Add(save);
        stack.Children.Add(buttons);
        window.Content = stack;
        window.ShowDialog();
        return chosen;
    }

    public static DiscountModalResult? PromptDiscount(Window? owner, bool hasDiscountPermission, int policyMaxBasisPoints,
        decimal subtotalAmount, decimal currentFixed, int currentBasisPoints, string currency, int scale, string country)
    {
        DiscountModalResult? result = null;
        var window = BaseDialog(owner, "Descuento de venta", 520);
        var stack = new StackPanel { Margin = new Thickness(24) };
        stack.Children.Add(new TextBlock { Text = "Descuento de la venta", FontSize = 19, FontWeight = FontWeights.SemiBold, Foreground = InkBrush() });
        var maxPct = (policyMaxBasisPoints / 100m).ToString("0.##", CultureInfo.InvariantCulture);
        stack.Children.Add(new TextBlock
        {
            Text = $"Subtotal actual: {PosFormatting.Money(subtotalAmount, currency, scale, country)} · Tope estándar sin autorización: {maxPct}%.",
            TextWrapping = TextWrapping.Wrap, Foreground = MutedBrush(), Margin = new Thickness(0, 6, 0, 14)
        });
        var modePercent = new RadioButton { Content = "Porcentaje (%)", IsChecked = currentBasisPoints > 0 || currentFixed == 0, GroupName = "DiscMode", Margin = new Thickness(0, 0, 18, 0) };
        var modeFixed = new RadioButton { Content = "Importe fijo", IsChecked = currentFixed > 0 && currentBasisPoints == 0, GroupName = "DiscMode" };
        var modes = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        modes.Children.Add(modePercent); modes.Children.Add(modeFixed);
        stack.Children.Add(modes);

        var valueBox = new TextBox
        {
            Text = currentBasisPoints > 0 ? (currentBasisPoints / 100m).ToString(CultureInfo.InvariantCulture)
                : currentFixed > 0 ? PosFormatting.EditableAmount(currentFixed, scale) : "0"
        };
        stack.Children.Add(new TextBlock { Text = "Valor del descuento (0 para quitar descuento)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4) });
        stack.Children.Add(valueBox);

        var supervisorPanel = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(255, 247, 237)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(253, 186, 116)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14),
            Margin = new Thickness(0, 14, 0, 0)
        };
        var supStack = new StackPanel();
        supStack.Children.Add(new TextBlock { Text = "Autorización de supervisor (no guarda contraseña)", FontWeight = FontWeights.SemiBold, Foreground = ColorBrush(154, 52, 18) });
        supStack.Children.Add(new TextBlock { Text = "Requerida si tu rol no aplica descuentos o si supera el tope de la política.", TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = MutedBrush(), Margin = new Thickness(0, 4, 0, 10) });
        var supUser = new TextBox { MaxLength = 40 };
        var supPass = new PasswordBox { MaxLength = 128 };
        var supReason = new TextBox { MaxLength = 200 };
        supStack.Children.Add(Label("Usuario supervisor")); supStack.Children.Add(supUser);
        supStack.Children.Add(Label("Contraseña supervisor")); supStack.Children.Add(supPass);
        supStack.Children.Add(Label("Motivo del descuento")); supStack.Children.Add(supReason);
        supervisorPanel.Child = supStack;

        void UpdateSupervisorVisibility()
        {
            var isPct = modePercent.IsChecked == true;
            decimal.TryParse(valueBox.Text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var num);
            var effectiveBp = isPct ? num * 100m : (subtotalAmount > 0 ? num / subtotalAmount * 10000m : 0m);
            var needs = num > 0 && (!hasDiscountPermission || effectiveBp > policyMaxBasisPoints);
            supervisorPanel.Visibility = needs ? Visibility.Visible : Visibility.Collapsed;
        }
        valueBox.TextChanged += (_, _) => UpdateSupervisorVisibility();
        modePercent.Checked += (_, _) => UpdateSupervisorVisibility();
        modeFixed.Checked += (_, _) => UpdateSupervisorVisibility();
        UpdateSupervisorVisibility();
        stack.Children.Add(supervisorPanel);

        var error = new TextBlock { Foreground = DangerBrush(), FontSize = 12, Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        stack.Children.Add(error);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        var clear = SecondaryButton("Quitar descuento", () =>
        {
            result = new(true, 0m, 0, "", "", "", false);
            window.DialogResult = true;
        });
        clear.Margin = new Thickness(0, 0, 10, 0);
        var cancel = SecondaryButton("Cancelar", () => window.DialogResult = false);
        cancel.Margin = new Thickness(0, 0, 10, 0);
        var apply = PrimaryButton("Aplicar descuento", () =>
        {
            try
            {
                var amount = PosFormatting.ParseNonNegativeAmount(valueBox.Text, "descuento");
                var isPct = modePercent.IsChecked == true;
                int bp = 0; decimal fixedVal = 0m;
                if (isPct)
                {
                    if (amount > 100m || amount * 100m != decimal.Truncate(amount * 100m))
                        throw new PosException("discount", "El porcentaje debe estar entre 0 y 100 con hasta dos decimales.");
                    bp = checked((int)(amount * 100m));
                }
                else fixedVal = amount;

                var needsAuth = (bp > 0 || fixedVal > 0m) && supervisorPanel.Visibility == Visibility.Visible;
                if (needsAuth)
                {
                    if (string.IsNullOrWhiteSpace(supUser.Text) || string.IsNullOrWhiteSpace(supPass.Password) || string.IsNullOrWhiteSpace(supReason.Text))
                        throw new PosException("discount_approval", "Completa usuario, contraseña de supervisor y motivo del descuento.");
                }
                result = new(isPct, fixedVal, bp, supUser.Text.Trim(), supPass.Password, supReason.Text.Trim(), needsAuth);
                supPass.Clear();
                window.DialogResult = true;
            }
            catch (PosException ex)
            {
                error.Text = ex.Message;
                error.Visibility = Visibility.Visible;
            }
        });
        buttons.Children.Add(clear); buttons.Children.Add(cancel); buttons.Children.Add(apply);
        stack.Children.Add(buttons);
        window.Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = stack };
        window.ShowDialog();
        supPass.Clear();
        return result;
    }

    public static Button PrimaryButton(string content, Action onClick)
    {
        var button = new Button { Content = content };
        button.Click += (_, _) => onClick();
        return button;
    }

    public static Button SecondaryButton(string content, Action onClick)
    {
        var button = new Button { Content = content };
        if (System.Windows.Application.Current?.TryFindResource("Secondary") is Style style) button.Style = style;
        button.Click += (_, _) => onClick();
        return button;
    }

    private static Window BaseDialog(Window? owner, string title, double width) => new()
    {
        Title = title,
        Owner = owner,
        Width = width,
        SizeToContent = SizeToContent.Height,
        MaxHeight = 680,
        ResizeMode = ResizeMode.NoResize,
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
        Background = new SolidColorBrush(Color.FromRgb(255, 255, 255))
    };

    private static TextBlock Label(string text) => new() { Text = text, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 6, 0, 4), Foreground = InkBrush() };
    private static SolidColorBrush InkBrush() => new(Color.FromRgb(24, 48, 68));
    private static SolidColorBrush MutedBrush() => new(Color.FromRgb(100, 117, 139));
    private static SolidColorBrush DangerBrush() => new(Color.FromRgb(185, 28, 28));
    private static SolidColorBrush ColorBrush(byte r, byte g, byte b) => new(Color.FromRgb(r, g, b));
}
