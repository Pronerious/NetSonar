using System.Text.Json;
using NetSonar.Core.Rilevatori;

namespace NetSonar.Core;

/// <summary>
/// Mette insieme i rilevatori, li esegue e coordina applicazione e ripristino.
/// L'interfaccia grafica e quella da terminale parlano solo con questa classe.
/// </summary>
public sealed partial class Motore
{
    private readonly List<IRilevatore> _rilevatori = [];

    public Contesto? Contesto { get; private set; }

    /// <summary>Dove stanno i punti di ripristino: ~/.local/share/netsonar.</summary>
    public static string CartellaDati => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "netsonar");

    /// <summary>
    /// Analizza la macchina e costruisce l'elenco dei controlli applicabili.
    /// Non modifica niente e non richiede privilegi.
    /// </summary>
    public async Task<List<Referto>> AnalizzaAsync(
        Scheda? scheda = null, IProgress<string>? avanzamento = null, CancellationToken ct = default)
    {
        var ctx = await Contesto.CreaAsync(scheda, avanzamento, ct)
            ?? throw new InvalidOperationException(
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
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                referti.Add(new Referto
                {
                    Id = r.Id, Nome = r.Nome, Categoria = r.Categoria,
                    Esito = Esito.Errore, ValoreAttuale = "?",
                    Sintesi = $"Controllo non riuscito: {ex.Message}",
                });
            }
        }
        return referti;
    }

    /// <summary>I controlli che hanno senso per questa scheda: cavo e Wi-Fi hanno problemi diversi.</summary>
    private static List<IRilevatore> CreaRilevatori(Contesto ctx)
    {
        var elenco = new List<IRilevatore> { new RilevatoreMtu() };
        if (ctx.Tunnel is not null) elenco.Add(new RilevatoreTunnel());

        if (ctx.Scheda.EWiFi)
            elenco.Add(new RilevatoreRisparmioWifi());
        else
            elenco.AddRange([new RilevatoreCavo(), new RilevatoreEee(), new RilevatoreControlloFlusso(),
                             new RilevatoreInterrupt(), new RilevatoreBuffer()]);

        elenco.AddRange([new RilevatoreCoda(), new RilevatoreFinestraTcp(), new RilevatoreSondaMtu(),
                         new RilevatoreCongestione(), new RilevatoreDns()]);
        return elenco;
    }

    // ------------------------------------------------------------------
    // Applicazione
    // ------------------------------------------------------------------

    /// <summary>
    /// Applica le correzioni scelte, dopo aver salvato un punto di ripristino con i valori
    /// attuali. Il punto viene scritto PRIMA di qualunque modifica: se il programma venisse
    /// chiuso a metà, si può tornare indietro. Ogni correzione viene poi riletta dal kernel.
    /// </summary>
    public async Task<(List<EsitoOperazione> esiti, string percorsoRipristino)> ApplicaAsync(
        IEnumerable<Referto> daApplicare, IProgress<string>? avanzamento = null, CancellationToken ct = default)
    {
        var ctx = Contesto ?? throw new InvalidOperationException("Serve prima l'analisi.");

        var scelti = daApplicare.Where(r => r.Correggibile)
            .Select(r => (Referto: r, Rilevatore: _rilevatori.First(x => x.Id == r.Id))).ToList();
        if (scelti.Count == 0) return ([], "");
        await VerificaStessaReteAsync(ctx.Scheda);

        // 1. Punto di ripristino, prima di toccare qualsiasi cosa.
        var punto = new PuntoRipristino { SchedaRete = ctx.Scheda.Nome, SchedaGuid = ctx.Scheda.ProfiloUuid };
        foreach (var (referto, rilevatore) in scelti)
            punto.Voci.Add(new VoceRipristino
            {
                RilevatoreId = referto.Id,
                Nome = referto.Nome,
                ValoreOriginale = rilevatore switch
                {
                    RilevatoreProfilo p => await p.FotografaAsync(ctx),
                    RilevatoreSysctl s => ParametriKernel.Fotografa(s.Chiave),
                    _ => "",
                },
                ValoreApplicato = referto.ValoreConsigliato,
            });

        string percorso = await SalvaAsync(punto, CartellaDati, ct);
        avanzamento?.Report($"Punto di ripristino salvato: {Path.GetFileName(percorso)}");

        var esiti = new List<EsitoOperazione>();

        // 2. Parametri del kernel, tutti insieme: una sola richiesta di password.
        var kernel = scelti.Select(s => s.Rilevatore).OfType<RilevatoreSysctl>().ToList();
        if (kernel.Count > 0)
        {
            avanzamento?.Report("Applico i parametri di sistema: può servire la password…");
            string? errore = await ParametriKernel.ApplicaAsync(
                kernel.Select(k => new ParametriKernel.Modifica(k.Chiave, k.ValoreCorretto(ctx))).ToList());
            esiti.AddRange(kernel.Select(k => Esito(k.Id, errore ?? k.Verifica(ctx))));
        }

        // 3. Profilo di rete, attivato una volta sola alla fine.
        var profilo = scelti.Select(s => s.Rilevatore).OfType<RilevatoreProfilo>().ToList();
        var scritti = new List<RilevatoreProfilo>();
        foreach (var p in profilo)
        {
            avanzamento?.Report($"Applico: {p.Nome}");
            var e = await p.ApplicaAsync(ctx, ct);
            if (e.Riuscita) scritti.Add(p); else esiti.Add(e);
        }

        if (scritti.Count > 0)
        {
            avanzamento?.Report("Attivo le modifiche sulla scheda…");
            string? errore = null;
            // Prima senza far cadere la connessione; se non basta, si riattiva il profilo.
            if (!await NetworkManager.RiapplicaAsync(ctx.Scheda.Nome) || !await AttiveAsync(scritti, ctx, ct))
            {
                avanzamento?.Report("Riattivo la connessione: cadrà per qualche secondo…");
                errore = await NetworkManager.RiattivaAsync(ctx.Scheda.ProfiloUuid, ctx.Scheda.Nome);
                await AttendiSchedaAsync(ctx.Scheda.Nome, ct);
                await AttiveAsync(scritti, ctx, ct);
            }
            foreach (var p in scritti) esiti.Add(Esito(p.Id, errore ?? await p.VerificaAsync(ctx)));
        }

        return (esiti, percorso);

        static EsitoOperazione Esito(string id, string? errore) =>
            errore is null ? EsitoOperazione.Ok(id, "Applicato e verificato.") : EsitoOperazione.Fallita(id, errore);
    }

    /// <summary>Vero quando tutte le correzioni risultano attive. Alcune rinegoziano il collegamento: si aspetta qualche secondo.</summary>
    private static async Task<bool> AttiveAsync(List<RilevatoreProfilo> scritti, Contesto ctx, CancellationToken ct)
    {
        for (int i = 0; i < 8; i++)
        {
            bool tutte = true;
            foreach (var p in scritti) tutte &= await p.VerificaAsync(ctx) is null;
            if (tutte) return true;
            await Task.Delay(500, ct);
        }
        return false;
    }

    /// <summary>
    /// Si ferma se la scheda è passata a un'altra rete dopo la lettura: i valori scelti
    /// riguardano quella di prima, e finirebbero nel profilo sbagliato.
    /// </summary>
    private static async Task VerificaStessaReteAsync(Scheda letta)
    {
        var adesso = (await Scheda.ElencaAsync()).FirstOrDefault(s => s.Nome == letta.Nome);
        if (adesso is null || adesso.ProfiloUuid != letta.ProfiloUuid)
            throw new InvalidOperationException(
                $"La rete su {letta.Nome} è cambiata da quando l'ho letta. Non ho modificato niente: ricontrolla e riprova.");
    }

    // ------------------------------------------------------------------
    // Indirizzo IP e DNS
    // ------------------------------------------------------------------

    /// <summary>
    /// Cambia indirizzo IP e DNS dopo aver salvato quelli attuali in un punto di ripristino,
    /// esattamente come per le correzioni.
    /// </summary>
    public static async Task<(ConfigurazioneRete.Esito esito, string percorsoRipristino)> ApplicaConfigurazioneIpAsync(
        Scheda scheda, ConfigurazioneRete.Richiesta nuova,
        IProgress<string>? avanzamento = null, CancellationToken ct = default)
    {
        var problemi = ConfigurazioneRete.VerificaCompleta(nuova);
        if (problemi.Count > 0)
            return (new ConfigurazioneRete.Esito { Errore = string.Join(" ", problemi) }, "");

        await VerificaStessaReteAsync(scheda);
        var attuale = await ConfigurazioneRete.LeggiAttualeAsync(scheda);
        var punto = new PuntoRipristino { SchedaRete = scheda.Nome, SchedaGuid = scheda.ProfiloUuid };
        punto.Voci.Add(new VoceRipristino
        {
            RilevatoreId = IdConfigurazioneIp,
            Nome = "Indirizzo IP e DNS",
            ValoreOriginale = JsonSerializer.Serialize(attuale, OpzioniJson),
            ValoreApplicato = ConfigurazioneRete.Descrivi(nuova),
        });

        string percorso = await SalvaAsync(punto, CartellaDati, ct);
        avanzamento?.Report("Configurazione attuale salvata. Applico la nuova…");
        return (await ConfigurazioneRete.ApplicaAsync(scheda, nuova), percorso);
    }

    // ------------------------------------------------------------------
    // Ripristino
    // ------------------------------------------------------------------

    /// <summary>
    /// Rimette i valori salvati in un punto di ripristino. Non serve aver fatto l'analisi:
    /// il profilo di rete si ritrova dall'identificativo salvato nel punto.
    /// </summary>
    /// <param name="soloVoci">Gli id da ripristinare; null per tutti.</param>
    public static async Task<List<EsitoOperazione>> RipristinaAsync(
        PuntoRipristino punto, IEnumerable<string>? soloVoci = null,
        IProgress<string>? avanzamento = null, CancellationToken ct = default)
    {
        var scelte = soloVoci?.ToHashSet(StringComparer.Ordinal);
        var voci = punto.Voci.Where(v => scelte is null || scelte.Contains(v.RilevatoreId)).ToList();
        var esiti = new List<EsitoOperazione>();

        // ---- parametri del kernel, con una sola password ----
        RilevatoreSysctl[] tutti = [new RilevatoreCoda(), new RilevatoreFinestraTcp(), new RilevatoreSondaMtu(), new RilevatoreCongestione()];
        var kernel = voci.Select(v => (Voce: v, Rilevatore: tutti.FirstOrDefault(t => t.Id == v.RilevatoreId)))
            .Where(x => x.Rilevatore is not null).ToList();
        if (kernel.Count > 0)
        {
            avanzamento?.Report("Ripristino i parametri di sistema: può servire la password…");
            string? errore = await ParametriKernel.ApplicaAsync(kernel
                .Select(x => ParametriKernel.DaFotografia(x.Rilevatore!.Chiave, x.Voce.ValoreOriginale)).ToList());
            esiti.AddRange(kernel.Select(x => errore is null
                ? EsitoOperazione.Ok(x.Voce.RilevatoreId, "Rimesso il valore di prima.")
                : EsitoOperazione.Fallita(x.Voce.RilevatoreId, errore)));
        }

        // ---- profilo di rete ----
        var profilo = voci.Except(kernel.Select(x => x.Voce)).ToList();
        if (profilo.Count == 0) return esiti;

        bool daAttivare = false;
        foreach (var voce in profilo)
        {
            avanzamento?.Report($"Ripristino: {voce.Nome}");
            string? errore;
            try
            {
                var valori = voce.RilevatoreId == IdConfigurazioneIp
                    ? JsonSerializer.Deserialize<ConfigurazioneRete.Richiesta>(voce.ValoreOriginale, OpzioniJson)?.Grezzo
                    : JsonSerializer.Deserialize<Dictionary<string, string>>(voce.ValoreOriginale, OpzioniJson);
                errore = valori is { Count: > 0 }
                    ? await NetworkManager.ImpostaAsync(punto.SchedaGuid, valori)
                    : "Il punto di ripristino non contiene i valori di questa voce.";
            }
            catch (JsonException) { errore = "Valore salvato illeggibile."; }

            daAttivare |= errore is null;
            esiti.Add(errore is null
                ? EsitoOperazione.Ok(voce.RilevatoreId, "Rimesso il valore di prima.")
                : EsitoOperazione.Fallita(voce.RilevatoreId, errore));
        }

        // Se il cambio da annullare non si era attivato, la scheda è rimasta senza profilo: va
        // riacceso questo. Se invece ora ne usa un altro, basta aver corretto i valori.
        var schede = await Scheda.ElencaAsync();
        var scheda = schede.FirstOrDefault(s => s.HaProfilo && s.ProfiloUuid == punto.SchedaGuid)
                     ?? schede.FirstOrDefault(s => !s.HaProfilo && s.Nome == punto.SchedaRete);
        if (daAttivare && scheda is not null)
        {
            avanzamento?.Report("Riattivo la connessione: cadrà per qualche secondo…");
            if (await NetworkManager.RiattivaAsync(punto.SchedaGuid, scheda.Nome) is { } errore)
                esiti.Add(EsitoOperazione.Fallita("rete.riattivazione",
                    "I valori sono salvati ma la connessione non si è riattivata: " + errore));
            else
                await AttendiSchedaAsync(scheda.Nome, ct);
        }
        return esiti;
    }

    /// <summary>Aspetta che la scheda torni su con indirizzo e gateway, invece di un'attesa fissa.</summary>
    private static async Task AttendiSchedaAsync(string nome, CancellationToken ct)
    {
        var limite = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < limite)
        {
            if ((await Scheda.ElencaAsync()).Any(s => s.Nome == nome && s is { EAttiva: true, HaGateway: true })) return;
            await Task.Delay(700, ct);
        }
    }

    /// <summary>Il valore salvato in un punto di ripristino, come lo direbbe una persona.</summary>
    public static string Leggibile(VoceRipristino voce)
    {
        try
        {
            if (voce.RilevatoreId == IdConfigurazioneIp)
                return ConfigurazioneRete.Descrivi(
                    JsonSerializer.Deserialize<ConfigurazioneRete.Richiesta>(voce.ValoreOriginale, OpzioniJson)!);

            if (voce.ValoreOriginale.StartsWith('{'))
            {
                var valori = JsonSerializer.Deserialize<Dictionary<string, string>>(voce.ValoreOriginale, OpzioniJson)!;
                return string.Join(", ", valori.Values.Select(v => v is "" or "auto" or "0" ? "automatico" : v).Distinct());
            }
        }
        catch (JsonException) { return "valore illeggibile"; }

        return ParametriKernel.Leggibile(voce.ValoreOriginale);
    }
}
