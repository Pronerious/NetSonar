using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Numerics;

namespace NetSonar.Core;

/// <summary>
/// Cambia la configurazione IP e DNS della scheda.
/// Tutto passa da netsh, che è l'unico modo supportato e reversibile.
/// </summary>
public static partial class ConfigurazioneRete
{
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
