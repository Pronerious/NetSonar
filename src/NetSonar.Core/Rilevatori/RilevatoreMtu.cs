using System.Net.Sockets;

namespace NetSonar.Core.Rilevatori;

/// <summary>
/// Confronta l'MTU IPv4 configurato sulla scheda con quello reale del percorso.
/// È la correzione più importante dell'intero programma.
/// </summary>
public sealed class RilevatoreMtu : RilevatoreBase
{
    public override string Id => "rete.mtu";
    public override string Nome => "MTU della scheda";
    public override string Categoria => "Rete";

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        // Il valore IPv4 vero, come lo vedono netsh e Get-NetIPInterface. Fino alla 0.2
        // si leggeva IPv4InterfaceProperties.Mtu, che su Windows resta a 1500 anche dopo
        // aver abbassato l'MTU IPv4: la correzione risultava sempre «non applicata».
        int configurato = ctx.Scheda.LeggiMtu(AddressFamily.InterNetwork);
        if (configurato <= 0)
            return Task.FromResult(Errore("Non riesco a leggere l'MTU IPv4 configurato sulla scheda."));

        var misura = ctx.Mtu;

        var r = new Referto
        {
            Id = Id,
            Nome = Nome,
            Categoria = Categoria,
            ValoreAttuale = $"{configurato} byte",
            ValoreGrezzoOriginale = configurato.ToString(),
            Rischio = Rischio.Basso,
            RichiedeAdmin = true,
            Spiegazione =
                "L'MTU è la dimensione massima di un pacchetto che la scheda spedisce. "
                + "Se è più grande di quella che il percorso verso Internet accetta davvero, "
                + "i pacchetti pieni vengono scartati lungo la strada.\n\n"
                + "Il traffico TCP si difende da solo: negozia la dimensione dei segmenti "
                + "all'apertura della connessione e si adatta. Per questo navigare e scaricare "
                + "continuano a funzionare e sembra che vada tutto bene.\n\n"
                + "Il traffico UDP non ha nulla di equivalente. I giochi e la voce di Discord "
                + "usano UDP: un pacchetto pieno che non entra nel percorso sparisce senza errore, "
                + "senza ritrasmissione e senza avviso. Il risultato sono disconnessioni "
                + "intermittenti mentre ogni test di rete continua a dire che la linea è perfetta.",
            Beneficio =
                "Elimina la perdita silenziosa dei pacchetti grossi: meno scatti nei giochi "
                + "e niente cadute improvvise della chat vocale.",
        };

        r.Dettagli.Add($"MTU IPv4 configurato sulla scheda: {configurato} byte.");

        int mtuIpv6 = ctx.Scheda.LeggiMtu(AddressFamily.InterNetworkV6);
        if (mtuIpv6 > 0 && mtuIpv6 != configurato)
            r.Dettagli.Add($"L'IPv6 ha un MTU separato ({mtuIpv6} byte). È indipendente da quello IPv4 "
                         + "e il programma non lo modifica.");

        if (misura is null || !misura.Riuscita)
        {
            r.Esito = Esito.NonApplicabile;
            r.ValoreConsigliato = "—";
            r.Sintesi = "MTU reale non misurabile: l'ICMP è filtrato lungo il percorso.";
            r.MotivoNonApplicabile = misura?.Nota ?? "misura non effettuata";
            r.Dettagli.Add("Senza una misura attendibile l'MTU non va toccato: "
                         + "impostarlo a caso peggiorerebbe la situazione.");
            return Task.FromResult(r);
        }

        r.ValoreConsigliato = $"{misura.MtuRilevato} byte";
        r.Dettagli.Add($"Misurato verso {misura.Bersaglio} con {misura.TentativiEffettuati} sonde.");
        r.Dettagli.Add($"Payload massimo che attraversa il percorso: {misura.PayloadMax} byte.");
        r.Dettagli.Add($"Interpretazione: {misura.Interpretazione}.");

        if (configurato == misura.MtuRilevato)
        {
            r.Esito = Esito.Ottimale;
            if (misura.LimitataDallaScheda)
            {
                r.Sintesi = $"MTU a {configurato} byte: i pacchetti di questa dimensione arrivano "
                          + "a destinazione senza essere scartati.";
                r.Dettagli.Add("Windows non lascia partire pacchetti più grandi dell'MTU impostato, quindi "
                             + $"la misura si ferma a {configurato}: il percorso ne accetta almeno tanti, "
                             + "e nessun pacchetto viene perso. Se hai cambiato linea o router e sospetti "
                             + "che ora ne accetti di più, rimetti il valore originale dalla sezione "
                             + "Ripristino e rifai l'analisi.");
            }
            else
            {
                r.Sintesi = $"L'MTU configurato coincide con quello reale del percorso ({misura.MtuRilevato} byte).";
            }
        }
        else if (configurato > misura.MtuRilevato)
        {
            r.Esito = Esito.Problema;
            r.Sintesi = $"La scheda spedisce fino a {configurato} byte ma il percorso ne accetta "
                      + $"{misura.MtuRilevato}: i pacchetti UDP pieni vengono scartati in silenzio.";
            if (configurato > 1500)
                r.Dettagli.Add($"La scheda usa i jumbo frame ({configurato} byte): servono solo verso "
                             + "dispositivi della rete di casa che li supportano, verso Internet no.");
        }
        else
        {
            r.Esito = Esito.DaMigliorare;
            r.Sintesi = $"L'MTU è più basso del necessario ({configurato} contro {misura.MtuRilevato}): "
                      + "funziona, ma spreca banda frammentando più del dovuto.";
            r.Rischio = Rischio.Nullo;
        }

        return Task.FromResult(r);
    }

    public override async Task<EsitoOperazione> ApplicaAsync(Contesto ctx, CancellationToken ct = default)
    {
        if (ctx.Mtu is null || !ctx.Mtu.Riuscita)
            return EsitoOperazione.Fallita(Id, "MTU reale non misurato: non applico nulla.");

        return await ImpostaMtuAsync(ctx.Scheda, ctx.Mtu.MtuRilevato, ct);
    }

    public override async Task<EsitoOperazione> RipristinaAsync(Contesto ctx, string valoreOriginale, CancellationToken ct = default)
    {
        if (!int.TryParse(valoreOriginale, out int mtu) || mtu <= 0)
            return EsitoOperazione.Fallita(Id, $"Valore di ripristino non valido: '{valoreOriginale}'");

        return await ImpostaMtuAsync(ctx.Scheda, mtu, ct);
    }

    private async Task<EsitoOperazione> ImpostaMtuAsync(Scheda scheda, int mtu, CancellationToken ct)
    {
        if (mtu is < 576 or > 9216)
            return EsitoOperazione.Fallita(Id, $"{mtu} byte non è un MTU sensato: non lo applico.");

        // L'indice dell'interfaccia identifica la scheda senza ambiguità; il nome resta
        // come seconda strada. store=persistent cambia il valore subito E lo conserva ai riavvii.
        var esito = scheda.Indice > 0
            ? await Sistema.EseguiAsync("netsh",
                $"interface ipv4 set subinterface interface={scheda.Indice} mtu={mtu} store=persistent", 20_000)
            : null;

        if (esito is null || !esito.Ok)
            esito = await Sistema.EseguiAsync("netsh",
                $"interface ipv4 set subinterface interface=\"{scheda.Nome.Replace("\"", "")}\" mtu={mtu} store=persistent", 20_000);

        if (!esito.Ok)
            return EsitoOperazione.Fallita(Id, $"netsh ha risposto {esito.Codice}: {esito.Tutto.Trim()}");

        // Verifico davvero, leggendo lo stesso valore che leggono netsh e Get-NetIPInterface.
        int letto = -1;
        for (int i = 0; i < 10; i++)
        {
            letto = scheda.LeggiMtu(AddressFamily.InterNetwork);
            if (letto == mtu) break;
            await Task.Delay(300, ct);
        }

        return letto == mtu
            ? EsitoOperazione.Ok(Id, $"MTU impostato a {mtu} byte e verificato.")
            : EsitoOperazione.Fallita(Id, $"Ho scritto {mtu} ma Windows riporta ancora {letto} per l'IPv4 della scheda.");
    }
}
