using System.Text.Json;
using NetSonar.Core.Rilevatori;

namespace NetSonar.Core;

/// <summary>
/// Mette insieme i rilevatori, li esegue e coordina applicazione e ripristino.
/// L'interfaccia grafica parla solo con questa classe.
/// </summary>
public sealed class Motore
{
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

        // Controlli sempre presenti.
        _rilevatori.Add(new RilevatoreMtu());
        _rilevatori.Add(new RilevatoreLimitatoreRete());
        _rilevatori.Add(new RilevatoreNagle());
        _rilevatori.Add(new RilevatoreGestioneEnergeticaScheda());
        _rilevatori.Add(new RilevatoreDeliveryOptimization());

        // Controlli che esistono solo se il driver espone la proprietà corrispondente:
        // è qui che il programma si adatta alla scheda che ha davanti.
        _rilevatori.AddRange(RilevatoreProprietaScheda.Crea(ctx));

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
        var punto = new PuntoRipristino { SchedaRete = Contesto.Scheda.Nome };
        foreach (var r in scelti)
            punto.Voci.Add(new VoceRipristino
            {
                RilevatoreId = r.Id,
                Nome = r.Nome,
                ValoreOriginale = r.ValoreGrezzoOriginale ?? "",
                ValoreApplicato = r.ValoreConsigliato,
            });

        Directory.CreateDirectory(cartellaRipristini);
        string percorso = Path.Combine(cartellaRipristini,
            $"ripristino-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        await File.WriteAllTextAsync(percorso,
            JsonSerializer.Serialize(punto, OpzioniJson), ct);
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
            await Task.Delay(6000, ct);
        }

        return (esiti, percorso);
    }

    /// <summary>Rimette i valori salvati in un punto di ripristino.</summary>
    public async Task<List<EsitoOperazione>> RipristinaAsync(
        string percorsoFile,
        IProgress<string>? avanzamento = null,
        CancellationToken ct = default)
    {
        if (Contesto is null) throw new InvalidOperationException("Serve prima l'analisi.");

        var json = await File.ReadAllTextAsync(percorsoFile, ct);
        var punto = JsonSerializer.Deserialize<PuntoRipristino>(json, OpzioniJson)
                    ?? throw new InvalidDataException("Punto di ripristino illeggibile.");

        var esiti = new List<EsitoOperazione>();
        foreach (var voce in punto.Voci)
        {
            var rilevatore = _rilevatori.FirstOrDefault(x => x.Id == voce.RilevatoreId);
            if (rilevatore is null)
            {
                esiti.Add(EsitoOperazione.Fallita(voce.RilevatoreId,
                    "Controllo non più disponibile su questa macchina."));
                continue;
            }

            avanzamento?.Report($"Ripristino: {voce.Nome}");
            try { esiti.Add(await rilevatore.RipristinaAsync(Contesto, voce.ValoreOriginale, ct)); }
            catch (Exception ex) { esiti.Add(EsitoOperazione.Fallita(voce.RilevatoreId, ex.Message)); }
        }

        await Contesto.Scheda.RiavviaAsync();
        return esiti;
    }

    public static readonly JsonSerializerOptions OpzioniJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
