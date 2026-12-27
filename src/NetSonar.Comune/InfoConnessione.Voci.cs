namespace NetSonar.Core;

/// <summary>Una voce del pannello: etichetta chiara, valore, e una riga che spiega cos'è.</summary>
public sealed record Voce(string Etichetta, string Valore, string Spiegazione, bool Evidenzia = false)
{
    public bool Vuoto => string.IsNullOrWhiteSpace(Valore) || Valore == "—";
}

/// <summary>Un gruppo di voci, come appare nel pannello.</summary>
public sealed class Gruppo
{
    public required string Titolo { get; init; }
    public required string Sottotitolo { get; init; }
    public List<Voce> Voci { get; } = new();
}

public static partial class InfoConnessione
{
    /// <summary>Riconosce i DNS pubblici più diffusi, così l'utente sa cosa sta usando.</summary>
    public static string RiconosciDns(string indirizzo) => indirizzo switch
    {
        "1.1.1.1" or "1.0.0.1" => "Cloudflare",
        "8.8.8.8" or "8.8.4.4" => "Google",
        "9.9.9.9" or "149.112.112.112" => "Quad9",
        "208.67.222.222" or "208.67.220.220" => "OpenDNS",
        "76.76.2.0" or "76.76.10.0" => "Control D",
        "94.140.14.14" or "94.140.15.15" => "AdGuard",
        _ when indirizzo.StartsWith("192.168.") || indirizzo.StartsWith("10.")
            || indirizzo.StartsWith("172.") => "il tuo router",
        _ => ""
    };
}
