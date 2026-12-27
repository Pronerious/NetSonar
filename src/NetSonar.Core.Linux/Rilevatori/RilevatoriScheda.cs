namespace NetSonar.Core.Rilevatori;

/// <summary>Ethernet a risparmio energetico: conta solo se anche il router lo usa.</summary>
public sealed class RilevatoreEee : RilevatoreProfilo
{
    public override string Id => "scheda.eee";
    public override string Nome => "Ethernet a risparmio energetico (EEE)";
    public override string Categoria => "Scheda";

    protected override IReadOnlyDictionary<string, string> Correzione(Contesto ctx) =>
        new Dictionary<string, string> { ["ethtool.eee-enabled"] = "off" };

    public override async Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        var eee = await Ethtool.LeggiEeeAsync(ctx.Scheda.Nome);
        if (eee is null) return NonApplicabile("Questa scheda non ha il risparmio energetico Ethernet.");

        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = !eee.Abilitato ? "spento" : eee.Attivo ? "attivo" : "acceso, non in uso",
            RichiedeRiavvioScheda = true,
            Spiegazione =
                "Addormenta il chip fisico della scheda negli intervalli fra un pacchetto e l'altro. "
                + "Al risveglio si perdono frazioni di millisecondo: invisibili mentre si naviga, ma con "
                + "alcune coppie di scheda e router provoca micro-interruzioni del collegamento.",
            Beneficio = "Collegamento sempre sveglio, a costo di una frazione di watt.",
        };

        if (eee.Attivo)
        {
            r.Esito = Esito.DaMigliorare;
            r.ValoreConsigliato = "spento";
            r.Sintesi = "La scheda e il router addormentano il collegamento fra un pacchetto e l'altro.";
            AdattaAlProfilo(r, ctx);
        }
        else
        {
            r.Esito = Esito.Ottimale;
            r.Sintesi = eee.Abilitato
                ? "La scheda lo offrirebbe, ma il router non lo usa: non ha nessun effetto e non serve toccarlo."
                : "Spento: il collegamento resta sempre sveglio.";
        }
        return r;
    }

    public override async Task<string?> VerificaAsync(Contesto ctx) =>
        await Ethtool.LeggiEeeAsync(ctx.Scheda.Nome) is { Attivo: true } ? "la scheda lo riporta ancora attivo" : null;
}

/// <summary>I pacchetti di pausa con cui router e scheda si fermano a vicenda.</summary>
public sealed class RilevatoreControlloFlusso : RilevatoreProfilo
{
    public override string Id => "scheda.controllo-flusso";
    public override string Nome => "Controllo di flusso";
    public override string Categoria => "Scheda";

    protected override IReadOnlyDictionary<string, string> Correzione(Contesto ctx) => new Dictionary<string, string>
    {
        ["ethtool.pause-autoneg"] = "off", ["ethtool.pause-rx"] = "off", ["ethtool.pause-tx"] = "off",
    };

    public override async Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        var p = await Ethtool.LeggiPausaAsync(ctx.Scheda.Nome);
        if (p is null) return NonApplicabile("Il driver di questa scheda non permette di regolarlo.");

        bool attivo = p.Ricezione || p.Trasmissione;
        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = attivo ? "attivo" : "spento",
            Esito = attivo ? Esito.DaMigliorare : Esito.Ottimale,
            ValoreConsigliato = attivo ? "spento" : "",
            Rischio = Rischio.Medio,
            RichiedeRiavvioScheda = true,
            Sintesi = attivo
                ? "Il router può fermare la scheda quando è in difficoltà, e la pausa blocca tutto il traffico."
                : "Spento, o non concordato con il router: nessuna pausa imposta al traffico.",
            Spiegazione =
                "Permette alla scheda e allo switch di chiedersi a vicenda di fermarsi quando non riescono a stare "
                + "al passo. La pausa blocca tutto, non solo il traffico in eccesso: un download pesante può così "
                + "fermare per un attimo anche il gioco.",
            Beneficio = "Il traffico leggero non resta fermo ad aspettare quello pesante.",
        };
        AdattaAlProfilo(r, ctx);
        return r;
    }

    public override async Task<string?> VerificaAsync(Contesto ctx) =>
        await Ethtool.LeggiPausaAsync(ctx.Scheda.Nome) is { Ricezione: false, Trasmissione: false }
            ? null : "la scheda lo riporta ancora attivo";
}

/// <summary>Il ritardo con cui la scheda avvisa il processore dei pacchetti arrivati.</summary>
public sealed class RilevatoreInterrupt : RilevatoreProfilo
{
    /// <summary>Sotto mezzo millisecondo il ritardo si perde nel rumore di qualsiasi linea Internet.</summary>
    private const int SogliaMicrosecondi = 500;
    private const int ValoreRidotto = 50;

    public override string Id => "scheda.interrupt";
    public override string Nome => "Moderazione degli interrupt";
    public override string Categoria => "Scheda";

    protected override IReadOnlyDictionary<string, string> Correzione(Contesto ctx) =>
        new Dictionary<string, string> { ["ethtool.coalesce-rx-usecs"] = ValoreRidotto.ToString() };

    public override async Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        var c = await Ethtool.LeggiCoalescenzaAsync(ctx.Scheda.Nome);
        if (c is null) return NonApplicabile("Il driver di questa scheda la gestisce da solo e non permette di regolarla.");

        bool alta = !c.Adattiva && c.MicrosecondiRx >= SogliaMicrosecondi;
        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = c.Adattiva ? "adattiva" : $"{c.MicrosecondiRx} µs",
            Esito = alta ? Esito.DaMigliorare : Esito.Ottimale,
            ValoreConsigliato = alta ? $"{ValoreRidotto} µs" : "",
            RichiedeRiavvioScheda = true,
            Sintesi = alta
                ? $"La scheda può trattenere un pacchetto fino a {c.MicrosecondiRx / 1000.0:0.0} ms prima di consegnarlo."
                : c.Adattiva
                    ? "Il driver la regola da solo in base al traffico."
                    : $"Aggiunge al massimo {c.MicrosecondiRx} milionesimi di secondo: non si può notare.",
            Spiegazione =
                "La scheda raggruppa i pacchetti in arrivo prima di avvisare il processore. Alleggerisce la CPU ma "
                + "ritarda la consegna: con valori molto alti il ritardo diventa misurabile.",
            Beneficio = "Toglie un ritardo fisso a ogni pacchetto ricevuto.",
        };
        AdattaAlProfilo(r, ctx);
        return r;
    }

    public override async Task<string?> VerificaAsync(Contesto ctx) =>
        await Ethtool.LeggiCoalescenzaAsync(ctx.Scheda.Nome) is { } c && c.MicrosecondiRx < SogliaMicrosecondi
            ? null : "la scheda riporta ancora il valore di prima";
}

/// <summary>La coda di ricezione: si allarga solo se la scheda ha davvero perso pacchetti.</summary>
public sealed class RilevatoreBuffer : RilevatoreProfilo
{
    /// <summary>Un pacchetto perso ogni centomila: sotto, è rumore.</summary>
    private const double SogliaPerdita = 1e-5;

    private int _massimo;

    public override string Id => "scheda.buffer";
    public override string Nome => "Buffer di ricezione";
    public override string Categoria => "Scheda";

    protected override IReadOnlyDictionary<string, string> Correzione(Contesto ctx) =>
        new Dictionary<string, string> { ["ethtool.ring-rx"] = _massimo.ToString() };

    public override async Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        var a = await Ethtool.LeggiAnelliAsync(ctx.Scheda.Nome);
        if (a is null) return NonApplicabile("Il driver di questa scheda non permette di regolarlo.");
        _massimo = a.RxMassimo;

        long ricevuti = ctx.Scheda.Statistica("rx_packets");
        long persi = ctx.Scheda.Statistica("rx_missed_errors") + ctx.Scheda.Statistica("rx_fifo_errors");
        bool perde = persi > 0 && (double)persi / Math.Max(1, ricevuti) > SogliaPerdita;
        bool alMassimo = a.Rx >= a.RxMassimo;

        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = $"{a.Rx} su {a.RxMassimo}",
            Esito = perde && !alMassimo ? Esito.DaMigliorare : Esito.Ottimale,
            ValoreConsigliato = perde && !alMassimo ? a.RxMassimo.ToString() : "",
            RichiedeRiavvioScheda = true,
            Sintesi = (perde, alMassimo) switch
            {
                (true, false) => $"La scheda ha perso {persi:N0} pacchetti perché la coda era piena: può essere allargata.",
                (true, true) => $"Già al massimo, ma la scheda ha perso {persi:N0} pacchetti: il PC non riesce a svuotare la coda in tempo.",
                (false, true) => "Già al massimo permesso dalla scheda.",
                _ => "Nessun pacchetto perso dall'avvio: allargarla non cambierebbe niente.",
            },
            Spiegazione =
                "Quanti pacchetti in arrivo la scheda può tenere in coda. Se si riempie, quelli successivi vengono "
                + "buttati. Allargarla quando non si perde nulla non porta vantaggi: per questo NetSonar guarda "
                + "prima il contatore dei pacchetti persi.",
            Beneficio = "I picchi di traffico non fanno più perdere pacchetti.",
        };
        r.Dettagli.Add($"Dall'avvio del PC: {ricevuti:N0} pacchetti ricevuti, {persi:N0} persi per coda piena.");
        AdattaAlProfilo(r, ctx);
        return r;
    }

    public override async Task<string?> VerificaAsync(Contesto ctx) =>
        await Ethtool.LeggiAnelliAsync(ctx.Scheda.Nome) is { } a && a.Rx == _massimo
            ? null : "la scheda riporta ancora il valore di prima";
}

/// <summary>Il cavo: velocità concordata più bassa del possibile ed errori di trasmissione.</summary>
public sealed class RilevatoreCavo : RilevatoreBase
{
    /// <summary>Un cavo sano sbaglia molto meno di un pacchetto su un milione.</summary>
    private const double SogliaErrori = 1e-6;

    public override string Id => "scheda.cavo";
    public override string Nome => "Cavo e collegamento";
    public override string Categoria => "Scheda";

    public override async Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        var c = await Ethtool.LeggiCollegamentoAsync(ctx.Scheda.Nome);
        if (c is null) return NonApplicabile("Il driver non riporta la velocità del collegamento.");

        long ricevuti = ctx.Scheda.Statistica("rx_packets");
        long errori = ctx.Scheda.Statistica("rx_crc_errors");
        // Senza l'elenco del router non si sa a quanto potrebbe andare: non si accusa il cavo.
        int possibile = c.MassimoRouter > 0 ? Math.Min(c.MassimoScheda, c.MassimoRouter) : 0;
        bool lento = possibile > c.Mbit;
        bool rovina = errori > 0 && (double)errori / Math.Max(1, ricevuti) > SogliaErrori;

        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = $"{ctx.Scheda.VelocitaLeggibile}{(c.DuplexPieno ? "" : ", half duplex")}",
            ValoreConsigliato = lento ? $"{possibile / 1000.0:0.#} Gbps" : "",
            SoloSegnalazione = true,
            Esito = rovina || !c.DuplexPieno ? Esito.Problema : lento ? Esito.DaMigliorare : Esito.Ottimale,
            Sintesi = rovina
                ? $"{errori:N0} pacchetti sono arrivati rovinati: quasi sempre è il cavo o un connettore. Prova a sostituirlo."
                : !c.DuplexPieno
                    ? "Il collegamento non può ricevere e trasmettere insieme: controlla il cavo e la porta del router."
                    : lento
                        ? $"Scheda e router arrivano a {possibile} Mbit/s ma il collegamento è a {c.Mbit}: di solito è un cavo "
                          + "vecchio (serve almeno Cat 5e) o con un filo interrotto."
                        : "Velocità massima possibile fra scheda e router, nessun errore di trasmissione.",
            Spiegazione =
                "Scheda e router concordano la velocità quando si collega il cavo. Se un filo non fa contatto "
                + "scendono in silenzio a una velocità più bassa; se il segnale è disturbato i pacchetti arrivano "
                + "rovinati e vanno rispediti.",
        };
        r.Dettagli.Add($"Massimo della scheda: {c.MassimoScheda} Mbit/s; massimo del router: "
                     + (c.MassimoRouter > 0 ? $"{c.MassimoRouter} Mbit/s." : "non dichiarato."));
        r.Dettagli.Add($"Pacchetti rovinati dall'avvio: {errori:N0} su {ricevuti:N0}.");
        return r;
    }
}

/// <summary>Il risparmio energetico del Wi-Fi, la causa più comune di latenza irregolare senza cavo.</summary>
public sealed class RilevatoreRisparmioWifi : RilevatoreProfilo
{
    public override string Id => "wifi.risparmio";
    public override string Nome => "Risparmio energetico del Wi-Fi";
    public override string Categoria => "Scheda";

    // 2 = disabilitato, nella numerazione di NetworkManager
    protected override IReadOnlyDictionary<string, string> Correzione(Contesto ctx) =>
        new Dictionary<string, string> { ["802-11-wireless.powersave"] = "2" };

    private static async Task<bool?> AttivoAsync(string scheda)
    {
        var u = await Sistema.EseguiAsync("iw", ["dev", scheda, "get", "power_save"], 5_000);
        return u.Ok ? u.StdOut.Contains("on", StringComparison.Ordinal) : null;
    }

    public override async Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        if (await AttivoAsync(ctx.Scheda.Nome) is not bool attivo)
            return NonApplicabile("Il driver Wi-Fi non riporta lo stato del risparmio energetico.");

        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = attivo ? "attivo" : "spento",
            ValoreConsigliato = attivo ? "spento" : "",
            // Su un portatile costa autonomia: si propone, ma decide l'utente.
            Facoltativa = attivo && ctx.Portatile,
            Esito = !attivo ? Esito.Ottimale : ctx.Portatile ? Esito.Informativo : Esito.DaMigliorare,
            RichiedeRiavvioScheda = true,
            Sintesi = attivo
                ? "La scheda Wi-Fi si addormenta fra un pacchetto e l'altro: la latenza sale e diventa irregolare."
                  + (ctx.Portatile ? " Spegnerlo consuma un po' più di batteria." : "")
                : "Spento: la scheda è sempre pronta a ricevere.",
            Spiegazione =
                "Per consumare meno, la scheda Wi-Fi dorme e chiede al router di conservare i pacchetti fino al "
                + "risveglio successivo. Ogni risveglio può costare decine di millisecondi: in un gioco si vede.",
            Beneficio = "Latenza più bassa e soprattutto più regolare.",
        };
        AdattaAlProfilo(r, ctx);
        return r;
    }

    public override async Task<string?> VerificaAsync(Contesto ctx) =>
        await AttivoAsync(ctx.Scheda.Nome) == true ? "la scheda lo riporta ancora attivo" : null;
}
