namespace NetSonar.Core;

/// <summary>Quanto è rischioso applicare una correzione.</summary>
public enum Rischio
{
    /// <summary>Reversibile all'istante, nessun effetto collaterale noto.</summary>
    Nullo,
    /// <summary>Reversibile, può richiedere il riavvio della scheda.</summary>
    Basso,
    /// <summary>Tocca il comportamento del sistema; reversibile ma da capire.</summary>
    Medio,
    /// <summary>Può avere effetti indesiderati su alcune configurazioni.</summary>
    Alto
}

/// <summary>Esito dell'analisi di un singolo rilevatore.</summary>
public enum Esito
{
    /// <summary>Il valore è già quello giusto: non c'è niente da fare.</summary>
    Ottimale,
    /// <summary>C'è un margine di miglioramento.</summary>
    DaMigliorare,
    /// <summary>Configurazione sbagliata che causa problemi concreti.</summary>
    Problema,
    /// <summary>Non si applica a questo PC: proprietà assente, hardware diverso.</summary>
    NonApplicabile,
    /// <summary>Solo informativo: misura qualcosa, non propone correzioni.</summary>
    Informativo,
    /// <summary>L'analisi non è riuscita.</summary>
    Errore
}

/// <summary>Il risultato dell'analisi di un rilevatore.</summary>
public sealed class Referto
{
    public required string Id { get; init; }
    public required string Nome { get; init; }
    public required string Categoria { get; init; }
    public Esito Esito { get; set; } = Esito.Informativo;

    /// <summary>Come sta adesso, in forma leggibile.</summary>
    public string ValoreAttuale { get; set; } = "";
    /// <summary>Come dovrebbe stare. Vuoto se il rilevatore non propone nulla.</summary>
    public string ValoreConsigliato { get; set; } = "";

    /// <summary>Una riga che dice cosa è stato trovato.</summary>
    public string Sintesi { get; set; } = "";
    /// <summary>Perché conta, in linguaggio comprensibile. È il testo dell'aiuto in-app.</summary>
    public string Spiegazione { get; set; } = "";
    /// <summary>Cosa cambia concretamente giocando, se si applica.</summary>
    public string Beneficio { get; set; } = "";

    public Rischio Rischio { get; set; } = Rischio.Basso;
    public bool RichiedeAdmin { get; set; } = true;
    public bool RichiedeRiavvioPc { get; set; }
    public bool RichiedeRiavvioScheda { get; set; }

    /// <summary>Vero se il problema va segnalato ma il programma non può correggerlo (un cavo rovinato, per esempio).</summary>
    public bool SoloSegnalazione { get; set; }

    /// <summary>
    /// Vero per una scelta possibile che non corregge un difetto: si propone, ma non
    /// conta fra le cose da sistemare e non viene selezionata da sola.
    /// </summary>
    public bool Facoltativa { get; set; }

    /// <summary>Vero se esiste una correzione applicabile per questo referto.</summary>
    public bool Correggibile => !SoloSegnalazione
        && (Facoltativa || Esito is Esito.DaMigliorare or Esito.Problema);

    /// <summary>Valore grezzo attuale, salvato per il ripristino.</summary>
    public string? ValoreGrezzoOriginale { get; set; }

    /// <summary>Dettagli tecnici aggiuntivi mostrati su richiesta.</summary>
    public List<string> Dettagli { get; } = new();

    /// <summary>Motivo per cui il rilevatore si è dichiarato non applicabile.</summary>
    public string? MotivoNonApplicabile { get; set; }

    public override string ToString() => $"[{Esito}] {Nome}: {ValoreAttuale}";
}

/// <summary>Esito di un tentativo di applicazione o ripristino.</summary>
public sealed class EsitoOperazione
{
    public required string RilevatoreId { get; init; }
    public bool Riuscita { get; init; }
    public string Messaggio { get; init; } = "";
    public string? Errore { get; init; }

    public static EsitoOperazione Ok(string id, string messaggio) =>
        new() { RilevatoreId = id, Riuscita = true, Messaggio = messaggio };

    public static EsitoOperazione Fallita(string id, string errore) =>
        new() { RilevatoreId = id, Riuscita = false, Errore = errore, Messaggio = "Non riuscita" };
}

/// <summary>Una voce salvata nel punto di ripristino.</summary>
public sealed class VoceRipristino
{
    public required string RilevatoreId { get; init; }
    public required string Nome { get; init; }
    public required string ValoreOriginale { get; init; }
    public string ValoreApplicato { get; init; } = "";
    public DateTime Momento { get; init; } = DateTime.Now;
}

/// <summary>Il punto di ripristino completo di una sessione di modifiche.</summary>
public sealed class PuntoRipristino
{
    /// <summary>
    /// "1" = salvato dalla 0.2, che per l'MTU registrava sempre 1500 anche quando la
    /// scheda era già a un altro valore. "2" = dalla 0.3 in poi, valori affidabili.
    /// I file vecchi riportano la propria versione scritta dentro: il predefinito vale solo per i nuovi.
    /// </summary>
    public string Versione { get; init; } = "2";
    public DateTime Creato { get; init; } = DateTime.Now;
    public string NomePc { get; init; } = Environment.MachineName;
    public string SchedaRete { get; set; } = "";

    /// <summary>GUID della scheda: la ritrova anche se nel frattempo è stata rinominata.</summary>
    public string SchedaGuid { get; set; } = "";

    public List<VoceRipristino> Voci { get; init; } = new();

    /// <summary>Vero per i punti salvati dalla 0.2, il cui valore MTU non è attendibile.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool DaVersioneVecchia => Versione == "1";
}
