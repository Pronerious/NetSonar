namespace NetSonar.Core.Diagnostica;

/// <summary>
/// Cerca ciò che si mette in mezzo al traffico: programmi che aprono le connessioni
/// cifrate, VPN, firewall in conflitto, proxy. Non modifica nulla.
/// </summary>
public static partial class AnalisiInterferenze
{
    public static async Task<List<Interferenza>> EseguiAsync(
        IProgress<string>? avanzamento = null, CancellationToken ct = default)
    {
        var trovate = new List<Interferenza>();

        avanzamento?.Report("Controllo chi firma i certificati…");
        ValutaTls(await ControllaTlsAsync(ct), trovate);

        avanzamento?.Report("Cerco VPN…");
        await CercaVpnAsync(trovate, ct);

        avanzamento?.Report("Cerco firewall in conflitto…");
        await CercaFirewallAsync(trovate);

        avanzamento?.Report("Controllo le impostazioni proxy…");
        CercaProxy(trovate);

        return trovate;
    }

    // ------------------------------------------------------------------
    // VPN
    // ------------------------------------------------------------------

    private static async Task CercaVpnAsync(List<Interferenza> trovate, CancellationToken ct)
    {
        var tunnel = await Vpn.TunnelAttiviAsync();
        var programmi = Vpn.ProgrammiInEsecuzione();
        string chi = programmi.Count > 0 ? string.Join(", ", programmi) : "programma non riconosciuto";
        var principale = tunnel.FirstOrDefault(t => t.StradaPrincipale);
        var scheda = await Scheda.PrincipaleAsync();

        // Il kill switch si riconosce provando a uscire dalla scheda fisica: il firewall rifiuta l'invio.
        bool killSwitch = scheda is not null
            && (await Icmp.InviaAsync("1.1.1.1", 32, 1500, scheda.Nome, ct: ct)).Esito == EsitoEco.Bloccato;

        if (principale is not null)
        {
            trovate.Add(new Interferenza
            {
                Titolo = "Il traffico passa da una VPN",
                Gravita = tunnel.Count > 1 ? Gravita.Attenzione : Gravita.Informazione,
                Dettaglio = $"{chi}  ·  {string.Join(", ", tunnel.Select(t => $"{t.Nome} (MTU {t.Mtu})"))}"
                          + (killSwitch ? "  ·  kill switch attivo" : ""),
                Spiegazione =
                    "Ogni pacchetto fa un giro in più, fino al server della VPN, prima di raggiungere la destinazione. "
                    + "Per la privacy va bene; per giocare aggiunge latenza."
                    + (tunnel.Count > 1 ? "\n\nCi sono più tunnel accesi insieme: il traffico può prendere strade inattese." : "")
                    + (killSwitch
                        ? "\n\nIl kill switch blocca tutto ciò che non passa dal tunnel. È il motivo per cui, con la VPN "
                          + "accesa, NetSonar non può misurare l'MTU della linea."
                        : ""),
                CosaFare = "Se giochi, prova a escludere il gioco dalla VPN (split tunneling) o a scollegarla. "
                         + "Per un'analisi completa della linea scollegala e premi di nuovo Analizza.",
            });
        }
        else if (killSwitch)
        {
            trovate.Add(new Interferenza
            {
                Titolo = "Un firewall blocca il traffico diretto, ma nessuna VPN è collegata",
                Gravita = Gravita.Problema,
                Dettaglio = chi,
                Spiegazione = "È il comportamento di un kill switch rimasto acceso: finché la VPN non si ricollega, "
                            + "il PC può restare senza Internet.",
                CosaFare = "Ricollega la VPN oppure disattiva il kill switch nelle sue impostazioni.",
            });
        }
        else if (programmi.Count > 1)
        {
            trovate.Add(new Interferenza
            {
                Titolo = $"Ci sono {programmi.Count} programmi VPN in esecuzione",
                Gravita = Gravita.Informazione,
                Dettaglio = chi,
                Spiegazione = "Nessuno è collegato adesso, ma ognuno può cambiare rotte, firewall e DNS quando si attiva.",
                CosaFare = "Se non li usi tutti, disinstalla quelli che non servono.",
            });
        }

        await CercaVerificaFallitaAsync(trovate, principale);
    }

    /// <summary>
    /// NetworkManager controlla da solo se ogni scheda raggiunge Internet; se crede di no la mette
    /// in fondo alle preferenze. Con una VPN è previsto, senza è un sintomo da non ignorare.
    /// </summary>
    private static async Task CercaVerificaFallitaAsync(List<Interferenza> trovate, Tunnel? principale)
    {
        var u = await Sistema.EseguiAsync("nmcli", ["-t", "networking", "connectivity"], 10_000);
        string stato = u.StdOut.Trim();
        if (stato is not ("limited" or "portal" or "none") || principale is not null) return;

        trovate.Add(new Interferenza
        {
            Titolo = stato == "portal" ? "La rete chiede di accedere da una pagina web" : "NetworkManager non riesce a raggiungere Internet",
            Gravita = Gravita.Attenzione,
            Dettaglio = $"stato riportato: {stato}",
            Spiegazione = "Quando la verifica fallisce, NetworkManager considera la scheda inaffidabile e, se ce n'è "
                        + "un'altra, preferisce quella.",
            CosaFare = stato == "portal"
                ? "Apri il browser: dovrebbe comparire la pagina di accesso della rete."
                : "Controlla che un firewall non blocchi le connessioni in uscita e che i DNS rispondano.",
        });
    }

    // ------------------------------------------------------------------
    // Firewall
    // ------------------------------------------------------------------

    private static async Task CercaFirewallAsync(List<Interferenza> trovate)
    {
        var attivi = new List<string>();

        // Il servizio di ufw risulta attivo anche quando il firewall è spento: fa fede il suo file.
        if (Sistema.LeggiFile("/etc/ufw/ufw.conf")?.Split('\n').Any(r => r.Trim() == "ENABLED=yes") == true)
            attivi.Add("ufw");

        foreach (var (servizio, nome) in new[]
                 { ("firewalld", "firewalld"), ("nftables", "nftables"), ("opensnitchd", "OpenSnitch"), ("portmaster", "Portmaster") })
            if ((await Sistema.EseguiAsync("systemctl", ["is-active", servizio], 5_000)).StdOut.Trim() == "active")
                attivi.Add(nome);

        if (attivi.Count < 2) return;

        trovate.Add(new Interferenza
        {
            Titolo = $"Ci sono {attivi.Count} firewall attivi contemporaneamente",
            Gravita = Gravita.Attenzione,
            Dettaglio = string.Join(" + ", attivi),
            Spiegazione =
                "Ognuno scrive le proprie regole senza sapere dell'altro. Un pacchetto deve essere accettato da tutti: "
                + "una porta aperta in uno può restare chiusa per colpa dell'altro, e capire perché diventa difficile.",
            CosaFare = "Scegline uno e disattiva gli altri. Su CachyOS quello previsto è ufw.",
        });
    }

    // ------------------------------------------------------------------
    // Proxy
    // ------------------------------------------------------------------

    private static void CercaProxy(List<Interferenza> trovate)
    {
        var fonti = new List<string>();

        foreach (var nome in new[] { "http_proxy", "https_proxy", "all_proxy", "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" })
            // Solo l'host: l'indirizzo di un proxy può contenere nome utente e password.
            if (Environment.GetEnvironmentVariable(nome) is { Length: > 0 } v)
                fonti.Add($"variabile {nome} ({(Uri.TryCreate(v, UriKind.Absolute, out var uri) ? $"{uri.Host}:{uri.Port}" : "indirizzo non valido")})");

        string kde = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "kioslaverc");
        if (Sistema.LeggiFile(kde)?.Split('\n')
                .FirstOrDefault(r => r.StartsWith("ProxyType=", StringComparison.Ordinal)) is { } riga
            && riga["ProxyType=".Length..].Trim() != "0")
            fonti.Add("impostazioni di KDE");

        if (fonti.Count == 0) return;

        trovate.Add(new Interferenza
        {
            Titolo = "È configurato un proxy",
            Gravita = Gravita.Attenzione,
            Dettaglio = string.Join(", ", fonti),
            Spiegazione =
                "Il traffico web passa per un server intermedio prima di raggiungere Internet. Se non l'hai configurato "
                + "tu di proposito, vale la pena capire chi l'ha fatto: un proxy aggiunge latenza e può vedere tutto "
                + "ciò che non è cifrato.",
            CosaFare = "Se non ti serve: Impostazioni di sistema → Rete → Proxy. Per le variabili d'ambiente controlla "
                     + "/etc/environment e la configurazione della tua shell.",
        });
    }
}
