using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NetSonar.Core;

/// <summary>Lettura e cambio di IP e DNS attraverso il profilo di NetworkManager.</summary>
public static partial class ConfigurazioneRete
{
    private static readonly string[] Proprieta =
    [
        "ipv4.method", "ipv4.addresses", "ipv4.gateway", "ipv4.dns", "ipv4.ignore-auto-dns",
        "ipv6.dns", "ipv6.ignore-auto-dns", "connection.dns-over-tls",
    ];

    /// <summary>Le regole comuni più quelle che valgono solo qui.</summary>
    public static List<string> VerificaCompleta(Richiesta r)
    {
        var problemi = Verifica(r);
        // Con un IP fisso NetworkManager non parla con il DHCP: nessuno fornirebbe i DNS.
        if (!r.IpAutomatico && r.DnsAutomatico)
            problemi.Add("Con un IP fisso il router non può fornire i DNS da solo: scegline uno, "
                       + "oppure scrivi l'indirizzo del router fra quelli personalizzati.");
        return problemi;
    }

    // ------------------------------------------------------------------
    // Lettura
    // ------------------------------------------------------------------

    /// <summary>Fotografa la configurazione attuale, così da poterla rimettere identica se la nuova non funziona.</summary>
    public static async Task<Richiesta> LeggiAttualeAsync(Scheda scheda)
    {
        var p = await NetworkManager.LeggiAsync(scheda.ProfiloUuid, Proprieta);
        var r = new Richiesta
        {
            IpAutomatico = p["ipv4.method"] != "manual",
            DnsAutomatico = p["ipv4.dns"].Length == 0,
            DnsCifrato = p["connection.dns-over-tls"] == "2",
            Grezzo = p,
        };

        var (indirizzo, maschera, gateway) = LeggiIndirizzo(scheda.Nome);
        r.Indirizzo = indirizzo;
        r.Maschera = maschera;
        r.Gateway = p["ipv4.gateway"] is { Length: > 0 } g ? g : gateway;

        // Nel profilo un server può avere accanto il nome del certificato: 1.1.1.1#cloudflare-dns.com
        var dns = r.DnsAutomatico
            ? await NetworkManager.LeggiSchedaAsync(scheda.Nome, "IP4.DNS")
            : p["ipv4.dns"].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select(d => d.Split('#')[0]).ToList();
        r.DnsPrimario = dns.ElementAtOrDefault(0) ?? "";
        r.DnsSecondario = dns.ElementAtOrDefault(1) ?? "";
        return r;
    }

    internal static (string indirizzo, string maschera, string gateway) LeggiIndirizzo(string scheda)
    {
        try
        {
            var p = NetworkInterface.GetAllNetworkInterfaces().First(n => n.Name == scheda).GetIPProperties();
            var ip = p.UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            var gw = p.GatewayAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
            return (ip?.Address.ToString() ?? "", ip?.IPv4Mask.ToString() ?? "255.255.255.0", gw?.Address.ToString() ?? "");
        }
        catch (Exception ex) when (ex is NetworkInformationException or InvalidOperationException)
        {
            return ("", "255.255.255.0", "");
        }
    }

    // ------------------------------------------------------------------
    // Applicazione
    // ------------------------------------------------------------------

    /// <summary>Scrive la configurazione nel profilo e la attiva sulla scheda.</summary>
    internal static async Task<Esito> ApplicaAsync(Scheda scheda, Richiesta r)
    {
        var valori = new Dictionary<string, string>();

        // Si scrive solo ciò che cambia: il profilo può contenere altri indirizzi o DNS che
        // nella finestra non si vedono, e chi cambia il DNS non si aspetta di perderli.
        var attuale = await LeggiAttualeAsync(scheda);
        bool stessoIp = attuale.IpAutomatico == r.IpAutomatico && (r.IpAutomatico || StessoIndirizzo(attuale, r));
        bool stessiDns = attuale.DnsAutomatico == r.DnsAutomatico
            && (r.DnsAutomatico || (attuale.DnsCifrato == r.DnsCifrato
                && attuale.DnsPrimario == r.DnsPrimario.Trim() && attuale.DnsSecondario == r.DnsSecondario.Trim()));

        if (stessoIp)
        {
            // niente da scrivere
        }
        else if (r.IpAutomatico)
        {
            valori["ipv4.method"] = "auto";
            valori["ipv4.gateway"] = "";
            valori["ipv4.addresses"] = "";
        }
        else
        {
            valori["ipv4.method"] = "manual";
            valori["ipv4.addresses"] = $"{r.Indirizzo.Trim()}/{Prefisso(r.Maschera)}";
            valori["ipv4.gateway"] = r.Gateway.Trim();
        }

        // Anche l'IPv6: i server annunciati dal router via IPv6 affiancherebbero quelli scelti
        // qui, e una parte delle richieste continuerebbe ad andare all'operatore.
        if (!stessiDns)
        {
            string ignora = r.DnsAutomatico ? "no" : "yes";
            string nomeTls = ProfiloDns.Riconosci(r.DnsPrimario, r.DnsSecondario)?.NomeTls ?? "";
            bool cifrato = r.DnsCifrato && nomeTls.Length > 0 && !r.DnsAutomatico;

            valori["ipv4.dns"] = r.DnsAutomatico ? "" : string.Join(',',
                new[] { r.DnsPrimario, r.DnsSecondario }.Select(d => d.Trim()).Where(d => d.Length > 0)
                    .Select(d => cifrato ? $"{d}#{nomeTls}" : d));
            valori["ipv4.ignore-auto-dns"] = ignora;
            valori["ipv6.dns"] = "";
            valori["ipv6.ignore-auto-dns"] = ignora;
            valori["connection.dns-over-tls"] = cifrato ? "2" : "-1";
        }

        var esito = new Esito();
        if (valori.Count == 0)
        {
            esito.Riuscita = true;
            esito.Passi.Add("La scheda era già configurata così");
            return esito;
        }
        if (await NetworkManager.ImpostaAsync(scheda.ProfiloUuid, valori) is { } errore)
        {
            esito.Errore = errore;
            return esito;
        }
        esito.Passi.Add($"Profilo «{scheda.ProfiloNome}» aggiornato");

        if (await NetworkManager.RiapplicaAsync(scheda.Nome))
            esito.Passi.Add("Configurazione attivata senza interrompere la connessione");
        else if (await NetworkManager.RiattivaAsync(scheda.ProfiloUuid, scheda.Nome) is { } problema)
            esito.Errore = problema;
        else
            esito.Passi.Add("Connessione riattivata");

        esito.Riuscita = esito.Errore is null;
        return esito;
    }

    private static int Prefisso(string maschera) =>
        IPAddress.Parse(maschera.Trim()).GetAddressBytes().Sum(b => int.PopCount(b));

    // ------------------------------------------------------------------
    // Verifica del collegamento
    // ------------------------------------------------------------------

    /// <summary>
    /// Vero se, entro il tempo indicato, il PC raggiunge Internet e risolve i nomi. Serve a capire
    /// subito se una nuova configurazione lo ha lasciato isolato.
    /// </summary>
    public static async Task<bool> VerificaCollegamentoAsync(Scheda scheda, TimeSpan massimo, CancellationToken ct = default)
    {
        var limite = DateTime.UtcNow + massimo;
        while (DateTime.UtcNow < limite)
        {
            ct.ThrowIfCancellationRequested();
            if (LeggiIndirizzo(scheda.Nome).indirizzo is { Length: > 0 } ip
                && !ip.StartsWith("169.254.", StringComparison.Ordinal)
                && await RaggiungeInternetAsync(await UscitaAsync(scheda), ct) && await RisolveNomiAsync(ct))
                return true;
            await Task.Delay(1000, ct);
        }
        return false;
    }

    /// <summary>
    /// La scheda da cui far uscire la prova: proprio quella modificata, altrimenti con cavo e Wi-Fi
    /// insieme risponderebbe l'altra. Con una VPN la strada resta libera: un kill switch bloccherebbe il resto.
    /// </summary>
    private static async Task<string?> UscitaAsync(Scheda scheda) =>
        (await Vpn.TunnelAttiviAsync()).Any(t => t.StradaPrincipale) ? null : scheda.Nome;

    private static async Task<bool> RaggiungeInternetAsync(string? uscita, CancellationToken ct)
    {
        foreach (var bersaglio in new[] { "1.1.1.1", "8.8.8.8" })
            if ((await Icmp.InviaAsync(bersaglio, 32, 1500, uscita, ct: ct)).Esito == EsitoEco.Risposta) return true;

        // Qualche rete filtra l'ICMP: una connessione TCP vale come prova.
        try
        {
            using var tcp = new TcpClient(AddressFamily.InterNetwork);
            if (uscita is not null) Icmp.Lega(tcp.Client, uscita);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(3000);
            await tcp.ConnectAsync("1.1.1.1", 443, cts.Token);
            return true;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException) { return false; }
    }

    private static async Task<bool> RisolveNomiAsync(CancellationToken ct)
    {
        // Un nome diverso ogni volta: quello già in cache risponderebbe anche con i DNS sbagliati.
        // «Non esiste» è una risposta valida: significa che il server DNS ha risposto.
        string nome = $"netsonar-{Random.Shared.Next():x}.example.com";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(4000);
            await Dns.GetHostAddressesAsync(nome, cts.Token);
            return true;
        }
        catch (SocketException ex) { return ex.SocketErrorCode is SocketError.HostNotFound or SocketError.NoData; }
        catch (OperationCanceledException) { return false; }
    }

    /// <summary>La scadenza dell'indirizzo assegnato dal router; null se è fisso o sconosciuta.</summary>
    internal static async Task<DateTime?> ScadenzaAsync(string scheda)
    {
        foreach (var voce in await NetworkManager.LeggiSchedaAsync(scheda, "DHCP4.OPTION"))
        {
            var c = voce.Split('=', 2, StringSplitOptions.TrimEntries);
            if (c.Length == 2 && c[0] == "expiry" && long.TryParse(c[1], CultureInfo.InvariantCulture, out long s))
                return DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime;
        }
        return null;
    }
}
