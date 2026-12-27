using System.Text.Json;

namespace NetSonar.Core;

/// <summary>Un'interfaccia VPN accesa in questo momento.</summary>
/// <param name="StradaPrincipale">Vero se il traffico verso Internet passa di qui.</param>
public sealed record Tunnel(string Nome, int Mtu, bool StradaPrincipale);

/// <summary>
/// Riconosce le VPN. Su Linux chi usa WireGuard o un client commerciale non cambia la rotta
/// predefinita ma aggiunge regole di instradamento: guardare «ip route» non basta, bisogna
/// chiedere al kernel da dove farebbe uscire davvero un pacchetto.
/// </summary>
public static class Vpn
{
    private static readonly (string Processo, string Nome)[] Programmi =
    [
        ("expressvpn", "ExpressVPN"), ("nordvpn", "NordVPN"), ("mullvad", "Mullvad"),
        ("protonvpn", "Proton VPN"), ("proton.vpn", "Proton VPN"), ("surfshark", "Surfshark"),
        ("windscribe", "Windscribe"), ("cyberghost", "CyberGhost"), ("pia-daemon", "Private Internet Access"),
        ("warp-svc", "Cloudflare WARP"), ("tailscaled", "Tailscale"), ("zerotier-one", "ZeroTier"),
        ("hamachid", "Hamachi"), ("openvpn", "OpenVPN"),
    ];

    public static async Task<List<Tunnel>> TunnelAttiviAsync()
    {
        string? uscita = await UscitaAsync("1.1.1.1");
        var trovati = new List<Tunnel>();

        foreach (var cartella in Directory.EnumerateDirectories("/sys/class/net"))
        {
            string nome = Path.GetFileName(cartella);
            // tun_flags: 1 = tunnel IP, 2 = scheda virtuale Ethernet, che usano le macchine virtuali.
            var bit = Sistema.LeggiFile(cartella + "/tun_flags");
            bool tun = bit is not null && (Convert.ToInt32(bit, 16) & 0xF) == 1;
            bool wireguard = Sistema.LeggiFile(cartella + "/uevent")?.Contains("DEVTYPE=wireguard") == true;
            bool ppp = Sistema.LeggiFile(cartella + "/type") == "512";
            if (!tun && !wireguard && !ppp) continue;
            if (Sistema.LeggiFile(cartella + "/carrier") != "1") continue;

            trovati.Add(new Tunnel(nome, (int)Sistema.LeggiNumero(cartella + "/mtu"), nome == uscita));
        }
        return trovati;
    }

    /// <summary>I programmi VPN in esecuzione, anche se non collegati.</summary>
    public static List<string> ProgrammiInEsecuzione()
    {
        var processi = Sistema.Processi();
        return Programmi
            .Where(p => processi.Any(x => x.StartsWith(p.Processo, StringComparison.OrdinalIgnoreCase)))
            .Select(p => p.Nome).Distinct().ToList();
    }

    /// <summary>L'interfaccia da cui il kernel spedirebbe un pacchetto verso l'indirizzo dato.</summary>
    private static async Task<string?> UscitaAsync(string indirizzo)
    {
        var u = await Sistema.EseguiAsync("ip", ["-j", "route", "get", indirizzo], 5_000);
        if (!u.Ok) return null;
        try
        {
            using var doc = JsonDocument.Parse(u.StdOut);
            return doc.RootElement[0].GetProperty("dev").GetString();
        }
        catch { return null; }
    }
}
