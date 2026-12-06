using System.Diagnostics;
using System.Net.NetworkInformation;

namespace NetSonar.Core.Diagnostica;

/// <summary>Il risultato di una serie di ping, riassunto.</summary>
public sealed class MisuraLatenza
{
    public int Inviati { get; init; }
    public int Ricevuti { get; init; }
    public double Minima { get; init; }
    public double Media { get; init; }
    public double Massima { get; init; }
    /// <summary>Variazione media fra un campione e il successivo. È la regolarità della linea.</summary>
    public double Jitter { get; init; }
    public double PersiPerCento => Inviati == 0 ? 0 : (Inviati - Ricevuti) * 100.0 / Inviati;
    public List<double> Campioni { get; init; } = new();
}

/// <summary>Voto assegnato a un aspetto della connessione.</summary>
public sealed record Voto(string Lettera, string Giudizio, string Spiegazione)
{
    /// <summary>Da 0 a 100, per disegnare barre e indicatori.</summary>
    public int Punteggio => Lettera switch
    {
        "A+" => 100, "A" => 90, "B" => 75, "C" => 55, "D" => 35, _ => 15
    };
}

/// <summary>Il referto completo sulla qualità della connessione.</summary>
public sealed class RefertoQualita
{
    public MisuraLatenza? Riposo { get; set; }
    public MisuraLatenza? SottoCarico { get; set; }
    public double MbitAlSecondo { get; set; }
    public string Bersaglio { get; set; } = "";
    public bool CaricoRiuscito { get; set; }
    public string? Avvertenza { get; set; }

    /// <summary>Di quanto peggiora la latenza quando la linea è piena.</summary>
    public double AumentoSottoCarico =>
        Riposo is null || SottoCarico is null ? 0 : Math.Max(0, SottoCarico.Media - Riposo.Media);

    public Voto VotoBufferbloat => AumentoSottoCarico switch
    {
        <= 5 => new("A+", "Eccellente",
            "La latenza non si muove nemmeno con la linea piena. È la condizione ideale: "
            + "puoi scaricare mentre giochi senza accorgertene."),
        <= 30 => new("A", "Molto buona",
            "La latenza sale di poco sotto carico. Un download in corso non rovina la partita."),
        <= 60 => new("B", "Buona",
            "Un aumento percepibile ma tollerabile. In gioco si nota solo se qualcuno scarica molto."),
        <= 200 => new("C", "Mediocre",
            "Sotto carico la connessione diventa scattosa. Chi gioca mentre qualcun altro "
            + "scarica se ne accorge subito."),
        <= 400 => new("D", "Scarsa",
            "La latenza esplode appena la linea si riempie. È il classico bufferbloat: "
            + "il router accumula troppi pacchetti in coda."),
        _ => new("F", "Grave",
            "Con la linea piena la connessione diventa inutilizzabile per giocare o parlare. "
            + "Il router ha bisogno di una gestione delle code (SQM), oppure va sostituito.")
    };

    public Voto VotoJitter => (Riposo?.Jitter ?? 999) switch
    {
        <= 1 => new("A+", "Eccellente",
            "I pacchetti arrivano a intervalli regolarissimi. È cio' che conta di più "
            + "nei giochi competitivi, più della velocità."),
        <= 3 => new("A", "Molto buono", "Ritmo molto regolare, adatto a qualsiasi gioco."),
        <= 8 => new("B", "Buono", "Qualche irregolarita', normalmente impercettibile."),
        <= 20 => new("C", "Mediocre",
            "Irregolarita' avvertibile: nei giochi veloci si traduce in movimenti a scatti."),
        <= 50 => new("D", "Scarso", "Linea molto irregolare. Comune sul Wi-Fi disturbato."),
        _ => new("F", "Grave", "Ritmo dei pacchetti fortemente instabile.")
    };

    public Voto VotoPerdita => (Riposo?.PersiPerCento ?? 100) switch
    {
        0 => new("A+", "Nessuna perdita",
            "Non si è perso un solo pacchetto. È quello che deve succedere su una linea sana."),
        < 0.5 => new("A", "Trascurabile", "Qualche pacchetto perso, entro la normalita'."),
        < 2 => new("B", "Lieve",
            "Una perdita percepibile: nei giochi si traduce in qualche scatto isolato."),
        < 5 => new("C", "Problematica",
            "Perdita consistente. Va cercata la causa: cavo, Wi-Fi disturbato o linea sofferente."),
        < 10 => new("D", "Seria", "La connessione perde troppi pacchetti per giocare bene."),
        _ => new("F", "Grave", "Perdita gravissima: la linea ha un guasto o un'interferenza seria.")
    };

    /// <summary>Il voto complessivo è il peggiore dei tre: una catena vale il suo anello più debole.</summary>
    public Voto VotoComplessivo
    {
        get
        {
            var voti = new[] { VotoBufferbloat, VotoJitter, VotoPerdita };
            return voti.OrderBy(v => v.Punteggio).First();
        }
    }
}

/// <summary>
/// Misura la qualità reale della connessione. Non modifica nulla e non richiede
/// privilegi: è pura osservazione.
///
/// La misura che conta davvero non è la velocità ma quanto peggiora la latenza
/// quando la linea è piena. Una connessione da un gigabit che sotto carico passa
/// da 10 a 300 millisecondi è peggiore, per giocare, di una da cento megabit che
/// resta a 12.
/// </summary>
public static class AnalisiQualita
{
    private static readonly string[] Bersagli = { "1.1.1.1", "8.8.8.8", "9.9.9.9" };

    /// <summary>Indirizzi usati per riempire la linea durante la prova sotto carico.</summary>
    private static readonly string[] SorgentiCarico =
    {
        "https://speed.cloudflare.com/__down?bytes=10000000",
        "https://speed.cloudflare.com/__down?bytes=10000000",
        "https://speed.cloudflare.com/__down?bytes=10000000",
        "https://speed.cloudflare.com/__down?bytes=10000000",
    };

    public static async Task<RefertoQualita> EseguiAsync(
        bool includiTestSottoCarico = true,
        IProgress<string>? avanzamento = null,
        CancellationToken ct = default)
    {
        var referto = new RefertoQualita();

        // ---- 1. bersaglio raggiungibile ----
        string? bersaglio = null;
        foreach (var b in Bersagli)
        {
            if (await RispondeAsync(b, ct)) { bersaglio = b; break; }
        }
        if (bersaglio is null)
        {
            referto.Avvertenza = "Nessun bersaglio risponde al ping: non posso misurare la qualità. "
                               + "Potrebbe essere un firewall a bloccare l'ICMP.";
            return referto;
        }
        referto.Bersaglio = bersaglio;

        // ---- 2. latenza a riposo ----
        avanzamento?.Report("Misuro la latenza a riposo…");
        referto.Riposo = await MisuraAsync(bersaglio, 40, 120, ct);

        if (!includiTestSottoCarico) return referto;

        // ---- 3. latenza con la linea piena ----
        avanzamento?.Report("Riempio la linea e rimisuro…");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        long byteScaricati = 0;
        var cronometro = Stopwatch.StartNew();

        var carichi = SorgentiCarico
            .Select(u => ScaricaFinoAStopAsync(u, n => Interlocked.Add(ref byteScaricati, n), cts.Token))
            .ToArray();

        // Do' tempo al traffico di salire prima di misurare.
        await Task.Delay(2500, ct);
        cronometro.Restart();
        Interlocked.Exchange(ref byteScaricati, 0);

        referto.SottoCarico = await MisuraAsync(bersaglio, 25, 120, ct);

        double secondi = cronometro.Elapsed.TotalSeconds;
        long totale = Interlocked.Read(ref byteScaricati);
        referto.MbitAlSecondo = secondi > 0 ? totale * 8.0 / secondi / 1_000_000.0 : 0;

        cts.Cancel();
        try { await Task.WhenAll(carichi); } catch { }

        // Se non è passato traffico significativo, il confronto non vale nulla e va detto.
        referto.CaricoRiuscito = referto.MbitAlSecondo >= 5;
        if (!referto.CaricoRiuscito)
        {
            referto.Avvertenza = "Non sono riuscito a riempire la linea a sufficienza: "
                               + "il voto sotto carico non è attendibile. "
                               + "Può dipendere da un proxy, da un filtro o dai server di prova.";
        }

        return referto;
    }

    // ------------------------------------------------------------------

    private static async Task<bool> RispondeAsync(string bersaglio, CancellationToken ct)
    {
        for (int i = 0; i < 2; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var p = new Ping();
                var r = await p.SendPingAsync(bersaglio, 1500);
                if (r.Status == IPStatus.Success) return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>Serie di ping con intervallo costante, per misurare anche il jitter.</summary>
    private static async Task<MisuraLatenza> MisuraAsync(
        string bersaglio, int campioni, int intervalloMs, CancellationToken ct)
    {
        var tempi = new List<double>(campioni);
        int ricevuti = 0;

        for (int i = 0; i < campioni; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var p = new Ping();
                var r = await p.SendPingAsync(bersaglio, 1500);
                if (r.Status == IPStatus.Success)
                {
                    ricevuti++;
                    tempi.Add(r.RoundtripTime);
                }
            }
            catch { }

            if (i < campioni - 1) await Task.Delay(intervalloMs, ct);
        }

        double jitter = 0;
        if (tempi.Count > 1)
        {
            double somma = 0;
            for (int i = 1; i < tempi.Count; i++) somma += Math.Abs(tempi[i] - tempi[i - 1]);
            jitter = somma / (tempi.Count - 1);
        }

        return new MisuraLatenza
        {
            Inviati = campioni,
            Ricevuti = ricevuti,
            Minima = tempi.Count > 0 ? tempi.Min() : 0,
            Media = tempi.Count > 0 ? tempi.Average() : 0,
            Massima = tempi.Count > 0 ? tempi.Max() : 0,
            Jitter = jitter,
            Campioni = tempi,
        };
    }

    /// <summary>
    /// Scarica in continuo dalla sorgente indicata finché non viene fermato,
    /// scartando i byte: servono solo a occupare la linea.
    /// </summary>
    private static async Task ScaricaFinoAStopAsync(
        string url, Action<long> contatore, CancellationToken ct)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"NetSonar/{Identita.Versione}");

        var buffer = new byte[64 * 1024];

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var risposta = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!risposta.IsSuccessStatusCode) { await Task.Delay(500, ct); continue; }

                await using var flusso = await risposta.Content.ReadAsStreamAsync(ct);
                int letti;
                while ((letti = await flusso.ReadAsync(buffer, ct)) > 0)
                {
                    contatore(letti);
                    if (ct.IsCancellationRequested) return;
                }
            }
            catch (OperationCanceledException) { return; }
            catch { try { await Task.Delay(400, ct); } catch { return; } }
        }
    }
}
