using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;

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

/// <summary>La ricerca dell'ispezione del traffico cifrato: uguale su ogni sistema.</summary>
public static partial class AnalisiInterferenze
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
}
