using System.ServiceProcess;

namespace NetSonar.Core.Diagnostica;

/// <summary>
/// Cerca cio' che si mette in mezzo al traffico: antivirus che aprono le connessioni
/// cifrate, VPN dimenticate, doppi firewall, proxy.
///
/// Il controllo più utile è quello sui certificati. Quando un antivirus ispeziona
/// il traffico HTTPS non può leggerlo così com'è: lo decifra e lo ricifra con un
/// proprio certificato. Confrontando chi firma i certificati si scopre chi sta
/// aprendo il traffico, e su quali siti.
/// </summary>
public static partial class AnalisiInterferenze
{
    public static async Task<List<Interferenza>> EseguiAsync(
        IProgress<string>? avanzamento = null, CancellationToken ct = default)
    {
        var trovate = new List<Interferenza>();

        avanzamento?.Report("Controllo chi firma i certificati…");
        var controlli = await ControllaTlsAsync(ct);
        ValutaTls(controlli, trovate);

        avanzamento?.Report("Cerco VPN e adattatori virtuali…");
        CercaVpn(trovate);

        avanzamento?.Report("Cerco filtri di rete doppi…");
        CercaFiltriDoppi(trovate);

        avanzamento?.Report("Controllo le impostazioni proxy…");
        CercaProxy(trovate);

        return trovate;
    }

    // ------------------------------------------------------------------
    // VPN e adattatori virtuali
    // ------------------------------------------------------------------

    private static void CercaVpn(List<Interferenza> trovate)
    {
        var spie = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["nordlynx"] = "NordVPN", ["nordvpn"] = "NordVPN",
            ["expressvpn"] = "ExpressVPN", ["surfshark"] = "Surfshark",
            ["protonvpn"] = "Proton VPN", ["wireguard"] = "WireGuard",
            ["openvpn"] = "OpenVPN", ["tap-windows"] = "OpenVPN (TAP)",
            ["tailscale"] = "Tailscale", ["zerotier"] = "ZeroTier",
            ["hamachi"] = "Hamachi", ["cloudflare warp"] = "Cloudflare WARP",
            ["mullvad"] = "Mullvad", ["cyberghost"] = "CyberGhost",
            ["pia "] = "Private Internet Access", ["hotspot shield"] = "Hotspot Shield",
        };

        var presenti = new List<string>();
        try
        {
            foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
            {
                string d = (ni.Description ?? "") + " " + (ni.Name ?? "");
                foreach (var (spia, nome) in spie)
                    if (d.Contains(spia, StringComparison.OrdinalIgnoreCase) && !presenti.Contains(nome))
                        presenti.Add(nome);
            }
        }
        catch { }

        if (presenti.Count == 0) return;

        // Alcune suite installano più di un adattatore: NordVPN ne mette due, uno
        // per il proprio protocollo e uno OpenVPN. Contarli come VPN distinte
        // darebbe un quadro falsato, quindi lo si dice invece di lasciarlo intendere.
        var suite = new Dictionary<string, string[]>
        {
            ["NordVPN"] = new[] { "OpenVPN", "OpenVPN (TAP)", "WireGuard" },
            ["Proton VPN"] = new[] { "OpenVPN", "OpenVPN (TAP)", "WireGuard" },
            ["Surfshark"] = new[] { "OpenVPN", "OpenVPN (TAP)", "WireGuard" },
            ["ExpressVPN"] = new[] { "OpenVPN", "OpenVPN (TAP)" },
            ["CyberGhost"] = new[] { "OpenVPN", "OpenVPN (TAP)" },
            ["Private Internet Access"] = new[] { "OpenVPN", "OpenVPN (TAP)", "WireGuard" },
        };

        string? nota = null;
        foreach (var (principale, accessori) in suite)
        {
            if (!presenti.Contains(principale)) continue;
            var suoi = presenti.Where(p => p != principale && accessori.Contains(p)).ToList();
            if (suoi.Count > 0)
            {
                nota = $"{string.Join(" e ", suoi)} fa parte dell'installazione di {principale}: "
                     + "è la stessa VPN, che installa più di un adattatore.";
                break;
            }
        }

        trovate.Add(new Interferenza
        {
            Titolo = presenti.Count == 1
                ? $"Adattatore di rete virtuale: {presenti[0]}"
                : $"Presenti {presenti.Count} adattatori di rete virtuali",
            Gravita = nota is not null ? Gravita.Informazione
                    : presenti.Count > 1 ? Gravita.Attenzione : Gravita.Informazione,
            Dettaglio = string.Join(", ", presenti) + (nota is not null ? "  —  " + nota : ""),
            Spiegazione =
                "Le VPN installano schede di rete virtuali che restano nel sistema anche "
                + "quando la VPN è disconnessa. Di per sé non fanno danni, ma ogni "
                + "adattatore aggiunge una voce alla tabella di instradamento e, se più "
                + "di uno tenta di diventare la strada predefinita, il traffico può "
                + "prendere percorsi inattesi.\n\n"
                + "Alcune suite VPN installano anche filtri che restano attivi a VPN spenta, "
                + "in particolare i moduli di protezione DNS.",
            CosaFare = "Se non usi più una di queste VPN, disinstallala del tutto invece di "
                     + "lasciarla installata e spenta.",
        });
    }

    // ------------------------------------------------------------------
    // Filtri di rete in cascata
    // ------------------------------------------------------------------

    private static void CercaFiltriDoppi(List<Interferenza> trovate)
    {
        var famiglie = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["ESET"] = new[] { "ekrn", "ekrnEpfw", "epfwwfp" },
            ["Kaspersky"] = new[] { "AVP", "klif", "kltap" },
            ["Bitdefender"] = new[] { "vsserv", "bdredline", "BDVPN" },
            ["Avast"] = new[] { "avast! Antivirus", "aswbIDSAgent" },
            ["AVG"] = new[] { "avgSvc", "avgbIDSAgent" },
            ["Norton"] = new[] { "NortonSecurity", "NSD" },
            ["McAfee"] = new[] { "McAfeeFramework", "mfevtp" },
            ["Sophos"] = new[] { "SophosAgent", "Sophos Endpoint Defense" },
            ["Malwarebytes"] = new[] { "MBAMService" },
            ["NordVPN (protezione)"] = new[] { "nordsec-threatprotection-service", "nordvpn-service" },
            ["Windows Defender Firewall"] = new[] { "mpssvc" },
        };

        var attive = new List<string>();
        foreach (var (nome, servizi) in famiglie)
        {
            foreach (var s in servizi)
            {
                if (ServizioInEsecuzione(s)) { attive.Add(nome); break; }
            }
        }

        // Il firewall di Windows da solo è la normalita': non è una segnalazione.
        var terzi = attive.Where(a => a != "Windows Defender Firewall").ToList();
        if (terzi.Count < 2) return;

        trovate.Add(new Interferenza
        {
            Titolo = $"Ci sono {terzi.Count} filtri di rete attivi contemporaneamente",
            Gravita = Gravita.Attenzione,
            Dettaglio = string.Join(" + ", terzi),
            Spiegazione =
                "Ogni programma di sicurezza si inserisce nella pila di rete di Windows per "
                + "ispezionare il traffico. Quando più di uno lo fa, i pacchetti attraversano "
                + "i filtri in fila, uno dopo l'altro.\n\n"
                + "Non si è protetti il doppio: si raddoppiano i punti in cui qualcosa può "
                + "rompersi, e il traffico UDP dei giochi è quello che ne soffre di più. "
                + "I sintomi tipici sono disconnessioni saltuarie senza alcun errore visibile.",
            CosaFare = "Scegline uno e disattiva la protezione di rete dell'altro, tenendone "
                     + "al più la sola scansione dei file.",
        });
    }

    private static bool ServizioInEsecuzione(string nome)
    {
        try
        {
            using var s = new ServiceController(nome);
            return s.Status == ServiceControllerStatus.Running;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------
    // Proxy
    // ------------------------------------------------------------------

    private static void CercaProxy(List<Interferenza> trovate)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Internet Settings");
            if (k is null) return;

            bool attivo = Convert.ToInt32(k.GetValue("ProxyEnable") ?? 0) == 1;
            string server = k.GetValue("ProxyServer") as string ?? "";
            string autoConf = k.GetValue("AutoConfigURL") as string ?? "";

            if (!attivo && string.IsNullOrWhiteSpace(autoConf)) return;

            trovate.Add(new Interferenza
            {
                Titolo = "È configurato un proxy",
                Gravita = Gravita.Attenzione,
                Dettaglio = attivo ? $"Server: {server}" : $"Configurazione automatica: {autoConf}",
                Spiegazione =
                    "Tutto il traffico web passa per un server intermedio prima di raggiungere "
                    + "Internet. Se non l'hai configurato tu di proposito, potrebbe averlo fatto "
                    + "un programma installato di recente. Un proxy aggiunge latenza e può "
                    + "vedere tutto cio' che non è cifrato.",
                CosaFare = "Se non ti serve: Impostazioni di Windows, Rete e Internet, Proxy, "
                         + "e disattiva la configurazione manuale.",
            });
        }
        catch { }
    }
}
