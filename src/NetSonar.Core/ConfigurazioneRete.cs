using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Numerics;

namespace NetSonar.Core;

/// <summary>Un insieme di DNS pubblici pronto all'uso, con il motivo per sceglierlo.</summary>
public sealed record ProfiloDns(string Nome, string Primario, string Secondario, string Descrizione)
{
    public static readonly ProfiloDns Automatico =
        new("Automatici (dal router)", "", "",
            "Usa i DNS del tuo operatore. È la scelta predefinita: funziona sempre, "
            + "ma spesso sono i più lenti e registrano le tue visite.");

    public static readonly IReadOnlyList<ProfiloDns> Disponibili = new List<ProfiloDns>
    {
        Automatico,
        new("Cloudflare", "1.1.1.1", "1.0.0.1",
            "Fra i più veloci al mondo. Dichiara di non conservare i registri delle richieste."),
        new("Google", "8.8.8.8", "8.8.4.4",
            "Molto affidabile e diffuso ovunque. Google però vede quali siti apri."),
        new("Quad9", "9.9.9.9", "149.112.112.112",
            "Blocca automaticamente i domini usati da virus e truffe. Leggermente più lento."),
        new("AdGuard", "94.140.14.14", "94.140.15.15",
            "Blocca pubblicita' e tracciatori a livello di rete, in tutte le applicazioni."),
        new("OpenDNS", "208.67.222.222", "208.67.220.220",
            "Storico e stabile, con filtri opzionali per contenuti non adatti ai minori."),
    };

    /// <summary>Il profilo che corrisponde a questi indirizzi, se ce n'è uno.</summary>
    public static ProfiloDns? Riconosci(string primario, string secondario) =>
        Disponibili.FirstOrDefault(p => p != Automatico
            && p.Primario == primario
            && (p.Secondario == secondario || string.IsNullOrWhiteSpace(secondario)));
}

/// <summary>
/// Cambia la configurazione IP e DNS della scheda.
/// Tutto passa da netsh, che è l'unico modo supportato e reversibile.
/// </summary>
public static class ConfigurazioneRete
{
    /// <summary>Come vorremmo che fosse configurata la scheda.</summary>
    public sealed class Richiesta
    {
        /// <summary>Vero per farsi assegnare tutto dal router.</summary>
        public bool IpAutomatico { get; set; } = true;
        public string Indirizzo { get; set; } = "";
        public string Maschera { get; set; } = "255.255.255.0";
        public string Gateway { get; set; } = "";

        public bool DnsAutomatico { get; set; } = true;
        public string DnsPrimario { get; set; } = "";
        public string DnsSecondario { get; set; } = "";
    }

    /// <summary>Esito di un'operazione di configurazione, con i passaggi eseguiti.</summary>
    public sealed class Esito
    {
        public bool Riuscita { get; set; }
        public List<string> Passi { get; } = new();
        public string? Errore { get; set; }
    }

    // ------------------------------------------------------------------
    // Controlli
    // ------------------------------------------------------------------

    /// <summary>
    /// Controlla la richiesta prima di toccare qualsiasi cosa. Una configurazione
    /// sbagliata lascia il PC senza rete, quindi vale la pena essere pignoli.
    /// </summary>
    public static List<string> Verifica(Richiesta r)
    {
        var problemi = new List<string>();

        if (!r.IpAutomatico)
        {
            bool ipOk = ProvaIPv4(r.Indirizzo, out var ip);
            bool mascheraOk = ProvaIPv4(r.Maschera, out var maschera) && MascheraValida(maschera);
            bool gatewayVuoto = string.IsNullOrWhiteSpace(r.Gateway);
            bool gatewayOk = ProvaIPv4(r.Gateway, out var gw);

            if (!ipOk)
                problemi.Add("L'indirizzo IP non è valido. Deve essere nella forma 192.168.1.50");
            else if (!Utilizzabile(ip))
                problemi.Add("Quell'indirizzo IP è riservato e non si può dare a un PC "
                           + "(per esempio 127.x.x.x, 169.254.x.x o oltre 224.x.x.x).");

            if (!mascheraOk)
                problemi.Add("La maschera di sottorete non è valida. Di solito è 255.255.255.0");

            if (gatewayVuoto)
                problemi.Add("Senza gateway il PC non raggiungerà Internet. Di norma è l'indirizzo del router.");
            else if (!gatewayOk)
                problemi.Add("L'indirizzo del gateway non è valido.");

            if (ipOk && mascheraOk)
            {
                if (IndirizzoDiRete(ip, maschera) || IndirizzoBroadcast(ip, maschera))
                    problemi.Add("Quell'indirizzo è il primo o l'ultimo della sottorete, che sono riservati: "
                               + "scegline uno in mezzo.");

                if (gatewayOk)
                {
                    // Errore classico: indirizzo e gateway in reti diverse.
                    if (ip.Equals(gw))
                        problemi.Add("L'indirizzo del PC non può essere uguale a quello del gateway.");
                    else if (!StessaRete(ip, gw, maschera))
                        problemi.Add("L'indirizzo scelto e il gateway non appartengono alla stessa rete: "
                                   + "così il PC non riuscirebbe a raggiungere il router.");
                }
            }
        }

        if (!r.DnsAutomatico)
        {
            if (!ProvaIPv4(r.DnsPrimario, out _))
                problemi.Add("Il DNS primario non è un indirizzo valido.");
            if (!string.IsNullOrWhiteSpace(r.DnsSecondario) && !ProvaIPv4(r.DnsSecondario, out _))
                problemi.Add("Il DNS alternativo non è un indirizzo valido.");
        }

        return problemi;
    }

    /// <summary>
    /// Accetta solo la forma con quattro numeri. IPAddress.TryParse da solo accetta anche
    /// «192.168.1» (che diventa 192.168.0.1) o «10»: un errore di battitura diventerebbe
    /// un indirizzo valido ma sbagliato, e il PC resterebbe senza rete.
    /// </summary>
    public static bool ProvaIPv4(string? testo, out IPAddress indirizzo)
    {
        indirizzo = IPAddress.None;
        var t = (testo ?? "").Trim();
        var parti = t.Split('.');
        if (parti.Length != 4) return false;

        foreach (var p in parti)
            if (p.Length is 0 or > 3 || !p.All(char.IsAsciiDigit) || int.Parse(p) > 255) return false;

        if (!IPAddress.TryParse(t, out var a) || a.AddressFamily != AddressFamily.InterNetwork) return false;
        indirizzo = a;
        return true;
    }

    private static uint ComeNumero(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]);
    }

    /// <summary>Uni contigui seguiti da zeri, da /8 a /30: le uniche maschere sensate per un PC di casa.</summary>
    private static bool MascheraValida(IPAddress maschera)
    {
        uint m = ComeNumero(maschera);
        uint inversa = ~m;
        if ((inversa & (inversa + 1)) != 0) return false;   // uni non contigui
        int prefisso = BitOperations.PopCount(m);
        return prefisso is >= 8 and <= 30;
    }

    private static bool IndirizzoDiRete(IPAddress ip, IPAddress maschera) =>
        (ComeNumero(ip) & ~ComeNumero(maschera)) == 0;

    private static bool IndirizzoBroadcast(IPAddress ip, IPAddress maschera) =>
        (ComeNumero(ip) | ComeNumero(maschera)) == uint.MaxValue;

    private static bool Utilizzabile(IPAddress ip)
    {
        var b = ip.GetAddressBytes();
        return b[0] is not (0 or 127) && b[0] < 224 && !(b[0] == 169 && b[1] == 254);
    }

    private static bool StessaRete(IPAddress a, IPAddress b, IPAddress maschera)
    {
        uint m = ComeNumero(maschera);
        return (ComeNumero(a) & m) == (ComeNumero(b) & m);
    }

    // ------------------------------------------------------------------
    // Applicazione
    // ------------------------------------------------------------------

    /// <summary>Applica la configurazione. Richiede privilegi di amministratore.</summary>
    /// <param name="verifica">Falso solo per rimettere una configurazione salvata così com'era.</param>
    public static async Task<Esito> ApplicaAsync(Scheda scheda, Richiesta r, CancellationToken ct = default, bool verifica = true)
    {
        var esito = new Esito();
        if (verifica)
        {
            var problemi = Verifica(r);
            if (problemi.Count > 0)
            {
                esito.Errore = string.Join(" ", problemi);
                return esito;
            }
        }

        // Indice invece del nome quando si può: il nome cambia con la lingua di Windows
        // e l'utente può rinominarlo con caratteri che netsh interpreta male.
        string nome = scheda.Indice > 0 ? scheda.Indice.ToString() : $"\"{scheda.Nome.Replace("\"", "")}\"";

        // Si tocca solo ciò che cambia: netsh risponde con un errore se gli si chiede
        // di attivare il DHCP dove è già attivo o di rimettere lo stesso indirizzo.
        var attuale = LeggiAttuale(scheda);

        // ---- indirizzo ----
        if (r.IpAutomatico)
        {
            if (attuale.IpAutomatico)
                esito.Passi.Add("Indirizzo IP: era già automatico");
            else
            {
                var u = await Sistema.EseguiAsync("netsh", $"interface ipv4 set address name={nome} source=dhcp", 30_000);
                esito.Passi.Add(u.Ok ? "Indirizzo IP: passato ad assegnazione automatica"
                                     : $"Indirizzo IP: non riuscito ({u.Tutto.Trim()})");
                if (!u.Ok) { esito.Errore = u.Tutto.Trim(); return esito; }
            }
        }
        else if (!attuale.IpAutomatico && StessoIndirizzo(attuale, r))
        {
            esito.Passi.Add($"Indirizzo IP: era già {r.Indirizzo.Trim()}");
        }
        else
        {
            string args = $"interface ipv4 set address name={nome} static {r.Indirizzo.Trim()} {r.Maschera.Trim()}";
            if (!string.IsNullOrWhiteSpace(r.Gateway)) args += $" {r.Gateway.Trim()}";
            var u = await Sistema.EseguiAsync("netsh", args, 30_000);
            esito.Passi.Add(u.Ok ? $"Indirizzo IP fissato a {r.Indirizzo.Trim()}"
                                 : $"Indirizzo IP: non riuscito ({u.Tutto.Trim()})");
            if (!u.Ok) { esito.Errore = u.Tutto.Trim(); return esito; }
        }

        // ---- DNS ----
        if (r.DnsAutomatico)
        {
            if (attuale.DnsAutomatico)
                esito.Passi.Add("DNS: erano già automatici");
            else
            {
                var u = await Sistema.EseguiAsync("netsh", $"interface ipv4 set dnsservers name={nome} source=dhcp", 30_000);
                esito.Passi.Add(u.Ok ? "DNS: passati ad assegnazione automatica"
                                     : $"DNS: non riuscito ({u.Tutto.Trim()})");
                if (!u.Ok) esito.Errore = u.Tutto.Trim();
            }
        }
        else
        {
            var u1 = await Sistema.EseguiAsync("netsh",
                $"interface ipv4 set dnsservers name={nome} static {r.DnsPrimario.Trim()} primary validate=no", 30_000);
            esito.Passi.Add(u1.Ok ? $"DNS primario impostato a {r.DnsPrimario.Trim()}"
                                  : $"DNS primario: non riuscito ({u1.Tutto.Trim()})");
            if (!u1.Ok) esito.Errore = u1.Tutto.Trim();

            if (u1.Ok && !string.IsNullOrWhiteSpace(r.DnsSecondario))
            {
                var u2 = await Sistema.EseguiAsync("netsh",
                    $"interface ipv4 add dnsservers name={nome} {r.DnsSecondario.Trim()} index=2 validate=no", 30_000);
                esito.Passi.Add(u2.Ok ? $"DNS alternativo impostato a {r.DnsSecondario.Trim()}"
                                      : $"DNS alternativo: non riuscito ({u2.Tutto.Trim()})");
                if (!u2.Ok) esito.Errore = u2.Tutto.Trim();
            }
        }

        await Sistema.EseguiAsync("ipconfig", "/flushdns", 15_000);
        esito.Passi.Add("Cache DNS svuotata");

        esito.Riuscita = esito.Errore is null;
        return esito;
    }

    private static bool StessoIndirizzo(Richiesta a, Richiesta b) =>
        a.Indirizzo.Trim() == b.Indirizzo.Trim()
        && a.Maschera.Trim() == b.Maschera.Trim()
        && a.Gateway.Trim() == b.Gateway.Trim();

    /// <summary>Vero se le due configurazioni producono la stessa identica scheda.</summary>
    public static bool Equivalenti(Richiesta a, Richiesta b)
    {
        if (a.IpAutomatico != b.IpAutomatico || a.DnsAutomatico != b.DnsAutomatico) return false;
        if (!a.IpAutomatico && !StessoIndirizzo(a, b)) return false;
        if (!a.DnsAutomatico
            && (a.DnsPrimario.Trim() != b.DnsPrimario.Trim() || a.DnsSecondario.Trim() != b.DnsSecondario.Trim()))
            return false;
        return true;
    }

    /// <summary>Una riga leggibile, per le conferme e per il ripristino.</summary>
    public static string Descrivi(Richiesta r)
    {
        string ip = r.IpAutomatico
            ? "IP automatico"
            : $"IP fisso {r.Indirizzo} (maschera {r.Maschera}, gateway {(string.IsNullOrWhiteSpace(r.Gateway) ? "nessuno" : r.Gateway)})";

        string dns;
        if (r.DnsAutomatico)
            dns = "DNS automatici";
        else
        {
            dns = "DNS " + r.DnsPrimario + (string.IsNullOrWhiteSpace(r.DnsSecondario) ? "" : " e " + r.DnsSecondario);
            var profilo = ProfiloDns.Riconosci(r.DnsPrimario, r.DnsSecondario);
            if (profilo is not null) dns += $" ({profilo.Nome})";
        }

        return $"{ip} · {dns}";
    }

    // ------------------------------------------------------------------
    // Verifica del collegamento
    // ------------------------------------------------------------------

    /// <summary>
    /// Vero se, entro il tempo indicato, la scheda ha un indirizzo valido, raggiunge
    /// Internet e risolve i nomi. Serve a capire subito se una nuova configurazione ha
    /// lasciato il PC isolato, invece di scoprirlo quando non si riesce più ad aprire nulla.
    /// </summary>
    public static async Task<bool> VerificaCollegamentoAsync(Scheda scheda, TimeSpan massimo, CancellationToken ct = default)
    {
        var limite = DateTime.UtcNow + massimo;
        while (DateTime.UtcNow < limite)
        {
            ct.ThrowIfCancellationRequested();
            if (HaIndirizzoUtilizzabile(scheda.Guid) && await RaggiungeInternetAsync() && await RisolveNomiAsync())
                return true;
            await Task.Delay(1500, ct);
        }
        return false;
    }

    private static bool HaIndirizzoUtilizzabile(string guid)
    {
        try
        {
            var ni = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => string.Equals(n.Id, guid, StringComparison.OrdinalIgnoreCase));
            if (ni is null || ni.OperationalStatus != OperationalStatus.Up) return false;

            // 169.254.x.x è l'indirizzo che Windows si dà da solo quando il DHCP non risponde.
            return ni.GetIPProperties().UnicastAddresses.Any(a =>
                a.Address.AddressFamily == AddressFamily.InterNetwork
                && !a.Address.ToString().StartsWith("169.254.", StringComparison.Ordinal));
        }
        catch { return false; }
    }

    private static async Task<bool> RaggiungeInternetAsync()
    {
        foreach (var bersaglio in new[] { "1.1.1.1", "8.8.8.8" })
        {
            try
            {
                using var ping = new Ping();
                if ((await ping.SendPingAsync(bersaglio, 1500)).Status == IPStatus.Success) return true;
            }
            catch { }
        }

        // Qualche rete filtra l'ICMP: una connessione TCP vale come prova.
        try
        {
            using var tcp = new TcpClient();
            using var cts = new CancellationTokenSource(3000);
            await tcp.ConnectAsync("1.1.1.1", 443, cts.Token);
            return true;
        }
        catch { return false; }
    }

    private static async Task<bool> RisolveNomiAsync()
    {
        try
        {
            using var cts = new CancellationTokenSource(4000);
            var indirizzi = await Dns.GetHostAddressesAsync("www.microsoft.com", cts.Token);
            return indirizzi.Length > 0;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------
    // Lettura
    // ------------------------------------------------------------------

    /// <summary>
    /// Fotografa la configurazione attuale, così da poterla rimettere identica
    /// se la nuova non funziona.
    /// </summary>
    public static Richiesta LeggiAttuale(Scheda scheda)
    {
        var r = new Richiesta();
        try
        {
            var ni = NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => string.Equals(n.Id, scheda.Guid, StringComparison.OrdinalIgnoreCase));
            if (ni is null) return r;

            var p = ni.GetIPProperties();
            var v4 = p.GetIPv4Properties();
            r.IpAutomatico = v4?.IsDhcpEnabled ?? true;

            var uni = p.UnicastAddresses.FirstOrDefault(a =>
                a.Address.AddressFamily == AddressFamily.InterNetwork);
            if (uni is not null)
            {
                r.Indirizzo = uni.Address.ToString();
                r.Maschera = uni.IPv4Mask?.ToString() ?? "255.255.255.0";
            }

            var gw = p.GatewayAddresses.FirstOrDefault(g =>
                g.Address.AddressFamily == AddressFamily.InterNetwork);
            r.Gateway = gw?.Address.ToString() ?? "";

            var dns = p.DnsAddresses
                .Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString()).ToList();
            r.DnsPrimario = dns.ElementAtOrDefault(0) ?? "";
            r.DnsSecondario = dns.ElementAtOrDefault(1) ?? "";

            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{scheda.Guid}");
            r.DnsAutomatico = string.IsNullOrWhiteSpace(k?.GetValue("NameServer") as string);
        }
        catch { }
        return r;
    }
}
