using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Win32;

namespace NetSonar.Core;

/// <summary>Una voce del pannello: etichetta chiara, valore, e una riga che spiega cos'è.</summary>
public sealed record Voce(string Etichetta, string Valore, string Spiegazione, bool Evidenzia = false)
{
    public bool Vuoto => string.IsNullOrWhiteSpace(Valore) || Valore == "—";
}

/// <summary>Un gruppo di voci, come appare nel pannello.</summary>
public sealed class Gruppo
{
    public required string Titolo { get; init; }
    public required string Sottotitolo { get; init; }
    public List<Voce> Voci { get; } = new();
}

/// <summary>
/// Tutto quello che mostra "ipconfig /all", più quello che non mostra, raccolto
/// e tradotto in italiano comprensibile. Niente sigle senza spiegazione.
/// </summary>
public static class InfoConnessione
{
    public static List<Gruppo> Raccogli(Scheda scheda)
    {
        var gruppi = new List<Gruppo>();
        NetworkInterface? ni = TrovaInterfaccia(scheda.Guid);

        IPInterfaceProperties? props = null;
        IPv4InterfaceProperties? v4 = null;
        try { props = ni?.GetIPProperties(); v4 = props?.GetIPv4Properties(); } catch { }

        // ---------------- Identità della scheda ----------------
        var g1 = new Gruppo
        {
            Titolo = "La scheda di rete",
            Sottotitolo = "Il pezzo di hardware che collega il PC alla rete"
        };
        var (produttore, versioneDriver, dataDriver) = LeggiDatiDriver(scheda);

        g1.Voci.Add(new Voce("Nome", scheda.Nome,
            "Il nome che Windows da' a questa connessione. Puoi cambiarlo, è solo un'etichetta."));
        g1.Voci.Add(new Voce("Modello", scheda.Descrizione,
            "Il modello del chip di rete montato sul PC."));
        g1.Voci.Add(new Voce("Produttore", produttore,
            "Chi ha scritto il driver. Se compare Microsoft, stai usando il driver generico: "
            + "funziona, ma perdi le impostazioni avanzate del produttore."));
        g1.Voci.Add(new Voce("Versione driver", versioneDriver,
            "La versione del programma che fa funzionare la scheda. Driver vecchi sono una "
            + "causa frequente di problemi intermittenti.", Evidenzia: scheda.DriverGenerico));
        g1.Voci.Add(new Voce("Data driver", dataDriver,
            "Quando è stato pubblicato questo driver."));
        g1.Voci.Add(new Voce("Indirizzo fisico (MAC)", FormattaMac(ni),
            "Il codice di fabbrica della scheda, unico al mondo. Serve al router per "
            + "riconoscere questo PC. A volte va comunicato al provider."));
        g1.Voci.Add(new Voce("Tipo di collegamento", scheda.ECablata ? "Cavo di rete" : scheda.EWiFi ? "Wi-Fi" : "Altro",
            "Il cavo è sempre preferibile per giocare: latenza più bassa e più stabile."));
        gruppi.Add(g1);

        // ---------------- Velocità ----------------
        var g2 = new Gruppo
        {
            Titolo = "Velocità del collegamento",
            Sottotitolo = "Quanto è veloce il tratto fra il PC e il router, non la linea Internet"
        };
        var (rx, tx) = LeggiVelocitaSeparate(scheda);
        g2.Voci.Add(new Voce("In ricezione", Formatta(rx > 0 ? rx : scheda.VelocitaBps),
            "La velocità massima con cui il PC può ricevere dal router."));
        g2.Voci.Add(new Voce("In trasmissione", Formatta(tx > 0 ? tx : scheda.VelocitaBps),
            "La velocità massima con cui il PC può inviare verso il router."));
        g2.Voci.Add(new Voce("Stato", TraduciStato(scheda.Stato),
            "Se il cavo è collegato e il collegamento è attivo."));
        // Letti come li leggono netsh e Get-NetIPInterface, una famiglia per volta:
        // v4.Mtu di .NET resta a 1500 anche quando l'MTU IPv4 è stato abbassato.
        int mtu4 = scheda.LeggiMtu(AddressFamily.InterNetwork);
        int mtu6 = scheda.LeggiMtu(AddressFamily.InterNetworkV6);
        g2.Voci.Add(new Voce("MTU (IPv4)", mtu4 > 0 ? $"{mtu4} byte" : "—",
            "La dimensione massima di un pacchetto. Se è più grande di quella che la linea "
            + "accetta davvero, i pacchetti grossi vengono persi in silenzio: è la causa "
            + "classica dei crash intermittenti nei giochi."));
        if (mtu6 > 0)
            g2.Voci.Add(new Voce("MTU (IPv6)", $"{mtu6} byte",
                "Lo stesso limite per il traffico IPv6, che Windows tiene separato da quello IPv4. "
                + "NetSonar misura e corregge l'IPv4, che è quello usato da giochi e chat vocale."));
        gruppi.Add(g2);

        // ---------------- Indirizzo IP ----------------
        bool dhcp = v4?.IsDhcpEnabled ?? true;
        var g3 = new Gruppo
        {
            Titolo = "Indirizzo IP",
            Sottotitolo = "Il numero che identifica questo PC dentro la rete di casa"
        };
        g3.Voci.Add(new Voce("Assegnazione", dhcp ? "Automatica (DHCP)" : "Manuale (IP fisso)",
            "Automatica significa che è il router a decidere l'indirizzo. Manuale significa "
            + "che l'hai scelto tu e resta sempre lo stesso.", Evidenzia: !dhcp));

        var (ip, maschera) = PrimoIPv4(props);
        g3.Voci.Add(new Voce("Indirizzo IPv4", ip,
            "L'indirizzo di questo PC nella rete locale. Vale solo dentro casa: da Internet "
            + "non è visibile."));
        g3.Voci.Add(new Voce("Maschera di sottorete", maschera,
            "Definisce quanto è grande la rete locale. Quasi sempre 255.255.255.0, "
            + "che permette fino a 254 dispositivi."));
        g3.Voci.Add(new Voce("Gateway predefinito", PrimoGateway(props),
            "L'indirizzo del router: è la porta da cui esce tutto il traffico verso Internet."));

        if (dhcp)
        {
            g3.Voci.Add(new Voce("Server DHCP", Primo(props?.DhcpServerAddresses),
                "Chi ha assegnato l'indirizzo. Di norma è il router stesso."));
            g3.Voci.Add(new Voce("Scadenza assegnazione", DataLease(scheda.Guid),
                "Fino a quando l'indirizzo resta riservato a questo PC. Prima della scadenza "
                + "Windows lo rinnova da solo: non serve fare niente."));
        }
        gruppi.Add(g3);

        // ---------------- DNS ----------------
        bool dnsManuale = DnsImpostatiAMano(scheda.Guid);
        var g4 = new Gruppo
        {
            Titolo = "Server DNS",
            Sottotitolo = "Chi traduce i nomi dei siti negli indirizzi numerici"
        };
        g4.Voci.Add(new Voce("Assegnazione", dnsManuale ? "Manuale" : "Automatica (dal router)",
            "Automatica significa che usi i DNS del tuo operatore. Manuale significa che ne "
            + "hai scelti altri: spesso più veloci e più rispettosi della privacy.",
            Evidenzia: dnsManuale));

        var dns = props?.DnsAddresses?.Where(a => a.AddressFamily == AddressFamily.InterNetwork).ToList()
                  ?? new List<IPAddress>();
        for (int i = 0; i < Math.Max(dns.Count, 1); i++)
        {
            string etichetta = i == 0 ? "Server DNS primario" : $"Server DNS alternativo {i}";
            string valore = i < dns.Count ? dns[i].ToString() : "—";
            string nota = i < dns.Count ? RiconosciDns(dns[i].ToString()) : "";
            g4.Voci.Add(new Voce(etichetta, valore + (nota.Length > 0 ? $"  ({nota})" : ""),
                "Il PC gli chiede a quale indirizzo corrisponde ogni sito che apri. "
                + "Un DNS lento fa sembrare lenta tutta la navigazione."));
        }
        gruppi.Add(g4);

        // ---------------- IPv6 ----------------
        var g5 = new Gruppo
        {
            Titolo = "IPv6",
            Sottotitolo = "Il sistema di indirizzi più recente, affiancato a quello classico"
        };
        bool ipv6Attivo = ni?.Supports(NetworkInterfaceComponent.IPv6) ?? false;
        g5.Voci.Add(new Voce("Stato", ipv6Attivo ? "Attivo" : "Disattivato",
            "Alcuni giochi e servizi lo preferiscono. Se la tua linea non lo fornisce, "
            + "tenerlo attivo non fa danni."));
        var ipv6 = props?.UnicastAddresses?
            .Where(a => a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal)
            .Select(a => a.Address.ToString()).FirstOrDefault();
        g5.Voci.Add(new Voce("Indirizzo IPv6", ipv6 ?? "—",
            "L'indirizzo IPv6 pubblico di questo PC, se l'operatore ne fornisce uno."));
        gruppi.Add(g5);

        return gruppi;
    }

    // ------------------------------------------------------------------
    // Lettura dei singoli dati
    // ------------------------------------------------------------------

    private static NetworkInterface? TrovaInterfaccia(string guid)
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => string.Equals(n.Id, guid, StringComparison.OrdinalIgnoreCase));
        }
        catch { return null; }
    }

    private static (string produttore, string versione, string data) LeggiDatiDriver(Scheda scheda)
    {
        if (scheda.ChiaveClasse is null) return ("—", "—", "—");
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(scheda.ChiaveClasse);
            string p = k?.GetValue("ProviderName") as string ?? "—";
            string v = k?.GetValue("DriverVersion") as string ?? "—";
            string d = FormattaDataDriver(k?.GetValue("DriverDate") as string);
            return (p, v, d);
        }
        catch { return ("—", "—", "—"); }
    }

    /// <summary>
    /// Windows scrive la data del driver come "9-19-2025", cioè mese-giorno-anno.
    /// Interpretarla con le convenzioni locali italiane darebbe il 9 del mese 19,
    /// che non esiste: va letta con il formato invariante e poi riscritta.
    /// </summary>
    private static string FormattaDataDriver(string? grezza)
    {
        if (string.IsNullOrWhiteSpace(grezza)) return "—";

        string[] formati = { "M-d-yyyy", "MM-dd-yyyy", "M/d/yyyy", "MM/dd/yyyy", "yyyy-MM-dd" };
        if (DateTime.TryParseExact(grezza, formati,
                System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var data))
            return data.ToString("dd/MM/yyyy");

        // Ultimo tentativo con le regole invarianti, poi si tiene il grezzo.
        return DateTime.TryParse(grezza, System.Globalization.CultureInfo.InvariantCulture,
                   System.Globalization.DateTimeStyles.None, out data)
            ? data.ToString("dd/MM/yyyy")
            : grezza;
    }

    /// <summary>
    /// Velocità di ricezione e trasmissione separate. Windows le espone solo via WMI;
    /// se non ci riusciamo, il chiamante ripiega sulla velocità unica.
    /// </summary>
    private static (long rx, long tx) LeggiVelocitaSeparate(Scheda scheda)
    {
        try
        {
            using var cercatore = new System.Management.ManagementObjectSearcher(
                @"root\StandardCimv2",
                $"SELECT ReceiveLinkSpeed, TransmitLinkSpeed, InterfaceGuid FROM MSFT_NetAdapter");

            foreach (System.Management.ManagementObject mo in cercatore.Get())
            {
                var g = mo["InterfaceGuid"]?.ToString();
                if (!string.Equals(g, scheda.Guid, StringComparison.OrdinalIgnoreCase)) continue;

                long rx = Convert.ToInt64(mo["ReceiveLinkSpeed"] ?? 0L);
                long tx = Convert.ToInt64(mo["TransmitLinkSpeed"] ?? 0L);
                return (rx, tx);
            }
        }
        catch { }
        return (0, 0);
    }

    private static (string ip, string maschera) PrimoIPv4(IPInterfaceProperties? p)
    {
        try
        {
            foreach (var a in p?.UnicastAddresses ?? (System.Collections.IEnumerable)Array.Empty<object>())
            {
                if (a is UnicastIPAddressInformation u && u.Address.AddressFamily == AddressFamily.InterNetwork)
                    return (u.Address.ToString(), u.IPv4Mask?.ToString() ?? "—");
            }
        }
        catch { }
        return ("—", "—");
    }

    private static string PrimoGateway(IPInterfaceProperties? p)
    {
        try
        {
            foreach (var g in p?.GatewayAddresses ?? (System.Collections.IEnumerable)Array.Empty<object>())
                if (g is GatewayIPAddressInformation gi && gi.Address.AddressFamily == AddressFamily.InterNetwork)
                    return gi.Address.ToString();
        }
        catch { }
        return "—";
    }

    private static string Primo(IPAddressCollection? c)
    {
        try
        {
            foreach (var a in c ?? (System.Collections.IEnumerable)Array.Empty<object>())
                if (a is IPAddress ip && ip.AddressFamily == AddressFamily.InterNetwork)
                    return ip.ToString();
        }
        catch { }
        return "—";
    }

    /// <summary>
    /// .NET non espone la scadenza del lease: la si legge dal registro, dove il client
    /// DHCP di Windows la scrive in secondi dal 1° gennaio 1970 (UTC).
    /// </summary>
    private static string DataLease(string guid)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{guid}");
            if (k?.GetValue("LeaseTerminatesTime") is int grezzo && grezzo != 0)
            {
                var scadenza = DateTimeOffset.FromUnixTimeSeconds(unchecked((uint)grezzo)).ToLocalTime();
                return scadenza.ToString("dddd d MMMM yyyy, 'ore' HH:mm",
                    System.Globalization.CultureInfo.GetCultureInfo("it-IT"));
            }
        }
        catch { }
        return "—";
    }

    /// <summary>
    /// Vero se i DNS sono stati scritti a mano. Il valore NameServer nel registro
    /// è vuoto quando li fornisce il router.
    /// </summary>
    private static bool DnsImpostatiAMano(string guid)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{guid}");
            var v = k?.GetValue("NameServer") as string;
            return !string.IsNullOrWhiteSpace(v);
        }
        catch { return false; }
    }

    /// <summary>Riconosce i DNS pubblici più diffusi, così l'utente sa cosa sta usando.</summary>
    public static string RiconosciDns(string indirizzo) => indirizzo switch
    {
        "1.1.1.1" or "1.0.0.1" => "Cloudflare",
        "8.8.8.8" or "8.8.4.4" => "Google",
        "9.9.9.9" or "149.112.112.112" => "Quad9",
        "208.67.222.222" or "208.67.220.220" => "OpenDNS",
        "76.76.2.0" or "76.76.10.0" => "Control D",
        "94.140.14.14" or "94.140.15.15" => "AdGuard",
        _ when indirizzo.StartsWith("192.168.") || indirizzo.StartsWith("10.")
            || indirizzo.StartsWith("172.") => "il tuo router",
        _ => ""
    };

    private static string FormattaMac(NetworkInterface? ni)
    {
        try
        {
            var b = ni?.GetPhysicalAddress()?.GetAddressBytes();
            if (b is null || b.Length == 0) return "—";
            return string.Join("-", b.Select(x => x.ToString("X2")));
        }
        catch { return "—"; }
    }

    private static string Formatta(long bps) => bps switch
    {
        <= 0 => "—",
        >= 1_000_000_000 => $"{bps / 1_000_000_000.0:0.#} Gbit/s",
        >= 1_000_000 => $"{bps / 1_000_000.0:0.#} Mbit/s",
        _ => $"{bps} bit/s"
    };

    private static string TraduciStato(OperationalStatus s) => s switch
    {
        OperationalStatus.Up => "Collegata e attiva",
        OperationalStatus.Down => "Non collegata (cavo staccato?)",
        OperationalStatus.Dormant => "In attesa",
        OperationalStatus.NotPresent => "Assente",
        OperationalStatus.LowerLayerDown => "Il livello sottostante non funziona",
        OperationalStatus.Testing => "In prova",
        _ => s.ToString()
    };
}
