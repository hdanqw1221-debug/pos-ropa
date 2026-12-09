namespace PosRopa.Infrastructure;

/// <summary>Consume una trama HID únicamente después de reconocer un prefijo ajeno a un importe monetario.</summary>
/// <remarks>No distingue dispositivos ni usa velocidad de escritura. Un prefijo numérico requiere foco explícito en Ventas.</remarks>
public sealed class ScannerPrefixGuard(string prefix)
{
    private readonly string _prefix = prefix ?? "";
    private string _candidate = "";
    private bool _capturing;
    public bool IsEnabled => IsVerifiablePrefix(_prefix);
    public bool IsCapturing => _capturing;
    public static bool IsVerifiablePrefix(string? value) => !string.IsNullOrEmpty(value) &&
        !char.IsDigit(value[0]) && !char.IsWhiteSpace(value[0]) && !char.IsControl(value[0]) && value[0] is not ('.' or ',' or '+' or '-');

    /// <summary>Devuelve texto que debe reponerse si una escritura manual no completa el prefijo.</summary>
    public ScannerTextDecision Text(string text)
    {
        if (!IsEnabled || string.IsNullOrEmpty(text)) return new(false, "");
        var replay = new System.Text.StringBuilder(); var handled = false;
        foreach (var character in text)
        {
            if (_capturing) { handled = true; continue; }
            if (character == _prefix[_candidate.Length])
            {
                _candidate += character; handled = true;
                if (_candidate.Length == _prefix.Length) { _candidate = ""; _capturing = true; }
            }
            else
            {
                replay.Append(_candidate).Append(character);
                handled |= _candidate.Length > 0;
                _candidate = "";
            }
        }
        return new(handled, handled ? replay.ToString() : "");
    }

    /// <summary>Enter o Tab termina la captura. Una candidatura incompleta se conserva como escritura manual.</summary>
    public ScannerTextDecision Suffix()
    {
        var result = new ScannerTextDecision(_capturing, _candidate);
        _capturing = false; _candidate = "";
        return result;
    }
}

public readonly record struct ScannerTextDecision(bool Handled, string ReplayText);
