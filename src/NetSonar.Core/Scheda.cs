using System.Net.NetworkInformation;
using Microsoft.Win32;

namespace NetSonar.Core;

/// <summary>
/// Una scheda di rete rilevata sul PC, con tutto quello che serve per agirci sopra.
/// Niente è presunto: ogni campo viene letto dal sistema.
/// </summary>
public sealed class Scheda
{
    /// <summary>GUID dell'interfaccia, es. {A1B2...}. È la chiave per il registro TCP/IP.</summary>
    public required string Guid { get; init; }
    /// <summary>Nome visibile, es. "Ethernet". Varia con la lingua di Windows e con l'utente.</summary>
    public required string Nome { get; init; }
    /// <summary>Descrizione del driver, es. "Realtek PCIe 2.5GbE Family Controller".</summary>
    public required string Descrizione { get; init; }
    public required NetworkInterfaceType Tipo { get; init; }
    public required OperationalStatus Stato { get; init; }
    /// <summary>Velocità del collegamento in bit al secondo. -1 se sconosciuta.</summary>
    public long VelocitaBps { get; init; }
    public bool HaIndirizzoIPv4 { get; init; }
    public bool HaGateway { get; init; }

    /// <summary>
    /// Indice dell'interfaccia IPv4 (es. 3). netsh lo accetta al posto del nome, ed è
    /// più affidabile: il nome cambia con la lingua di Windows e l'utente può rinominarlo.
    /// 0 se sconosciuto.
    /// </summary>
    public int Indice { get; init; }

    /// <summary>
    /// Percorso della chiave di registro della scheda, es.
    /// HKLM\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-...}\0007
    /// Null se non trovata: in quel caso i rilevatori che ne dipendono si disattivano.
    /// </summary>
    public string? ChiaveClasse { get; init; }

    /// <summary>Chiave TCP/IP per interfaccia, dove vivono i parametri Nagle.</summary>
    public string ChiaveTcpip => $@"SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\{Guid}";

    /// <summary>
    /// Vero se sta usando il driver generico di Microsoft invece di quello del produttore.
    /// Col driver generico le proprietà avanzate non esistono e metà delle correzioni
    /// non sono applicabili: va detto all'utente, non nascosto.
    /// </summary>
    public bool DriverGenerico { get; init; }

    public string VelocitaLeggibile => VelocitaBps switch
    {
        <= 0 => "sconosciuta",
        >= 1_000_000_000 => $"{VelocitaBps / 1_000_000_000.0:0.#} Gbps",
        >= 1_000_000 => $"{VelocitaBps / 1_000_000.0:0.#} Mbps",
        _ => $"{VelocitaBps} bps"
    };

    public bool ECablata => Tipo is NetworkInterfaceType.Ethernet
        or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT;

    public bool EWiFi => Tipo == NetworkInterfaceType.Wireless80211;

    public bool EAttiva => Stato == OperationalStatus.Up && HaIndirizzoIPv4;

    public override string ToString() => $"{Nome} — {Descrizione} ({VelocitaLeggibile})";

    // ------------------------------------------------------------------
    // Rilevamento
    // ------------------------------------------------------------------

    private const string ClasseRete = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}";

    /// <summary>
    /// Elenca le schede fisiche del PC, escludendo loopback, tunnel e adattatori virtuali
    /// di VPN che confondono il quadro.
    /// </summary>
    public static List<Scheda> Elenca()
    {
        var risultato = new List<Scheda>();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                continue;

            var desc = ni.Description ?? "";
            if (SembraVirtuale(desc)) continue;

            bool ipv4 = false, gateway = false;
            int indice = 0;
            try
            {
                var p = ni.GetIPProperties();
                foreach (var a in p.UnicastAddresses)
                    if (a.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) ipv4 = true;
                foreach (var g in p.GatewayAddresses)
                    if (g.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork
                        && !g.Address.Equals(System.Net.IPAddress.Any)) gateway = true;
                try { indice = p.GetIPv4Properties()?.Index ?? 0; } catch { }
            }
            catch { }
            if (indice <= 0) indice = InterfacciaIp.Indice(ni.Id);

            var chiave = TrovaChiaveClasse(ni.Id);

            risultato.Add(new Scheda
            {
                Guid = ni.Id,
                Nome = ni.Name,
                Descrizione = desc,
                Tipo = ni.NetworkInterfaceType,
                Stato = ni.OperationalStatus,
                VelocitaBps = SpeedSicura(ni),
                HaIndirizzoIPv4 = ipv4,
                HaGateway = gateway,
                Indice = indice,
                ChiaveClasse = chiave,
                DriverGenerico = chiave is not null && UsaDriverGenerico(chiave),
            });
        }

        return risultato;
    }

    /// <summary>
    /// La scheda su cui ha senso lavorare: quella attiva con gateway, preferendo il cavo
    /// e, a parita', la più veloce. Se non ce n'è nessuna, restituisce null.
    /// </summary>
    public static Scheda? Principale(IEnumerable<Scheda>? elenco = null)
    {
        var schede = (elenco ?? Elenca()).Where(s => s.EAttiva).ToList();
        if (schede.Count == 0) return null;

        return schede
            .OrderByDescending(s => s.HaGateway)
            .ThenByDescending(s => s.ECablata)
            .ThenByDescending(s => s.VelocitaBps)
            .First();
    }

    private static long SpeedSicura(NetworkInterface ni)
    {
        try { return ni.Speed; } catch { return -1; }
    }

    private static bool SembraVirtuale(string descrizione)
    {
        string d = descrizione.ToLowerInvariant();
        string[] spie =
        {
            "virtual", "vmware", "hyper-v", "virtualbox", "tap-", "tun ", "loopback",
            "wan miniport", "teredo", "isatap", "bluetooth", "wi-fi direct",
            "nordlynx", "openvpn", "wireguard", "tailscale", "zerotier", "hamachi",
            "pseudo", "kernel debug", "npcap", "packet scheduler"
        };
        return spie.Any(s => d.Contains(s));
    }

    /// <summary>
    /// Trova la sottochiave di classe confrontando NetCfgInstanceId con il GUID
    /// dell'interfaccia. È l'unico abbinamento affidabile: due schede identiche
    /// hanno la stessa DriverDesc ma GUID diversi.
    /// </summary>
    private static string? TrovaChiaveClasse(string guidInterfaccia)
    {
        try
        {
            using var radice = Registry.LocalMachine.OpenSubKey(ClasseRete);
            if (radice is null) return null;

            foreach (var nome in radice.GetSubKeyNames())
            {
                if (nome.Length != 4 || !nome.All(char.IsDigit)) continue;
                using var sub = radice.OpenSubKey(nome);
                var id = sub?.GetValue("NetCfgInstanceId") as string;
                if (string.Equals(id, guidInterfaccia, StringComparison.OrdinalIgnoreCase))
                    return $@"{ClasseRete}\{nome}";
            }
        }
        catch { }
        return null;
    }

    private static bool UsaDriverGenerico(string chiaveClasse)
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(chiaveClasse);
            var provider = k?.GetValue("ProviderName") as string ?? "";
            return provider.Contains("Microsoft", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------
    // Proprietà avanzate
    // ------------------------------------------------------------------

    /// <summary>
    /// Legge il valore grezzo di una proprietà avanzata dal registro della scheda.
    /// Restituisce null se la proprietà non esiste su questo driver: è il caso normale,
    /// non un errore. Ogni produttore espone nomi diversi.
    /// </summary>
    public string? LeggiProprieta(string chiaveRegistro)
    {
        if (ChiaveClasse is null) return null;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(ChiaveClasse);
            return k?.GetValue(chiaveRegistro)?.ToString();
        }
        catch { return null; }
    }

    /// <summary>Scrive una proprietà avanzata. Richiede privilegi di amministratore.</summary>
    public bool ScriviProprieta(string chiaveRegistro, string valore)
    {
        if (ChiaveClasse is null) return false;
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(ChiaveClasse, writable: true);
            if (k is null) return false;
            k.SetValue(chiaveRegistro, valore, RegistryValueKind.String);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Elenca le proprietà avanzate realmente presenti, leggendo i parametri
    /// dichiarati dal driver sotto Ndi\params. È così che il programma scopre
    /// cosa può toccare su una scheda che non ha mai visto prima.
    /// </summary>
    public Dictionary<string, string> ElencaProprietaDisponibili()
    {
        var risultato = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (ChiaveClasse is null) return risultato;

        try
        {
            using var parametri = Registry.LocalMachine.OpenSubKey($@"{ChiaveClasse}\Ndi\params");
            if (parametri is null) return risultato;

            foreach (var nome in parametri.GetSubKeyNames())
            {
                using var p = parametri.OpenSubKey(nome);
                var etichetta = p?.GetValue("ParamDesc") as string ?? nome;
                risultato[nome] = etichetta;
            }
        }
        catch { }

        return risultato;
    }

    // ------------------------------------------------------------------
    // MTU
    // ------------------------------------------------------------------

    /// <summary>
    /// MTU configurato per la famiglia indicata, letto come lo leggono netsh e
    /// Get-NetIPInterface. -1 se non leggibile. Vedi <see cref="InterfacciaIp"/>
    /// per il perché non si usa IPv4InterfaceProperties.Mtu.
    /// </summary>
    public int LeggiMtu(System.Net.Sockets.AddressFamily famiglia = System.Net.Sockets.AddressFamily.InterNetwork)
        => InterfacciaIp.LeggiMtu(Guid, Indice, famiglia);

    /// <summary>Riavvia la scheda per rendere effettive le proprietà avanzate.</summary>
    public async Task<bool> RiavviaAsync()
    {
        // Per indice quando lo si conosce: non dipende dal nome, che può contenere apostrofi.
        string comando = Indice > 0
            ? $"Get-NetAdapter -InterfaceIndex {Indice} | Restart-NetAdapter -Confirm:$false"
            : $"Restart-NetAdapter -Name '{Nome.Replace("'", "''")}' -Confirm:$false";

        var r = await Sistema.EseguiAsync("powershell.exe",
            $"-NoProfile -NonInteractive -Command \"{comando}\"", 60_000);
        return r.Ok;
    }
}
