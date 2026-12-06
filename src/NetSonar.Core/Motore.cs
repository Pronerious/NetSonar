using System.Text.Json;
using NetSonar.Core.Rilevatori;

namespace NetSonar.Core;

/// <summary>
/// Mette insieme i rilevatori, li esegue e coordina applicazione e ripristino.
/// L'interfaccia grafica parla solo con questa classe.
/// </summary>
public sealed class Motore
{
    /// <summary>Id della voce di ripristino che conserva indirizzo IP e DNS.</summary>
    public const string IdConfigurazioneIp = "rete.configurazione-ip";

    private readonly List<IRilevatore> _rilevatori = new();

    public IReadOnlyList<IRilevatore> Rilevatori => _rilevatori;
    public Contesto? Contesto { get; private set; }

    /// <summary>
    /// Analizza la macchina e costruisce l'elenco dei controlli applicabili.
    /// Non modifica niente e non richiede privilegi.
    /// </summary>
    public async Task<List<Referto>> AnalizzaAsync(
        Scheda? scheda = null,
        IProgress<string>? avanzamento = null,
        CancellationToken ct = default)
    {
        var ctx = await Contesto.CreaAsync(scheda, avanzamento, ct);
        if (ctx is null)
            throw new InvalidOperationException(
                "Nessuna scheda di rete attiva con un indirizzo IP. Controlla il cavo o il Wi-Fi.");

        Contesto = ctx;
        _rilevatori.Clear();
        _rilevatori.AddRange(CreaRilevatori(ctx));

        var referti = new List<Referto>();
        foreach (var r in _rilevatori)
        {
            ct.ThrowIfCancellationRequested();
            avanzamento?.Report($"Controllo: {r.Nome}");
            try { referti.Add(await r.AnalizzaAsync(ctx, ct)); }
            catch (Exception ex)
            {
                referti.Add(new Referto
                {
                    Id = r.Id, Nome = r.Nome, Categoria = r.Categoria,
                    Esito = Esito.Errore, ValoreAttuale = "?",
                    Sintesi = $"Controllo non riuscito: {ex.Message}"
                });
            }
        }

        return referti;
    }

    /// <summary>I controlli per questa scheda: quelli sempre presenti più quelli che il driver rende possibili.</summary>
    private static List<IRilevatore> CreaRilevatori(Contesto ctx)
    {
        var elenco = new List<IRilevatore>
        {
            new RilevatoreMtu(),
            new RilevatoreLimitatoreRete(),
            new RilevatoreNagle(),
            new RilevatoreGestioneEnergeticaScheda(),
            new RilevatoreDeliveryOptimization(),
        };

        // Controlli che esistono solo se il driver espone la proprietà corrispondente:
        // è qui che il programma si adatta alla scheda che ha davanti.
        elenco.AddRange(RilevatoreProprietaScheda.Crea(ctx));
        return elenco;
    }

    /// <summary>
    /// Applica le correzioni scelte, dopo aver salvato un punto di ripristino
    /// con i valori attuali. Il punto di ripristino viene scritto PRIMA di
    /// qualunque modifica: se il programma venisse chiuso a metà, si può tornare indietro.
    /// </summary>
    public async Task<(List<EsitoOperazione> esiti, string percorsoRipristino)> ApplicaAsync(
        IEnumerable<Referto> daApplicare,
        string cartellaRipristini,
        IProgress<string>? avanzamento = null,
        CancellationToken ct = default)
    {
        if (Contesto is null) throw new InvalidOperationException("Serve prima l'analisi.");
        if (!Sistema.SiamoAmministratori)
            throw new UnauthorizedAccessException(
                "Per applicare le correzioni servono i privilegi di amministratore.");

        var scelti = daApplicare.Where(r => r.Correggibile).ToList();
        if (scelti.Count == 0) return (new List<EsitoOperazione>(), "");

        // 1. Punto di ripristino, prima di toccare qualsiasi cosa.
        var punto = new PuntoRipristino { SchedaRete = Contesto.Scheda.Nome, SchedaGuid = Contesto.Scheda.Guid };
        foreach (var r in scelti)
            punto.Voci.Add(new VoceRipristino
            {
                RilevatoreId = r.Id,
                Nome = r.Nome,
                ValoreOriginale = r.ValoreGrezzoOriginale ?? "",
                ValoreApplicato = r.ValoreConsigliato,
            });

        string percorso = await SalvaAsync(punto, cartellaRipristini, ct);
        avanzamento?.Report($"Punto di ripristino salvato: {Path.GetFileName(percorso)}");

        // 2. Applicazione.
        var esiti = new List<EsitoOperazione>();
        bool serveRiavvioScheda = false;

        foreach (var referto in scelti)
        {
            ct.ThrowIfCancellationRequested();
            var rilevatore = _rilevatori.FirstOrDefault(x => x.Id == referto.Id);
            if (rilevatore is null)
            {
                esiti.Add(EsitoOperazione.Fallita(referto.Id, "Controllo non trovato."));
                continue;
            }

            avanzamento?.Report($"Applico: {rilevatore.Nome}");
            try
            {
                var e = await rilevatore.ApplicaAsync(Contesto, ct);
                esiti.Add(e);
                if (e.Riuscita && referto.RichiedeRiavvioScheda) serveRiavvioScheda = true;
            }
            catch (Exception ex)
            {
                esiti.Add(EsitoOperazione.Fallita(referto.Id, ex.Message));
            }
        }

        // 3. Un solo riavvio della scheda alla fine, non uno per modifica.
        if (serveRiavvioScheda)
        {
            avanzamento?.Report("Riavvio la scheda di rete: la connessione cadrà per qualche secondo…");
            await Contesto.Scheda.RiavviaAsync();
            await AttendiSchedaAsync(Contesto.Scheda, avanzamento, ct);
        }

        return (esiti, percorso);
    }

    // ------------------------------------------------------------------
    // Indirizzo IP e DNS
    // ------------------------------------------------------------------

    /// <summary>
    /// Cambia indirizzo IP e DNS dopo aver salvato quelli attuali in un punto di
    /// ripristino, esattamente come per le correzioni: si torna indietro dalla
    /// stessa sezione Ripristino.
    /// </summary>
    public static async Task<(ConfigurazioneRete.Esito esito, string percorsoRipristino)> ApplicaConfigurazioneIpAsync(
        Scheda scheda,
        ConfigurazioneRete.Richiesta nuova,
        string cartellaRipristini,
        IProgress<string>? avanzamento = null,
        CancellationToken ct = default)
    {
        if (!Sistema.SiamoAmministratori)
            throw new UnauthorizedAccessException("Per cambiare indirizzo IP e DNS servono i privilegi di amministratore.");

        var problemi = ConfigurazioneRete.Verifica(nuova);
        if (problemi.Count > 0)
            return (new ConfigurazioneRete.Esito { Errore = string.Join(" ", problemi) }, "");

        var attuale = ConfigurazioneRete.LeggiAttuale(scheda);
        var punto = new PuntoRipristino { SchedaRete = scheda.Nome, SchedaGuid = scheda.Guid };
        punto.Voci.Add(new VoceRipristino
        {
            RilevatoreId = IdConfigurazioneIp,
            Nome = "Indirizzo IP e DNS",
            ValoreOriginale = JsonSerializer.Serialize(attuale, OpzioniJson),
            ValoreApplicato = ConfigurazioneRete.Descrivi(nuova),
        });

        string percorso = await SalvaAsync(punto, cartellaRipristini, ct);
        avanzamento?.Report("Configurazione attuale salvata. Applico la nuova…");

        var esito = await ConfigurazioneRete.ApplicaAsync(scheda, nuova, ct);
        return (esito, percorso);
    }

    // ------------------------------------------------------------------
    // Ripristino
    // ------------------------------------------------------------------

    /// <summary>Tutti i punti di ripristino salvati, dal più recente. I file illeggibili si saltano.</summary>
    public static List<(string Percorso, PuntoRipristino Punto)> ElencaPuntiRipristino(string cartella)
    {
        var elenco = new List<(string, PuntoRipristino)>();
        if (!Directory.Exists(cartella)) return elenco;

        foreach (var file in Directory.EnumerateFiles(cartella, "ripristino-*.json"))
        {
            try
            {
                var punto = JsonSerializer.Deserialize<PuntoRipristino>(File.ReadAllText(file), OpzioniJson);
                if (punto is not null && punto.Voci.Count > 0) elenco.Add((file, punto));
            }
            catch { /* file rovinato o di un'altra versione: non deve bloccare l'elenco */ }
        }

        return elenco.OrderByDescending(x => x.Item2.Creato).ToList();
    }

    public static async Task<PuntoRipristino> LeggiPuntoAsync(string percorsoFile, CancellationToken ct = default)
    {
        var json = await File.ReadAllTextAsync(percorsoFile, ct);
        return JsonSerializer.Deserialize<PuntoRipristino>(json, OpzioniJson)
               ?? throw new InvalidDataException("Punto di ripristino illeggibile.");
    }

    /// <summary>
    /// Rimette i valori salvati in un punto di ripristino. Non serve aver fatto
    /// l'analisi: la scheda si ritrova dal GUID salvato nel punto.
    /// </summary>
    /// <param name="soloVoci">Gli id da ripristinare; null per tutti.</param>
    public static async Task<List<EsitoOperazione>> RipristinaAsync(
        PuntoRipristino punto,
        IEnumerable<string>? soloVoci = null,
        IProgress<string>? avanzamento = null,
        CancellationToken ct = default)
    {
        if (!Sistema.SiamoAmministratori)
            throw new UnauthorizedAccessException("Per ripristinare i valori servono i privilegi di amministratore.");

        var scelte = soloVoci?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var voci = punto.Voci.Where(v => scelte is null || scelte.Contains(v.RilevatoreId)).ToList();
        var esiti = new List<EsitoOperazione>();
        if (voci.Count == 0) return esiti;

        var scheda = TrovaScheda(punto)
            ?? throw new InvalidOperationException(
                $"La scheda «{punto.SchedaRete}» di questo punto di ripristino non c'è più su questo PC.");

        // Il ripristino non ha bisogno della misura dell'MTU: rimette valori già noti.
        var ctx = await Contesto.CreaAsync(scheda, avanzamento, ct, misuraMtu: false)
                  ?? throw new InvalidOperationException("Scheda di rete non disponibile.");
        var rilevatori = CreaRilevatori(ctx);
        bool serveRiavvioScheda = false;

        foreach (var voce in voci)
        {
            ct.ThrowIfCancellationRequested();
            avanzamento?.Report($"Ripristino: {voce.Nome}");
            try
            {
                if (voce.RilevatoreId == IdConfigurazioneIp)
                {
                    esiti.Add(await RipristinaConfigurazioneIpAsync(scheda, voce, ct));
                    continue;
                }

                var rilevatore = rilevatori.FirstOrDefault(x => x.Id == voce.RilevatoreId);
                if (rilevatore is null)
                {
                    esiti.Add(EsitoOperazione.Fallita(voce.RilevatoreId,
                        "Controllo non più disponibile su questa scheda (driver cambiato?)."));
                    continue;
                }

                var e = await rilevatore.RipristinaAsync(ctx, voce.ValoreOriginale, ct);
                esiti.Add(e);
                if (e.Riuscita && rilevatore is RilevatoreProprietaScheda) serveRiavvioScheda = true;
            }
            catch (Exception ex)
            {
                esiti.Add(EsitoOperazione.Fallita(voce.RilevatoreId, ex.Message));
            }
        }

        if (serveRiavvioScheda)
        {
            avanzamento?.Report("Riavvio la scheda di rete: la connessione cadrà per qualche secondo…");
            await scheda.RiavviaAsync();
            await AttendiSchedaAsync(scheda, avanzamento, ct);
        }

        return esiti;
    }

    private static async Task<EsitoOperazione> RipristinaConfigurazioneIpAsync(
        Scheda scheda, VoceRipristino voce, CancellationToken ct)
    {
        var precedente = JsonSerializer.Deserialize<ConfigurazioneRete.Richiesta>(voce.ValoreOriginale, OpzioniJson);
        if (precedente is null)
            return EsitoOperazione.Fallita(IdConfigurazioneIp, "Configurazione salvata illeggibile.");

        // Niente verifica: è la configurazione che c'era, va rimessa com'era anche se
        // non rispetta i controlli pensati per chi scrive un indirizzo a mano.
        var esito = await ConfigurazioneRete.ApplicaAsync(scheda, precedente, ct, verifica: false);
        return esito.Riuscita
            ? EsitoOperazione.Ok(IdConfigurazioneIp, "Rimessi: " + ConfigurazioneRete.Descrivi(precedente))
            : EsitoOperazione.Fallita(IdConfigurazioneIp, esito.Errore ?? "ripristino non riuscito");
    }

    private static Scheda? TrovaScheda(PuntoRipristino punto)
    {
        var schede = Scheda.Elenca();

        if (!string.IsNullOrEmpty(punto.SchedaGuid))
        {
            var perGuid = schede.FirstOrDefault(s =>
                string.Equals(s.Guid, punto.SchedaGuid, StringComparison.OrdinalIgnoreCase));
            if (perGuid is not null) return perGuid;
        }

        // I punti della 0.2 conoscono solo il nome.
        return schede.FirstOrDefault(s =>
            string.Equals(s.Nome, punto.SchedaRete, StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------

    private static async Task<string> SalvaAsync(PuntoRipristino punto, string cartella, CancellationToken ct)
    {
        Directory.CreateDirectory(cartella);
        string nome = $"ripristino-{punto.Creato:yyyyMMdd-HHmmss}";
        string percorso = Path.Combine(cartella, nome + ".json");
        for (int n = 2; File.Exists(percorso); n++)
            percorso = Path.Combine(cartella, $"{nome}-{n}.json");

        await File.WriteAllTextAsync(percorso, JsonSerializer.Serialize(punto, OpzioniJson), ct);
        return percorso;
    }

    /// <summary>
    /// Dopo un riavvio della scheda aspetta che torni su con indirizzo e gateway,
    /// invece di un'attesa fissa: una rianalisi lanciata troppo presto troverebbe
    /// la rete giù e darebbe un falso allarme.
    /// </summary>
    private static async Task AttendiSchedaAsync(Scheda scheda, IProgress<string>? avanzamento, CancellationToken ct)
    {
        avanzamento?.Report("Aspetto che la scheda torni in linea…");
        await Task.Delay(3000, ct);

        var limite = DateTime.UtcNow.AddSeconds(40);
        while (DateTime.UtcNow < limite)
        {
            try
            {
                var s = Scheda.Elenca().FirstOrDefault(x =>
                    string.Equals(x.Guid, scheda.Guid, StringComparison.OrdinalIgnoreCase));
                if (s is { EAttiva: true, HaGateway: true }) return;
            }
            catch { }
            await Task.Delay(1000, ct);
        }
    }

    public static readonly JsonSerializerOptions OpzioniJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
