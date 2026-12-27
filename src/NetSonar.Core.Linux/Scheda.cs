using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace NetSonar.Core;

/// <summary>
/// Una scheda di rete fisica del PC, con tutto quello che serve per agirci sopra.
/// Niente è presunto: ogni campo viene letto dal kernel, da udev o da NetworkManager.
/// </summary>
public sealed partial class Scheda
{
    /// <summary>Nome dell'interfaccia, es. "eno1".</summary>
    public required string Nome { get; init; }
    /// <summary>Modello leggibile, es. "Realtek RTL8125 2.5GbE Controller".</summary>
    public required string Descrizione { get; init; }
    public string Driver { get; init; } = "";
    public bool EWiFi { get; init; }
    public bool ECablata => !EWiFi;
    public bool Collegata { get; init; }
    /// <summary>Velocità del collegamento in bit al secondo. -1 se sconosciuta.</summary>
    public long VelocitaBps { get; init; }
    public bool HaIndirizzoIPv4 { get; init; }
    public bool HaGateway { get; init; }

    /// <summary>Il profilo di NetworkManager attivo su questa scheda; vuoto se non la gestisce lui.</summary>
    public string ProfiloUuid { get; init; } = "";
    public string ProfiloNome { get; init; } = "";
    public bool HaProfilo => ProfiloUuid.Length > 0;

    public bool EAttiva => Collegata && HaIndirizzoIPv4;

    private string Sys => "/sys/class/net/" + Nome;

    public string VelocitaLeggibile => VelocitaBps switch
    {
        <= 0 => "sconosciuta",
        >= 1_000_000_000 => $"{VelocitaBps / 1_000_000_000.0:0.#} Gbps",
        _ => $"{VelocitaBps / 1_000_000.0:0.#} Mbps",
    };

    public override string ToString() => $"{Nome} — {Descrizione} ({VelocitaLeggibile})";

    public int LeggiMtu() => (int)Sistema.LeggiNumero(Sys + "/mtu", -1);
    public int LeggiMtuIPv6() => (int)Sistema.LeggiNumero($"/proc/sys/net/ipv6/conf/{Nome}/mtu", -1);

    /// <summary>Un contatore della scheda dall'avvio del PC, es. "rx_crc_errors".</summary>
    public long Statistica(string nome) => Sistema.LeggiNumero($"{Sys}/statistics/{nome}");

    // ------------------------------------------------------------------
    // Rilevamento
    // ------------------------------------------------------------------

    /// <summary>Elenca le schede fisiche: ponti, tunnel e interfacce di macchine virtuali non hanno un dispositivo dietro.</summary>
    public static async Task<List<Scheda>> ElencaAsync()
    {
        var risultato = new List<Scheda>();
        var profili = await NetworkManager.ProfiliAttiviAsync();

        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            string sys = "/sys/class/net/" + ni.Name;
            if (!Directory.Exists(sys + "/device") || Sistema.LeggiFile(sys + "/type") != "1") continue;

            bool ipv4 = false, gateway = false;
            try
            {
                var p = ni.GetIPProperties();
                ipv4 = p.UnicastAddresses.Any(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
                gateway = p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                      && !g.Address.Equals(IPAddress.Any));
            }
            catch (NetworkInformationException) { }

            bool wifi = Directory.Exists(sys + "/phy80211");
            profili.TryGetValue(ni.Name, out var profilo);

            risultato.Add(new Scheda
            {
                Nome = ni.Name,
                Descrizione = LeggiModello(sys),
                Driver = Path.GetFileName(new DirectoryInfo(sys + "/device/driver").ResolveLinkTarget(true)?.FullName ?? ""),
                EWiFi = wifi,
                Collegata = Sistema.LeggiFile(sys + "/operstate") == "up",
                VelocitaBps = wifi
                    ? await VelocitaWifiAsync(ni.Name)
                    : Sistema.LeggiNumero(sys + "/speed", -1) is > 0 and var mbit ? mbit * 1_000_000 : -1,
                HaIndirizzoIPv4 = ipv4,
                HaGateway = gateway,
                ProfiloUuid = profilo?.Uuid ?? "",
                ProfiloNome = profilo?.Nome ?? "",
            });
        }

        return risultato;
    }

    /// <summary>
    /// La scheda su cui ha senso lavorare: quella attiva con gateway, preferendo il cavo
    /// e, a parità, la più veloce. Se non ce n'è nessuna, restituisce null.
    /// </summary>
    public static Scheda? Principale(IEnumerable<Scheda> elenco) => elenco
        .Where(s => s.EAttiva)
        .OrderByDescending(s => s.HaGateway)
        .ThenByDescending(s => s.ECablata)
        .ThenByDescending(s => s.VelocitaBps)
        .FirstOrDefault();

    public static async Task<Scheda?> PrincipaleAsync() => Principale(await ElencaAsync());

    /// <summary>Il nome del chip, che udev ha già cercato nel proprio archivio dell'hardware.</summary>
    private static string LeggiModello(string sys)
    {
        string produttore = "", modello = "";
        try
        {
            foreach (var riga in File.ReadLines("/run/udev/data/n" + Sistema.LeggiFile(sys + "/ifindex")))
            {
                if (riga.StartsWith("E:ID_VENDOR_FROM_DATABASE=", StringComparison.Ordinal)) produttore = riga.Split('=', 2)[1];
                else if (riga.StartsWith("E:ID_MODEL_FROM_DATABASE=", StringComparison.Ordinal)) modello = riga.Split('=', 2)[1];
            }
        }
        catch (IOException) { }

        // «Realtek Semiconductor Co., Ltd.» → «Realtek»
        produttore = produttore.Split(' ')[0].TrimEnd(',');
        if (modello.Length == 0) return produttore.Length > 0 ? $"Scheda di rete {produttore}" : "Scheda di rete";
        return modello.StartsWith(produttore, StringComparison.OrdinalIgnoreCase) ? modello : $"{produttore} {modello}";
    }

    private static async Task<long> VelocitaWifiAsync(string nome)
    {
        var u = await Sistema.EseguiAsync("iw", ["dev", nome, "link"], 5_000);
        var m = BitrateWifi().Match(u.StdOut);
        return m.Success ? (long)(double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) * 1_000_000) : -1;
    }

    [GeneratedRegex(@"tx bitrate: ([\d.]+) MBit/s")] private static partial Regex BitrateWifi();
}
