using Microsoft.Win32;

namespace NetSonar.Core.Rilevatori;

/// <summary>Cosa fa una proprietà avanzata, al di la' del nome che le ha dato il produttore.</summary>
public enum Intento
{
    /// <summary>Addormenta il chip per consumare meno: introduce ritardi al risveglio.</summary>
    RisparmioEnergetico,
    /// <summary>Accorpa o ritarda eventi per alleggerire la CPU: aggiunge latenza.</summary>
    LatenzaAggiunta,
    /// <summary>Dimensione delle code: più grandi reggono meglio i picchi.</summary>
    Buffer
}

/// <summary>
/// Una regola della base di conoscenza: quale proprietà, cosa significa, come va messa.
/// Le chiavi che iniziano con l'asterisco sono standard Microsoft ed esistono su quasi
/// tutti i driver; le altre sono specifiche di un produttore.
/// </summary>
public sealed record Regola(
    string Chiave,
    string NomeLeggibile,
    Intento Intento,
    string ValoreOttimale,
    string Spiegazione,
    Rischio Rischio = Rischio.Basso,
    bool SoloCablata = false);

/// <summary>
/// Le proprietà che vale la pena toccare, con i nomi usati dai vari produttori.
/// Il programma non le cerca tutte: guarda quali sono realmente dichiarate dal driver
/// installato e ignora le altre. È così che funziona su schede mai viste prima.
/// </summary>
public static class BaseConoscenza
{
    public static readonly IReadOnlyList<Regola> Regole = new List<Regola>
    {
        // ---------- Risparmio energetico: la causa classica dei micro-scatti ----------
        new("*EEE", "Ethernet a risparmio energetico (EEE)", Intento.RisparmioEnergetico, "0",
            "Addormenta il chip fisico della scheda negli intervalli fra un pacchetto e l'altro. "
            + "Al risveglio si perdono frazioni di millisecondo: invisibili mentre si naviga, "
            + "sufficienti a far scattare un timeout in partita o a spezzare la voce."),

        new("AdvancedEEE", "EEE avanzato", Intento.RisparmioEnergetico, "0",
            "Variante più aggressiva del risparmio energetico del chip, con gli stessi effetti "
            + "sulla latenza."),

        new("EnableGreenEthernet", "Green Ethernet", Intento.RisparmioEnergetico, "0",
            "Riduce la potenza del segnale quando il cavo è corto. Su cavi di qualità "
            + "discutibile può portare a errori e rinegoziazioni del collegamento."),

        new("GigaLite", "Gigabit Lite", Intento.RisparmioEnergetico, "0",
            "Fa funzionare il collegamento in una modalità a consumo ridotto che degrada "
            + "volutamente la qualità del segnale. Su una scheda veloce è un freno gratuito.",
            SoloCablata: true),

        new("PowerSavingMode", "Modalità risparmio energetico", Intento.RisparmioEnergetico, "0",
            "Interruttore generale del risparmio energetico della scheda."),

        new("EnableDynamicPowerGating", "Power gating dinamico", Intento.RisparmioEnergetico, "0",
            "Spegne parti del chip quando sembrano inattive. Tipico dei driver Intel."),

        new("ReduceSpeedOnPowerDown", "Riduci velocità allo spegnimento", Intento.RisparmioEnergetico, "0",
            "Abbassa la velocità del collegamento quando il PC si spegne. Innocuo di per sé, "
            + "ma può lasciare la scheda in uno stato degradato al risveglio.", SoloCablata: true),

        new("S5WakeOnLan", "Wake-on-LAN da spento", Intento.RisparmioEnergetico, "0",
            "Tiene la scheda parzialmente alimentata a PC spento, abbassando il collegamento "
            + "a 10 Mbit. Da lasciare attivo solo se si accende davvero il PC dalla rete.",
            Rischio: Rischio.Medio, SoloCablata: true),

        new("ULPMode", "Modalità a bassissimo consumo", Intento.RisparmioEnergetico, "0",
            "Risparmio energetico spinto presente sulle schede Killer e Qualcomm."),

        new("EnableSavePowerNow", "Risparmio energetico immediato", Intento.RisparmioEnergetico, "0",
            "Risparmio energetico dei driver Atheros e derivati."),

        // ---------- Latenza aggiunta ----------
        new("*InterruptModeration", "Moderazione degli interrupt", Intento.LatenzaAggiunta, "0",
            "Raggruppa più pacchetti in arrivo prima di avvisare il processore. Alleggerisce "
            + "la CPU ma ritarda la consegna. Con un processore moderno il costo è trascurabile "
            + "e la latenza guadagnata conta.", Rischio: Rischio.Basso),

        new("*RscIPv4", "Accorpamento pacchetti in arrivo (IPv4)", Intento.LatenzaAggiunta, "0",
            "Unisce più pacchetti in uno solo prima di passarli a Windows. Aiuta il throughput "
            + "nei trasferimenti grossi, aggiunge latenza a tutto il resto."),

        new("*RscIPv6", "Accorpamento pacchetti in arrivo (IPv6)", Intento.LatenzaAggiunta, "0",
            "Come sopra, per il traffico IPv6."),

        new("*FlowControl", "Controllo di flusso", Intento.LatenzaAggiunta, "0",
            "Permette alla scheda di chiedere allo switch di fermarsi quando è in difficoltà. "
            + "La pausa blocca tutto il traffico, non solo quello in eccesso: in gioco si sente.",
            Rischio: Rischio.Medio),

        // ---------- Buffer ----------
        new("*ReceiveBuffers", "Buffer di ricezione", Intento.Buffer, "",
            "Quanti pacchetti in arrivo la scheda può tenere in coda. Code più ampie "
            + "assorbono meglio i picchi di traffico senza perdere nulla."),

        new("*TransmitBuffers", "Buffer di trasmissione", Intento.Buffer, "",
            "Quanti pacchetti in uscita la scheda può accodare. Conta per chi trasmette, "
            + "per esempio verso Twitch."),
    };

    public static Regola? PerChiave(string chiave) =>
        Regole.FirstOrDefault(r => string.Equals(r.Chiave, chiave, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// I limiti che il driver dichiara per una proprietà numerica, letti da Ndi\params.
/// Senza questi non si può sapere quanto in alto si può spingere un buffer.
/// </summary>
public sealed record LimitiNumerici(int Min, int Max, int Passo, int Predefinito)
{
    public int Arrotonda(int valore)
    {
        int v = Math.Clamp(valore, Min, Max);
        if (Passo > 1) v = Min + ((v - Min) / Passo) * Passo;
        return v;
    }
}

/// <summary>
/// Rilevatore di una singola proprietà avanzata. Ne viene creato uno per ogni
/// proprietà effettivamente presente sulla scheda, così che nell'interfaccia
/// ognuna abbia la sua riga, la sua spiegazione e la sua casella.
/// </summary>
public sealed class RilevatoreProprietaScheda : RilevatoreBase
{
    private readonly Regola _regola;
    private readonly string _etichettaDriver;
    private readonly LimitiNumerici? _limiti;

    public RilevatoreProprietaScheda(Regola regola, string etichettaDriver, LimitiNumerici? limiti)
    {
        _regola = regola;
        _etichettaDriver = etichettaDriver;
        _limiti = limiti;
    }

    public override string Id => $"scheda.{_regola.Chiave.TrimStart('*').ToLowerInvariant()}";
    public override string Nome => _regola.NomeLeggibile;
    public override string Categoria => _regola.Intento switch
    {
        Intento.RisparmioEnergetico => "Scheda · risparmio energetico",
        Intento.LatenzaAggiunta => "Scheda · latenza",
        _ => "Scheda · buffer"
    };

    /// <summary>Il valore giusto per questa macchina, che per i buffer dipende dai limiti del driver.</summary>
    private string ValoreDesiderato()
    {
        if (_regola.Intento != Intento.Buffer) return _regola.ValoreOttimale;
        if (_limiti is null) return "";

        // Per i buffer non esiste "il valore giusto" assoluto: si punta a una coda
        // ampia ma non esagerata, perché code enormi introducono ritardo.
        int obiettivo = _limiti.Arrotonda(Math.Min(2048, _limiti.Max));
        return obiettivo.ToString();
    }

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        string? attuale = ctx.Scheda.LeggiProprieta(_regola.Chiave);
        if (attuale is null)
            return Task.FromResult(NonApplicabile($"Il driver non espone «{_regola.Chiave}»."));

        if (_regola.SoloCablata && !ctx.Scheda.ECablata)
            return Task.FromResult(NonApplicabile("Riguarda solo le schede via cavo."));

        string desiderato = ValoreDesiderato();

        var r = new Referto
        {
            Id = Id,
            Nome = Nome,
            Categoria = Categoria,
            ValoreAttuale = Descrivi(attuale),
            ValoreConsigliato = string.IsNullOrEmpty(desiderato) ? "—" : Descrivi(desiderato),
            ValoreGrezzoOriginale = attuale,
            Spiegazione = _regola.Spiegazione,
            Rischio = _regola.Rischio,
            RichiedeAdmin = true,
            RichiedeRiavvioScheda = true,
            Beneficio = _regola.Intento switch
            {
                Intento.RisparmioEnergetico => "Elimina le micro-interruzioni dovute al risveglio del chip.",
                Intento.LatenzaAggiunta => "Riduce il ritardo con cui i pacchetti arrivano al gioco.",
                _ => "Assorbe meglio i picchi di traffico senza perdere pacchetti."
            },
        };

        r.Dettagli.Add($"Nome nel driver: {_etichettaDriver} ({_regola.Chiave})");
        if (_limiti is not null)
            r.Dettagli.Add($"Valori ammessi: da {_limiti.Min} a {_limiti.Max}, a passi di {_limiti.Passo} "
                         + $"(predefinito {_limiti.Predefinito})");

        if (string.IsNullOrEmpty(desiderato))
        {
            r.Esito = Esito.Informativo;
            r.Sintesi = "Il driver non dichiara i limiti: non propongo un valore.";
            return Task.FromResult(r);
        }

        if (string.Equals(attuale.Trim(), desiderato, StringComparison.OrdinalIgnoreCase))
        {
            r.Esito = Esito.Ottimale;
            r.Sintesi = "Già impostata correttamente.";
        }
        else if (_regola.Intento == Intento.Buffer)
        {
            bool piuBasso = int.TryParse(attuale, out int a) && int.TryParse(desiderato, out int d) && a < d;
            r.Esito = piuBasso ? Esito.DaMigliorare : Esito.Ottimale;
            r.Sintesi = piuBasso
                ? $"La coda è a {attuale}: può salire a {desiderato}."
                : "La coda è già abbastanza ampia.";
            if (!piuBasso) r.ValoreConsigliato = r.ValoreAttuale;
        }
        else
        {
            r.Esito = Esito.DaMigliorare;
            r.Sintesi = _regola.Intento == Intento.RisparmioEnergetico
                ? "Attiva: sta addormentando la scheda fra un pacchetto e l'altro."
                : "Attiva: sta aggiungendo latenza al traffico in arrivo.";
        }

        return Task.FromResult(r);
    }

    public override async Task<EsitoOperazione> ApplicaAsync(Contesto ctx, CancellationToken ct = default)
    {
        string desiderato = ValoreDesiderato();
        if (string.IsNullOrEmpty(desiderato))
            return EsitoOperazione.Fallita(Id, "Nessun valore da applicare.");
        return await ScriviAsync(ctx, desiderato);
    }

    public override async Task<EsitoOperazione> RipristinaAsync(Contesto ctx, string valoreOriginale, CancellationToken ct = default)
        => await ScriviAsync(ctx, valoreOriginale);

    private Task<EsitoOperazione> ScriviAsync(Contesto ctx, string valore)
    {
        bool ok = ctx.Scheda.ScriviProprieta(_regola.Chiave, valore);
        return Task.FromResult(ok
            ? EsitoOperazione.Ok(Id, $"{_regola.Chiave} = {valore} (serve il riavvio della scheda)")
            : EsitoOperazione.Fallita(Id, $"Scrittura di {_regola.Chiave} non riuscita: servono i privilegi di amministratore."));
    }

    private string Descrivi(string grezzo) => _regola.Intento == Intento.Buffer
        ? grezzo
        : grezzo.Trim() switch { "0" => "Disattivata", "1" => "Attiva", "3" => "Attiva (Rx e Tx)", var v => v };

    // ------------------------------------------------------------------

    /// <summary>
    /// Crea un rilevatore per ogni proprietà della base di conoscenza che questa
    /// scheda espone davvero. Su un driver generico Microsoft non ne uscira' nessuno,
    /// ed è corretto: non c'è niente da configurare.
    /// </summary>
    public static IEnumerable<IRilevatore> Crea(Contesto ctx)
    {
        foreach (var regola in BaseConoscenza.Regole)
        {
            if (!ctx.ProprietaDisponibili.TryGetValue(regola.Chiave, out var etichetta))
                continue;

            var limiti = LeggiLimiti(ctx.Scheda, regola.Chiave);
            yield return new RilevatoreProprietaScheda(regola, etichetta, limiti);
        }
    }

    /// <summary>Legge min, max, passo e predefinito dichiarati dal driver per una proprietà numerica.</summary>
    private static LimitiNumerici? LeggiLimiti(Scheda scheda, string chiave)
    {
        if (scheda.ChiaveClasse is null) return null;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"{scheda.ChiaveClasse}\Ndi\params\{chiave}");
            if (k is null) return null;

            int? Leggi(string nome) =>
                int.TryParse(k.GetValue(nome)?.ToString(), out int v) ? v : null;

            int? min = Leggi("min"), max = Leggi("max");
            if (min is null || max is null) return null;

            return new LimitiNumerici(min.Value, max.Value, Leggi("step") ?? 1, Leggi("default") ?? min.Value);
        }
        catch { return null; }
    }
}
