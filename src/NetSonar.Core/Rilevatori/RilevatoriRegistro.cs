using Microsoft.Win32;

namespace NetSonar.Core.Rilevatori;

/// <summary>Servizi comuni per chi lavora sul registro.</summary>
internal static class Reg
{
    public static object? Leggi(string percorso, string nome)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(percorso);
            return k?.GetValue(nome);
        }
        catch { return null; }
    }

    public static bool ScriviDword(string percorso, string nome, uint valore)
    {
        try
        {
            using var k = Registry.LocalMachine.CreateSubKey(percorso, writable: true);
            if (k is null) return false;
            k.SetValue(nome, unchecked((int)valore), RegistryValueKind.DWord);
            return true;
        }
        catch { return false; }
    }

    public static bool Elimina(string percorso, string nome)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(percorso, writable: true);
            if (k is null) return true;
            k.DeleteValue(nome, throwOnMissingValue: false);
            return true;
        }
        catch { return false; }
    }

    public const string ProfiloMultimedia =
        @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile";
}

/// <summary>
/// Il limitatore di rete di Windows. Il valore predefinito 10 taglia il traffico
/// non multimediale a dieci pacchetti al millisecondo ogni volta che è in corso
/// una riproduzione audio o video: cioè sempre, mentre si gioca o si sta in vocale.
/// </summary>
public sealed class RilevatoreLimitatoreRete : RilevatoreBase
{
    private const uint Disattivato = 0xFFFFFFFF;

    public override string Id => "rete.limitatore";
    public override string Nome => "Limitatore di rete di Windows";
    public override string Categoria => "Rete";

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        var grezzo = Reg.Leggi(Reg.ProfiloMultimedia, "NetworkThrottlingIndex");
        uint attuale = grezzo is null ? 10 : unchecked((uint)Convert.ToInt64(grezzo));
        bool assente = grezzo is null;

        var r = new Referto
        {
            Id = Id,
            Nome = Nome,
            Categoria = Categoria,
            ValoreAttuale = attuale == Disattivato ? "Disattivato" : $"{attuale} pacchetti/ms",
            ValoreConsigliato = "Disattivato",
            ValoreGrezzoOriginale = assente ? "ASSENTE" : attuale.ToString(),
            Rischio = Rischio.Basso,
            RichiedeAdmin = true,
            Spiegazione =
                "Windows limita il traffico di rete non classificato come multimediale a un "
                + "numero fisso di pacchetti al millisecondo. Il limite non è sempre attivo: "
                + "scatta quando è in corso una riproduzione audio o video.\n\n"
                + "Il problema è che mentre si gioca l'audio c'è sempre, e in chat vocale "
                + "pure. Con il valore predefinito di 10 il tetto si aggira sui 120 Mbit al "
                + "secondo, indipendentemente da quanto è veloce la connessione.\n\n"
                + "Aveva senso su hardware di vent'anni fa, quando gestire la rete costava "
                + "CPU che serviva alla riproduzione. Oggi è solo un freno.",
            Beneficio = "Toglie un tetto artificiale alla banda che si attiva proprio mentre si gioca.",
        };

        if (attuale == Disattivato)
        {
            r.Esito = Esito.Ottimale;
            r.Sintesi = "Il limitatore è già disattivato.";
        }
        else
        {
            r.Esito = Esito.Problema;
            r.Sintesi = assente
                ? "Non impostato: Windows applica il limite predefinito di 10 pacchetti al millisecondo."
                : $"Attivo a {attuale} pacchetti al millisecondo.";
            r.Dettagli.Add("A 10 pacchetti/ms con frame da 1500 byte il tetto è circa 120 Mbit/s.");
        }

        return Task.FromResult(r);
    }

    public override Task<EsitoOperazione> ApplicaAsync(Contesto ctx, CancellationToken ct = default)
        => Task.FromResult(Reg.ScriviDword(Reg.ProfiloMultimedia, "NetworkThrottlingIndex", Disattivato)
            ? EsitoOperazione.Ok(Id, "Limitatore disattivato.")
            : EsitoOperazione.Fallita(Id, "Scrittura non riuscita."));

    public override Task<EsitoOperazione> RipristinaAsync(Contesto ctx, string valoreOriginale, CancellationToken ct = default)
    {
        if (valoreOriginale == "ASSENTE")
            return Task.FromResult(Reg.Elimina(Reg.ProfiloMultimedia, "NetworkThrottlingIndex")
                ? EsitoOperazione.Ok(Id, "Valore rimosso, torna al predefinito di Windows.")
                : EsitoOperazione.Fallita(Id, "Rimozione non riuscita."));

        return Task.FromResult(uint.TryParse(valoreOriginale, out uint v)
            && Reg.ScriviDword(Reg.ProfiloMultimedia, "NetworkThrottlingIndex", v)
            ? EsitoOperazione.Ok(Id, $"Ripristinato a {v}.")
            : EsitoOperazione.Fallita(Id, "Ripristino non riuscito."));
    }
}

/// <summary>
/// L'algoritmo di Nagle accorpa i pacchetti piccoli per non sprecare banda.
/// Nei giochi i pacchetti sono quasi tutti piccoli e ognuno è urgente:
/// aspettare per riempirne uno più grande significa aggiungere ritardo.
/// </summary>
public sealed class RilevatoreNagle : RilevatoreBase
{
    public override string Id => "rete.nagle";
    public override string Nome => "Algoritmo di Nagle";
    public override string Categoria => "Rete";

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        string percorso = ctx.Scheda.ChiaveTcpip;
        var ack = Reg.Leggi(percorso, "TcpAckFrequency");
        var noDelay = Reg.Leggi(percorso, "TCPNoDelay");

        bool disattivato = Convert.ToInt64(ack ?? 0L) == 1 && Convert.ToInt64(noDelay ?? 0L) == 1;

        var r = new Referto
        {
            Id = Id,
            Nome = Nome,
            Categoria = Categoria,
            ValoreAttuale = disattivato ? "Disattivato" : "Attivo",
            ValoreConsigliato = "Disattivato",
            ValoreGrezzoOriginale = $"{ack?.ToString() ?? "ASSENTE"}|{noDelay?.ToString() ?? "ASSENTE"}",
            Esito = disattivato ? Esito.Ottimale : Esito.DaMigliorare,
            Rischio = Rischio.Basso,
            RichiedeAdmin = true,
            RichiedeRiavvioPc = true,
            Sintesi = disattivato
                ? "I pacchetti piccoli vengono spediti subito."
                : "Attivo: i pacchetti piccoli aspettano di essere accorpati.",
            Spiegazione =
                "Nagle è una vecchia ottimizzazione del TCP: invece di spedire subito un "
                + "pacchetto minuscolo, aspetta un attimo per vedere se ne arriva un altro "
                + "da unirgli, così da non sprecare intestazioni.\n\n"
                + "Ha senso per chi trasferisce file. Nei giochi ogni pacchetto porta un "
                + "comando o un aggiornamento di posizione ed è urgente di per sé: "
                + "l'attesa si traduce direttamente in ritardo percepito.\n\n"
                + "La modifica agisce solo su questa scheda, non su tutto il sistema.",
            Beneficio = "Comandi e aggiornamenti di posizione partono senza attesa.",
        };

        r.Dettagli.Add($"Chiave: {percorso}");
        r.Dettagli.Add("Diventa effettivo dopo un riavvio del PC.");
        return Task.FromResult(r);
    }

    public override Task<EsitoOperazione> ApplicaAsync(Contesto ctx, CancellationToken ct = default)
    {
        string p = ctx.Scheda.ChiaveTcpip;
        bool ok = Reg.ScriviDword(p, "TcpAckFrequency", 1)
               && Reg.ScriviDword(p, "TCPNoDelay", 1)
               && Reg.ScriviDword(p, "TcpDelAckTicks", 0);

        return Task.FromResult(ok
            ? EsitoOperazione.Ok(Id, "Nagle disattivato su questa scheda (serve il riavvio del PC).")
            : EsitoOperazione.Fallita(Id, "Scrittura non riuscita."));
    }

    public override Task<EsitoOperazione> RipristinaAsync(Contesto ctx, string valoreOriginale, CancellationToken ct = default)
    {
        string p = ctx.Scheda.ChiaveTcpip;
        var parti = valoreOriginale.Split('|');

        void Rimetti(string nome, string? valore)
        {
            if (valore is null || valore == "ASSENTE") Reg.Elimina(p, nome);
            else if (uint.TryParse(valore, out uint v)) Reg.ScriviDword(p, nome, v);
        }

        Rimetti("TcpAckFrequency", parti.ElementAtOrDefault(0));
        Rimetti("TCPNoDelay", parti.ElementAtOrDefault(1));
        Reg.Elimina(p, "TcpDelAckTicks");

        return Task.FromResult(EsitoOperazione.Ok(Id, "Valori originali rimessi."));
    }
}

/// <summary>
/// Impedisce a Windows di spegnere la scheda di rete per risparmiare energia.
/// È la casella "Consenti al computer di spegnere questo dispositivo" in Gestione dispositivi.
/// </summary>
public sealed class RilevatoreGestioneEnergeticaScheda : RilevatoreBase
{
    private const uint Bloccato = 24; // 0x18: niente spegnimento e niente risveglio dalla rete

    public override string Id => "scheda.gestione-energetica";
    public override string Nome => "Spegnimento della scheda per risparmio";
    public override string Categoria => "Scheda · risparmio energetico";

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        if (ctx.Scheda.ChiaveClasse is null)
            return Task.FromResult(NonApplicabile("Chiave di registro della scheda non trovata."));

        var grezzo = Reg.Leggi(ctx.Scheda.ChiaveClasse, "PnPCapabilities");
        long attuale = grezzo is null ? 0 : Convert.ToInt64(grezzo);
        bool giaBloccato = (attuale & 0x18) == 0x18;

        var r = new Referto
        {
            Id = Id,
            Nome = Nome,
            Categoria = Categoria,
            ValoreAttuale = giaBloccato ? "Windows non può spegnerla" : "Windows può spegnerla",
            ValoreConsigliato = "Windows non può spegnerla",
            ValoreGrezzoOriginale = grezzo is null ? "ASSENTE" : attuale.ToString(),
            Esito = giaBloccato ? Esito.Ottimale : Esito.DaMigliorare,
            Rischio = Rischio.Basso,
            RichiedeAdmin = true,
            RichiedeRiavvioPc = true,
            Sintesi = giaBloccato
                ? "La scheda resta sempre alimentata."
                : "Windows può sospendere la scheda quando la ritiene inattiva.",
            Spiegazione =
                "Windows può togliere alimentazione alla scheda di rete quando pensa che "
                + "non serva. Al risveglio la scheda impiega un attimo a tornare operativa, "
                + "e in quell'attimo il traffico si ferma.\n\n"
                + "Su un fisso il risparmio è irrilevante. Su un portatile a batteria "
                + "qualcosa si guadagna, ma il programma non tocca comunque le impostazioni "
                + "a batteria.",
            Beneficio = "Niente pause del traffico dovute alla sospensione della scheda.",
        };

        if (ctx.Portatile)
            r.Dettagli.Add("PC portatile: la modifica riguarda il funzionamento a corrente, "
                         + "il comportamento a batteria non viene toccato.");

        return Task.FromResult(r);
    }

    public override Task<EsitoOperazione> ApplicaAsync(Contesto ctx, CancellationToken ct = default)
    {
        if (ctx.Scheda.ChiaveClasse is null)
            return Task.FromResult(EsitoOperazione.Fallita(Id, "Chiave della scheda non trovata."));

        return Task.FromResult(Reg.ScriviDword(ctx.Scheda.ChiaveClasse, "PnPCapabilities", Bloccato)
            ? EsitoOperazione.Ok(Id, "Spegnimento della scheda impedito (serve il riavvio del PC).")
            : EsitoOperazione.Fallita(Id, "Scrittura non riuscita."));
    }

    public override Task<EsitoOperazione> RipristinaAsync(Contesto ctx, string valoreOriginale, CancellationToken ct = default)
    {
        if (ctx.Scheda.ChiaveClasse is null)
            return Task.FromResult(EsitoOperazione.Fallita(Id, "Chiave della scheda non trovata."));

        if (valoreOriginale == "ASSENTE")
            return Task.FromResult(Reg.Elimina(ctx.Scheda.ChiaveClasse, "PnPCapabilities")
                ? EsitoOperazione.Ok(Id, "Valore rimosso.")
                : EsitoOperazione.Fallita(Id, "Rimozione non riuscita."));

        return Task.FromResult(uint.TryParse(valoreOriginale, out uint v)
            && Reg.ScriviDword(ctx.Scheda.ChiaveClasse, "PnPCapabilities", v)
            ? EsitoOperazione.Ok(Id, $"Ripristinato a {v}.")
            : EsitoOperazione.Fallita(Id, "Ripristino non riuscito."));
    }
}

/// <summary>
/// Delivery Optimization distribuisce gli aggiornamenti di Windows anche verso
/// altri PC. Consuma banda in salita, che è esattamente quella che serve a chi
/// trasmette o gioca.
/// </summary>
public sealed class RilevatoreDeliveryOptimization : RilevatoreBase
{
    private const string Chiave = @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization";

    public override string Id => "banda.delivery-optimization";
    public override string Nome => "Condivisione aggiornamenti Windows";
    public override string Categoria => "Banda";

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        var grezzo = Reg.Leggi(Chiave, "DODownloadMode");
        long? modo = grezzo is null ? null : Convert.ToInt64(grezzo);
        bool disattivato = modo == 0;

        var r = new Referto
        {
            Id = Id,
            Nome = Nome,
            Categoria = Categoria,
            ValoreAttuale = modo switch
            {
                0 => "Solo da Microsoft",
                1 => "Anche dai PC della rete locale",
                2 => "Anche dai PC del dominio",
                3 => "Anche da PC su Internet",
                99 => "Nessuna condivisione automatica",
                _ => "Predefinito di Windows (condivisione attiva)"
            },
            ValoreConsigliato = "Solo da Microsoft",
            ValoreGrezzoOriginale = grezzo is null ? "ASSENTE" : modo!.Value.ToString(),
            Esito = disattivato ? Esito.Ottimale : Esito.DaMigliorare,
            Rischio = Rischio.Nullo,
            RichiedeAdmin = true,
            Sintesi = disattivato
                ? "Gli aggiornamenti non vengono ridistribuiti ad altri PC."
                : "Il PC può caricare aggiornamenti verso altri computer, consumando banda in salita.",
            Spiegazione =
                "Per alleggerire i propri server, Microsoft fa scaricare pezzi di aggiornamento "
                + "da altri PC e usa il tuo per servirne altri. Il traffico in salita è la "
                + "risorsa più scarsa di una connessione domestica ed è quella che serve "
                + "per trasmettere in diretta e per mandare i comandi ai server di gioco.\n\n"
                + "Disattivarlo non impedisce di ricevere gli aggiornamenti: li si scarica "
                + "direttamente da Microsoft, come è sempre stato.",
            Beneficio = "Nessun consumo nascosto della banda in salita.",
        };

        return Task.FromResult(r);
    }

    public override Task<EsitoOperazione> ApplicaAsync(Contesto ctx, CancellationToken ct = default)
        => Task.FromResult(Reg.ScriviDword(Chiave, "DODownloadMode", 0)
            ? EsitoOperazione.Ok(Id, "Condivisione disattivata.")
            : EsitoOperazione.Fallita(Id, "Scrittura non riuscita."));

    public override Task<EsitoOperazione> RipristinaAsync(Contesto ctx, string valoreOriginale, CancellationToken ct = default)
    {
        if (valoreOriginale == "ASSENTE")
            return Task.FromResult(Reg.Elimina(Chiave, "DODownloadMode")
                ? EsitoOperazione.Ok(Id, "Valore rimosso.")
                : EsitoOperazione.Fallita(Id, "Rimozione non riuscita."));

        return Task.FromResult(uint.TryParse(valoreOriginale, out uint v)
            && Reg.ScriviDword(Chiave, "DODownloadMode", v)
            ? EsitoOperazione.Ok(Id, $"Ripristinato a {v}.")
            : EsitoOperazione.Fallita(Id, "Ripristino non riuscito."));
    }
}
