namespace NetSonar.Core.Rilevatori;

/// <summary>
/// Confronta l'MTU configurato sulla scheda con quello reale del percorso.
/// È la correzione più importante dell'intero programma.
/// </summary>
public sealed class RilevatoreMtu : RilevatoreProfilo
{
    public override string Id => "rete.mtu";
    public override string Nome => "MTU della scheda";
    public override string Categoria => "Rete";

    protected override IReadOnlyDictionary<string, string> Correzione(Contesto ctx) => new Dictionary<string, string>
    {
        [ctx.Scheda.EWiFi ? "802-11-wireless.mtu" : "802-3-ethernet.mtu"] = (ctx.Mtu?.MtuRilevato ?? 0).ToString(),
    };

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        int configurato = ctx.Scheda.LeggiMtu();
        if (configurato <= 0)
            return Task.FromResult(Errore("Non riesco a leggere l'MTU configurato sulla scheda."));

        var misura = ctx.Mtu;
        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = $"{configurato} byte",
            Rischio = Rischio.Basso,
            RichiedeRiavvioScheda = true,
            Spiegazione =
                "L'MTU è la dimensione massima di un pacchetto che la scheda spedisce. "
                + "Se è più grande di quella che il percorso verso Internet accetta davvero, "
                + "i pacchetti pieni vengono scartati lungo la strada.\n\n"
                + "Il traffico TCP si difende da solo: negozia la dimensione dei segmenti "
                + "all'apertura della connessione e si adatta. Per questo navigare e scaricare "
                + "continuano a funzionare e sembra che vada tutto bene.\n\n"
                + "Il traffico UDP non ha nulla di equivalente. I giochi e la voce di Discord "
                + "usano UDP: un pacchetto pieno che non entra nel percorso può sparire senza errore, "
                + "senza ritrasmissione e senza avviso. Il risultato sono disconnessioni "
                + "intermittenti mentre ogni test di rete continua a dire che la linea è perfetta.",
            Beneficio =
                "Elimina la perdita silenziosa dei pacchetti grossi: meno scatti nei giochi "
                + "e niente cadute improvvise della chat vocale.",
        };

        r.Dettagli.Add($"MTU configurato su {ctx.Scheda.Nome}: {configurato} byte.");

        if (ctx.MisuraBloccata)
        {
            r.Esito = Esito.Informativo;
            r.Sintesi = ctx.Tunnel is null
                ? "MTU non misurabile: il firewall di questo PC non lascia uscire le sonde."
                : "MTU non misurabile adesso: il kill switch della VPN blocca tutto ciò che non passa dal tunnel. "
                  + "Scollega la VPN e rifai l'analisi.";
            r.Dettagli.Add("Senza una misura attendibile l'MTU non va toccato: "
                         + "impostarlo a caso peggiorerebbe la situazione.");
            return Task.FromResult(r);
        }

        if (misura is null || !misura.Riuscita)
        {
            r.Esito = Esito.NonApplicabile;
            r.Sintesi = "MTU reale non misurabile: l'ICMP è filtrato lungo il percorso.";
            r.MotivoNonApplicabile = misura?.Nota ?? "misura non effettuata";
            r.Dettagli.Add("Senza una misura attendibile l'MTU non va toccato: "
                         + "impostarlo a caso peggiorerebbe la situazione.");
            return Task.FromResult(r);
        }

        r.ValoreConsigliato = $"{misura.MtuRilevato} byte";
        r.Dettagli.Add($"Misurato verso {misura.Bersaglio} con {misura.TentativiEffettuati} sonde, uscendo da {ctx.Scheda.Nome}.");
        r.Dettagli.Add($"Interpretazione: {misura.Interpretazione}.");

        if (configurato == misura.MtuRilevato)
        {
            r.Esito = Esito.Ottimale;
            r.Sintesi = misura.LimitataDallaScheda
                ? $"MTU a {configurato} byte: i pacchetti di questa dimensione arrivano a destinazione senza essere scartati."
                : $"L'MTU configurato coincide con quello reale del percorso ({misura.MtuRilevato} byte).";
            if (misura.LimitataDallaScheda)
                r.Dettagli.Add("Il kernel non lascia partire pacchetti più grandi dell'MTU impostato, quindi la "
                             + $"misura si ferma a {configurato}. Se hai cambiato linea o router e sospetti che ora ne "
                             + "accetti di più, rimetti il valore originale da Ripristino e rifai l'analisi.");
        }
        else if (configurato > misura.MtuRilevato)
        {
            r.Esito = Esito.Problema;
            r.Sintesi = $"La scheda spedisce fino a {configurato} byte ma il percorso ne accetta "
                      + $"{misura.MtuRilevato}: i pacchetti UDP pieni rischiano di essere scartati in silenzio.";
            if (configurato > 1500)
                r.Dettagli.Add($"La scheda usa i jumbo frame ({configurato} byte): servono solo verso "
                             + "dispositivi della rete di casa che li supportano, verso Internet no.");
        }
        else
        {
            r.Esito = Esito.DaMigliorare;
            r.Rischio = Rischio.Nullo;
            r.Sintesi = $"L'MTU è più basso del necessario ({configurato} contro {misura.MtuRilevato}): "
                      + "funziona, ma spreca banda.";
        }

        AdattaAlProfilo(r, ctx);
        return Task.FromResult(r);
    }

    public override Task<string?> VerificaAsync(Contesto ctx)
    {
        int letto = ctx.Scheda.LeggiMtu();
        return Task.FromResult(letto == ctx.Mtu?.MtuRilevato ? null : $"la scheda riporta ancora {letto} byte");
    }
}

/// <summary>Quando il traffico passa da una VPN, controlla che il tunnel non spedisca pacchetti troppo grandi.</summary>
public sealed class RilevatoreTunnel : RilevatoreBase
{
    public override string Id => "rete.vpn";
    public override string Nome => "MTU della VPN";
    public override string Categoria => "Rete";

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        if (ctx.Tunnel is not { } t) return Task.FromResult(NonApplicabile("Nessuna VPN attiva."));

        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = $"{t.Mtu} byte",
            SoloSegnalazione = true, // lo decide il programma della VPN, a ogni collegamento
            Spiegazione =
                "La VPN mette ogni pacchetto dentro un altro pacchetto, quindi al suo interno c'è meno spazio. "
                + "È il programma della VPN a scegliere la dimensione: se la sceglie troppo grande, giochi e "
                + "chat vocale perdono pacchetti solo quando la VPN è accesa.",
        };
        r.Dettagli.Add($"In questo momento il traffico verso Internet passa da {t.Nome}: anche la prova di Qualità misura la VPN.");

        if (ctx.MtuTunnel is not { Riuscita: true } m)
        {
            r.Esito = Esito.Informativo;
            r.Sintesi = "VPN attiva. Il suo MTU non è verificabile: nessuna sonda è tornata indietro.";
        }
        else if (m.MtuRilevato >= t.Mtu)
        {
            r.Esito = Esito.Ottimale;
            r.Sintesi = $"VPN attiva: i pacchetti da {t.Mtu} byte attraversano il tunnel senza perdersi.";
            r.Dettagli.Add($"Misurato verso {m.Bersaglio} con {m.TentativiEffettuati} sonde, dentro il tunnel.");
        }
        else
        {
            r.Esito = Esito.Problema;
            r.ValoreConsigliato = $"{m.MtuRilevato} byte";
            r.Sintesi = $"Il tunnel spedisce fino a {t.Mtu} byte ma ne passano {m.MtuRilevato}: "
                      + "con la VPN accesa i pacchetti UDP pieni si perdono.";
            r.Dettagli.Add($"Va corretto nelle impostazioni della VPN, se le ha: MTU {m.MtuRilevato}. "
                         + "In alternativa prova un altro protocollo o un altro server.");
        }
        return Task.FromResult(r);
    }
}
