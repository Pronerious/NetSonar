namespace NetSonar.Core.Rilevatori;

/// <summary>
/// Confronta l'MTU configurato sulla scheda con quello reale del percorso.
/// È la correzione più importante dell'intero programma.
/// </summary>
public sealed class RilevatoreMtu : RilevatoreBase
{
    public override string Id => "rete.mtu";
    public override string Nome => "MTU della scheda";
    public override string Categoria => "Rete";

    public override async Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        int configurato = await LeggiMtuConfiguratoAsync(ctx.Scheda, ct);
        if (configurato <= 0)
            return Errore("Non riesco a leggere l'MTU configurato sulla scheda.");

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

        if (misura is null || !misura.Riuscita)
        {
            r.Esito = Esito.NonApplicabile;
            r.ValoreConsigliato = "—";
            r.Sintesi = "MTU reale non misurabile: l'ICMP è filtrato lungo il percorso.";
            r.MotivoNonApplicabile = misura?.Nota ?? "misura non effettuata";
            r.Dettagli.Add("Senza una misura attendibile l'MTU non va toccato: "
                         + "impostarlo a caso peggiorerebbe la situazione.");
            return r;
        }

        r.ValoreConsigliato = $"{misura.MtuRilevato} byte";
        r.Dettagli.Add($"Misurato verso {misura.Bersaglio} con {misura.TentativiEffettuati} sonde.");
        r.Dettagli.Add($"Payload massimo che attraversa il percorso: {misura.PayloadMax} byte.");
        r.Dettagli.Add($"Interpretazione: {misura.Interpretazione}.");

        if (configurato == misura.MtuRilevato)
        {
            r.Esito = Esito.Ottimale;
            r.Sintesi = $"L'MTU configurato coincide con quello reale del percorso ({misura.MtuRilevato}).";
        }
        else if (configurato > misura.MtuRilevato)
        {
            r.Esito = Esito.Problema;
            r.Sintesi = $"La scheda spedisce fino a {configurato} byte ma il percorso ne accetta "
                      + $"{misura.MtuRilevato}: i pacchetti UDP pieni vengono scartati in silenzio.";
        }
        else
        {
            r.Esito = Esito.DaMigliorare;
            r.Sintesi = $"L'MTU è più basso del necessario ({configurato} contro {misura.MtuRilevato}): "
                      + "funziona, ma spreca banda frammentando più del dovuto.";
            r.Rischio = Rischio.Nullo;
        }

        return r;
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
        // netsh vuole il nome dell'interfaccia così come lo vede Windows.
        var esito = await Sistema.EseguiAsync("netsh",
            $"interface ipv4 set subinterface \"{scheda.Nome}\" mtu={mtu} store=persistent", 20_000);

        if (!esito.Ok)
            return EsitoOperazione.Fallita(Id, $"netsh ha risposto {esito.Codice}: {esito.Tutto.Trim()}");

        // Verifico davvero, invece di fidarmi del codice di uscita.
        await Task.Delay(300, ct);
        int letto = await LeggiMtuConfiguratoAsync(scheda, ct);

        return letto == mtu
            ? EsitoOperazione.Ok(Id, $"MTU impostato a {mtu} e verificato.")
            : EsitoOperazione.Fallita(Id, $"Ho scritto {mtu} ma la scheda riporta {letto}.");
    }

    /// <summary>
    /// Legge l'MTU dalla tabella delle interfacce IP. Uso l'API gestita e non
    /// l'uscita testuale di netsh, che cambia con la lingua di Windows.
    /// </summary>
    private static Task<int> LeggiMtuConfiguratoAsync(Scheda scheda, CancellationToken ct)
    {
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                if (!string.Equals(ni.Id, scheda.Guid, StringComparison.OrdinalIgnoreCase)) continue;
                var p = ni.GetIPProperties().GetIPv4Properties();
                return Task.FromResult(p?.Mtu ?? -1);
            }
        }
        catch { }
        return Task.FromResult(-1);
    }
}
