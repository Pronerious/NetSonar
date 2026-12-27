namespace NetSonar.Core;

/// <summary>
/// L'identità del programma in un posto solo: finestra, informazioni sull'eseguibile,
/// intestazione della guida e referti esportati leggono tutti da qui.
/// </summary>
public static class Identita
{
    public const string Nome = "NetSonar";

    public const string Sottotitolo = "Analizza, spiega, configura";

    public const string Autore = "Pr0n3";

    /// <summary>
    /// Letta dall'assembly, che la prende da src\Directory.Build.props: è l'unico posto
    /// in cui si cambia. Due cifre (0.3) oppure tre se la terza non è zero (0.3.1).
    /// </summary>
    public static string Versione { get; } = LeggiVersione();

    private static string LeggiVersione()
    {
        var v = typeof(Identita).Assembly.GetName().Version;
        if (v is null) return "?";
        return v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}";
    }

    /// <summary>
    /// Perché si chiama così: il sonar emette impulsi di dimensione crescente e
    /// ascolta cosa torna. È esattamente il modo in cui il programma trova l'MTU
    /// reale invece di darlo per scontato.
    /// </summary>
    public const string SpiegazioneNome =
        "Il sonar manda impulsi e ascolta l'eco per capire cosa c'è davanti. "
        + "NetSonar fa lo stesso con la tua connessione: invece di applicare valori "
        + "imparati a memoria, manda sonde di dimensione crescente e misura cosa "
        + "torna indietro. Poi corregge solo cio' che ha davvero misurato.";

    public const string Descrizione =
        "Assistente di connessione: analizza la rete del PC, spiega in italiano "
        + "comprensibile cosa ha trovato e applica solo le correzioni che servono "
        + "davvero a questa macchina.";

    /// <summary>Riga di firma mostrata nell'interfaccia e in fondo ai referti.</summary>
    public static string Firma => $"{Nome} {Versione} — di {Autore}";

    /// <summary>Intestazione completa per i referti esportati.</summary>
    public static string Intestazione => $"{Nome} · {Sottotitolo} · di {Autore}";
}
