using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.ServiceProcess;

namespace NetSonar.Core.Diagnostica;

public enum Gravita { Informazione, Attenzione, Problema }

/// <summary>Qualcosa che si frappone fra il PC e Internet.</summary>
public sealed class Interferenza
{
    public required string Titolo { get; init; }
    public required string Dettaglio { get; init; }
    public required Gravita Gravita { get; init; }
    public string Spiegazione { get; init; } = "";
    public string CosaFare { get; init; } = "";
}

/// <summary>Esito del controllo su un singolo sito.</summary>
public sealed record ControlloTls(string Host, bool Raggiunto, string Emittente, bool Intercettato, string? Errore);

/// <summary>
/// Cerca cio' che si mette in mezzo al traffico: antivirus che aprono le connessioni
/// cifrate, VPN dimenticate, doppi firewall, proxy.
///
/// Il controllo più utile è quello sui certificati. Quando un antivirus ispeziona
/// il traffico HTTPS non può leggerlo così com'è: lo decifra e lo ricifra con un
/// proprio certificato. Confrontando chi firma i certificati si scopre chi sta
/// aprendo il traffico, e su quali siti.
/// </summary>
public static class AnalisiInterferenze
{
    /// <summary>Siti usati come sonda: servizi di gioco e voce, più un riferimento neutro.</summary>
    private static readonly (string Host, string Etichetta)[] Sonde =
    {
        ("discord.com",        "Discord"),
        ("steamcommunity.com", "Steam"),
        ("live.twitch.tv",     "Twitch"),
        ("epicgames.com",      "Epic Games"),
        ("riotgames.com",      "Riot Games"),
        ("www.google.com",     "riferimento neutro"),
    };

    /// <summary>Nomi che compaiono negli emittenti dei certificati quando c'è un'ispezione.</summary>
    private static readonly string[] SpieIspezione =
    {
        "ESET", "Kaspersky", "Bitdefender", "Avast", "AVG", "Avira", "Norton", "Symantec",
        "McAfee", "Sophos", "F-Secure", "Dr.Web", "Comodo", "Malwarebytes", "BullGuard",
        "Fortinet", "FortiGate", "Zscaler", "Blue Coat", "Netskope", "Cisco Umbrella",
        "Charles Proxy", "Fiddler", "mitmproxy", "Burp",
    };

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
    // Certificati
    // ------------------------------------------------------------------

    public static async Task<List<ControlloTls>> ControllaTlsAsync(CancellationToken ct = default)
    {
        var risultati = new List<ControlloTls>();

        foreach (var (host, _) in Sonde)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var tcp = new TcpClient();
                var connessione = tcp.ConnectAsync(host, 443, ct).AsTask();
                if (await Task.WhenAny(connessione, Task.Delay(5000, ct)) != connessione)
                {
                    risultati.Add(new ControlloTls(host, false, "", false, "tempo scaduto"));
                    continue;
                }
                await connessione;

                // Accetto qualsiasi certificato di proposito: sto ispezionando chi lo firma,
                // non verificando l'identità del sito.
                using var tls = new SslStream(tcp.GetStream(), false, (_, _, _, _) => true);
                await tls.AuthenticateAsClientAsync(host);

                var cert = tls.RemoteCertificate as X509Certificate2
                           ?? new X509Certificate2(tls.RemoteCertificate!);
                string emittente = LeggiOrganizzazione(cert.Issuer);
                bool intercettato = SpieIspezione.Any(s =>
                    cert.Issuer.Contains(s, StringComparison.OrdinalIgnoreCase));

                risultati.Add(new ControlloTls(host, true, emittente, intercettato, null));
            }
            catch (Exception ex)
            {
                risultati.Add(new ControlloTls(host, false, "", false, ex.Message));
            }
        }

        return risultati;
    }

    /// <summary>
    /// Certificati radice che esistono SOLO quando un programma ispeziona il traffico cifrato.
    /// Sono nomi specifici dei moduli di filtro, non nomi di produttori: cercare "Comodo" o
    /// "Symantec" darebbe falsi positivi, perché sono anche autorita' pubbliche legittime
    /// preinstallate da Windows.
    /// </summary>
    private static readonly (string Modello, string Prodotto)[] RadiciDiIspezione =
    {
        ("ESET SSL Filter",                     "ESET"),
        ("Kaspersky Anti-Virus Personal Root",  "Kaspersky"),
        ("Bitdefender Personal CA",             "Bitdefender"),
        ("avast! Web/Mail Shield",              "Avast"),
        ("AVG Web/Mail Shield",                 "AVG"),
        ("Avira SSL Inspection",                "Avira"),
        ("Dr.Web Anti-virus",                   "Dr.Web"),
        ("Sophos SSL CA",                       "Sophos"),
        ("McAfee Web Gateway",                  "McAfee"),
        ("Malwarebytes",                        "Malwarebytes"),
        ("BullGuard SSL",                       "BullGuard"),
        ("FortiGate CA",                        "Fortinet"),
        ("Zscaler Root CA",                     "Zscaler"),
        ("Blue Coat",                           "Blue Coat"),
        ("Netskope",                            "Netskope"),
        ("Cisco Umbrella",                      "Cisco Umbrella"),
        ("Charles Proxy",                       "Charles Proxy"),
        ("DO_NOT_TRUST_FiddlerRoot",            "Fiddler"),
        ("mitmproxy",                           "mitmproxy"),
        ("PortSwigger",                         "Burp Suite"),
    };

    /// <summary>
    /// Cerca nell'archivio dei certificati attendibili le radici dei filtri SSL.
    /// È il controllo affidabile: la sonda dal vivo dice solo se il traffico DI QUESTO
    /// PROGRAMMA è ispezionato, e molti antivirus filtrano solo le applicazioni che
    /// riconoscono. La radice invece c'è o non c'è, indipendentemente da chi guarda.
    /// </summary>
    private static List<string> CercaRadiciDiIspezione()
    {
        var prodotti = new List<string>();

        foreach (var nomeArchivio in new[] { StoreName.Root, StoreName.CertificateAuthority })
        {
            foreach (var posizione in new[] { StoreLocation.LocalMachine, StoreLocation.CurrentUser })
            {
                try
                {
                    using var archivio = new X509Store(nomeArchivio, posizione);
                    archivio.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);

                    foreach (var cert in archivio.Certificates)
                    {
                        foreach (var (modello, prodotto) in RadiciDiIspezione)
                        {
                            if ((cert.Subject.Contains(modello, StringComparison.OrdinalIgnoreCase)
                              || cert.Issuer.Contains(modello, StringComparison.OrdinalIgnoreCase))
                                && !prodotti.Contains(prodotto))
                            {
                                prodotti.Add(prodotto);
                            }
                        }
                    }
                }
                catch { }
            }
        }

        return prodotti;
    }

    private static void ValutaTls(List<ControlloTls> controlli, List<Interferenza> trovate)
    {
        var intercettati = controlli.Where(c => c.Intercettato).ToList();
        var radici = CercaRadiciDiIspezione();

        // Caso che la sola sonda non vedrebbe: il filtro c'è ma non tocca questo programma.
        if (intercettati.Count == 0 && radici.Count > 0)
        {
            trovate.Add(new Interferenza
            {
                Titolo = $"L'ispezione del traffico cifrato di {string.Join(" e ", radici)} è attiva",
                Gravita = Gravita.Attenzione,
                Dettaglio = "Il certificato del filtro è installato, ma le connessioni di NetSonar non vengono ispezionate.",
                Spiegazione =
                    "Nel sistema è installato il certificato che serve a un programma di sicurezza "
                    + "per aprire e rileggere il traffico cifrato. Le connessioni di NetSonar però "
                    + "passano pulite.\n\n"
                    + "Significa che l'ispezione è selettiva: questi programmi filtrano solo le "
                    + "applicazioni che riconoscono, in genere browser, client di posta e tutto ciò "
                    + "che è basato su Chromium — quindi anche Discord.\n\n"
                    + "È il caso più insidioso, perché colpisce alcune applicazioni e non altre: "
                    + "sono proprio quelle a dare disconnessioni inspiegabili mentre tutto il resto "
                    + "funziona.",
                CosaFare =
                    "Per sapere quali programmi sono davvero ispezionati, apri le impostazioni "
                    + "dell'antivirus alla voce filtro dei protocolli SSL/TLS e guarda l'elenco "
                    + "delle applicazioni. Da lì puoi escludere quelle che ti danno problemi, "
                    + "senza disattivare l'ispezione in generale.",
            });
            return;
        }

        if (intercettati.Count == 0) return;

        string chi = radici.FirstOrDefault()
            ?? intercettati.Select(c => c.Emittente).Distinct().FirstOrDefault()
            ?? "un programma di sicurezza";

        var puliti = controlli.Where(c => c.Raggiunto && !c.Intercettato).Select(c => c.Host).ToList();

        trovate.Add(new Interferenza
        {
            Titolo = $"Il traffico cifrato viene ispezionato da {chi}",
            Gravita = intercettati.Count >= controlli.Count(c => c.Raggiunto) ? Gravita.Attenzione : Gravita.Problema,
            Dettaglio = "Intercettati: " + string.Join(", ", intercettati.Select(c => c.Host))
                      + (puliti.Count > 0 ? "  ·  Puliti: " + string.Join(", ", puliti) : ""),
            Spiegazione =
                "Per controllare il contenuto delle pagine cifrate, alcuni antivirus aprono "
                + "la connessione, la leggono e la richiudono con un certificato proprio. "
                + "Tecnicamente è la stessa cosa che fa un attacco «uomo nel mezzo», "
                + "solo fatta da un programma che hai installato tu.\n\n"
                + "Ogni connessione ispezionata passa per un ulteriore programma prima di "
                + "raggiungere Internet: aggiunge ritardo e diventa un punto in più che "
                + "può rompersi. Quando l'ispezione colpisce solo alcuni servizi e non "
                + "altri, sono proprio quelli a dare disconnessioni inspiegabili.",
            CosaFare = intercettati.Count < controlli.Count(c => c.Raggiunto)
                ? "Nelle impostazioni dell'antivirus, alla voce filtro dei protocolli SSL/TLS, "
                + "aggiungi un'esclusione per le applicazioni colpite. Non serve disattivare "
                + "l'ispezione in generale."
                : "Valuta se l'ispezione del traffico cifrato ti serve davvero: molti "
                + "antivirus la attivano di default e il guadagno in sicurezza è discutibile.",
        });
    }

    private static string LeggiOrganizzazione(string emittente)
    {
        // L'emittente è del tipo: CN=..., O="ESET, spol. s r. o.", C=SK
        foreach (var pezzo in emittente.Split(','))
        {
            var t = pezzo.Trim();
            if (t.StartsWith("O=", StringComparison.OrdinalIgnoreCase))
                return t[2..].Trim('"', ' ');
        }
        foreach (var pezzo in emittente.Split(','))
        {
            var t = pezzo.Trim();
            if (t.StartsWith("CN=", StringComparison.OrdinalIgnoreCase))
                return t[3..].Trim('"', ' ');
        }
        return emittente;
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
