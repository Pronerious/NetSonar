using System.Net;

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

    /// <summary>
    /// Controlla la richiesta prima di toccare qualsiasi cosa. Una configurazione
    /// sbagliata lascia il PC senza rete, quindi vale la pena essere pignoli.
    /// </summary>
    public static List<string> Verifica(Richiesta r)
    {
        var problemi = new List<string>();

        if (!r.IpAutomatico)
        {
            if (!IPAddress.TryParse(r.Indirizzo, out var ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
                problemi.Add("L'indirizzo IP non è valido. Deve essere nella forma 192.168.1.50");

            if (!IPAddress.TryParse(r.Maschera, out _))
                problemi.Add("La maschera di sottorete non è valida. Di solito è 255.255.255.0");

            if (!string.IsNullOrWhiteSpace(r.Gateway) && !IPAddress.TryParse(r.Gateway, out _))
                problemi.Add("L'indirizzo del gateway non è valido.");

            if (string.IsNullOrWhiteSpace(r.Gateway))
                problemi.Add("Senza gateway il PC non raggiungera' Internet. Di norma è l'indirizzo del router.");

            // Errore classico: indirizzo e gateway in reti diverse.
            if (IPAddress.TryParse(r.Indirizzo, out var a) && IPAddress.TryParse(r.Gateway, out var g)
                && IPAddress.TryParse(r.Maschera, out var m) && !StessaRete(a, g, m))
                problemi.Add("L'indirizzo scelto e il gateway non appartengono alla stessa rete: "
                           + "così il PC non riuscirebbe a raggiungere il router.");
        }

        if (!r.DnsAutomatico)
        {
            if (!IPAddress.TryParse(r.DnsPrimario, out _))
                problemi.Add("Il DNS primario non è un indirizzo valido.");
            if (!string.IsNullOrWhiteSpace(r.DnsSecondario) && !IPAddress.TryParse(r.DnsSecondario, out _))
                problemi.Add("Il DNS alternativo non è un indirizzo valido.");
        }

        return problemi;
    }

    private static bool StessaRete(IPAddress a, IPAddress b, IPAddress maschera)
    {
        var ba = a.GetAddressBytes();
        var bb = b.GetAddressBytes();
        var bm = maschera.GetAddressBytes();
        if (ba.Length != 4 || bb.Length != 4 || bm.Length != 4) return true;
        for (int i = 0; i < 4; i++)
            if ((ba[i] & bm[i]) != (bb[i] & bm[i])) return false;
        return true;
    }

    /// <summary>Applica la configurazione. Richiede privilegi di amministratore.</summary>
    public static async Task<Esito> ApplicaAsync(Scheda scheda, Richiesta r, CancellationToken ct = default)
    {
        var esito = new Esito();
        var problemi = Verifica(r);
        if (problemi.Count > 0)
        {
            esito.Errore = string.Join(" ", problemi);
            return esito;
        }

        string nome = scheda.Nome.Replace("\"", "");

        // ---- indirizzo ----
        if (r.IpAutomatico)
        {
            var u = await Sistema.EseguiAsync("netsh", $"interface ipv4 set address name=\"{nome}\" source=dhcp", 30_000);
            esito.Passi.Add(u.Ok ? "Indirizzo IP: passato ad assegnazione automatica"
                                 : $"Indirizzo IP: non riuscito ({u.Tutto.Trim()})");
            if (!u.Ok) { esito.Errore = u.Tutto.Trim(); return esito; }
        }
        else
        {
            string args = $"interface ipv4 set address name=\"{nome}\" static {r.Indirizzo} {r.Maschera}";
            if (!string.IsNullOrWhiteSpace(r.Gateway)) args += $" {r.Gateway}";
            var u = await Sistema.EseguiAsync("netsh", args, 30_000);
            esito.Passi.Add(u.Ok ? $"Indirizzo IP fissato a {r.Indirizzo}"
                                 : $"Indirizzo IP: non riuscito ({u.Tutto.Trim()})");
            if (!u.Ok) { esito.Errore = u.Tutto.Trim(); return esito; }
        }

        // ---- DNS ----
        if (r.DnsAutomatico)
        {
            var u = await Sistema.EseguiAsync("netsh", $"interface ipv4 set dnsservers name=\"{nome}\" source=dhcp", 30_000);
            esito.Passi.Add(u.Ok ? "DNS: passati ad assegnazione automatica"
                                 : $"DNS: non riuscito ({u.Tutto.Trim()})");
        }
        else
        {
            var u1 = await Sistema.EseguiAsync("netsh",
                $"interface ipv4 set dnsservers name=\"{nome}\" static {r.DnsPrimario} primary validate=no", 30_000);
            esito.Passi.Add(u1.Ok ? $"DNS primario impostato a {r.DnsPrimario}"
                                  : $"DNS primario: non riuscito ({u1.Tutto.Trim()})");

            if (!string.IsNullOrWhiteSpace(r.DnsSecondario))
            {
                var u2 = await Sistema.EseguiAsync("netsh",
                    $"interface ipv4 add dnsservers name=\"{nome}\" {r.DnsSecondario} index=2 validate=no", 30_000);
                esito.Passi.Add(u2.Ok ? $"DNS alternativo impostato a {r.DnsSecondario}"
                                      : $"DNS alternativo: non riuscito ({u2.Tutto.Trim()})");
            }
        }

        await Sistema.EseguiAsync("ipconfig", "/flushdns", 15_000);
        esito.Passi.Add("Cache DNS svuotata");

        esito.Riuscita = true;
        return esito;
    }

    /// <summary>
    /// Fotografa la configurazione attuale, così da poterla rimettere identica
    /// se la nuova non funziona.
    /// </summary>
    public static Richiesta LeggiAttuale(Scheda scheda)
    {
        var r = new Richiesta();
        try
        {
            var ni = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
                .FirstOrDefault(n => string.Equals(n.Id, scheda.Guid, StringComparison.OrdinalIgnoreCase));
            if (ni is null) return r;

            var p = ni.GetIPProperties();
            var v4 = p.GetIPv4Properties();
            r.IpAutomatico = v4?.IsDhcpEnabled ?? true;

            var uni = p.UnicastAddresses.FirstOrDefault(a =>
                a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            if (uni is not null)
            {
                r.Indirizzo = uni.Address.ToString();
                r.Maschera = uni.IPv4Mask?.ToString() ?? "255.255.255.0";
            }

            var gw = p.GatewayAddresses.FirstOrDefault(g =>
                g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork);
            r.Gateway = gw?.Address.ToString() ?? "";

            var dns = p.DnsAddresses
                .Where(a => a.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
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
