using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text.Json.Serialization;

namespace NetSonar.Core;

/// <summary>Un insieme di DNS pubblici pronto all'uso, con il motivo per sceglierlo.</summary>
public sealed record ProfiloDns(string Nome, string Primario, string Secondario, string Descrizione)
{
    /// <summary>
    /// Il nome sul certificato del server, necessario per cifrare le richieste (DNS-over-TLS)
    /// sapendo con chi si parla. Usato dalla versione Linux.
    /// </summary>
    public string NomeTls { get; init; } = "";

    public static readonly ProfiloDns Automatico =
        new("Automatici (dal router)", "", "",
            "Usa i DNS del tuo operatore. È la scelta predefinita: funziona sempre, "
            + "ma spesso sono i più lenti e registrano le tue visite.");

    public static readonly IReadOnlyList<ProfiloDns> Disponibili = new List<ProfiloDns>
    {
        Automatico,
        new("Cloudflare", "1.1.1.1", "1.0.0.1",
            "Fra i più veloci al mondo. Dichiara di non conservare i registri delle richieste.") { NomeTls = "cloudflare-dns.com" },
        new("Google", "8.8.8.8", "8.8.4.4",
            "Molto affidabile e diffuso ovunque. Google però vede quali siti apri.") { NomeTls = "dns.google" },
        new("Quad9", "9.9.9.9", "149.112.112.112",
            "Blocca automaticamente i domini usati da virus e truffe. Leggermente più lento.") { NomeTls = "dns.quad9.net" },
        new("AdGuard", "94.140.14.14", "94.140.15.15",
            "Blocca pubblicita' e tracciatori a livello di rete, in tutte le applicazioni.") { NomeTls = "dns.adguard-dns.com" },
        new("OpenDNS", "208.67.222.222", "208.67.220.220",
            "Storico e stabile, con filtri opzionali per contenuti non adatti ai minori."),
    };

    /// <summary>Il profilo che corrisponde a questi indirizzi, se ce n'è uno.</summary>
    public static ProfiloDns? Riconosci(string primario, string secondario) =>
        Disponibili.FirstOrDefault(p => p != Automatico
            && p.Primario == primario
            && (p.Secondario == secondario || string.IsNullOrWhiteSpace(secondario)));
}

/// <summary>Le regole su indirizzi e DNS, uguali su ogni sistema: cosa è valido, cosa è equivalente, come si racconta.</summary>
public static partial class ConfigurazioneRete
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

        /// <summary>Vero se le richieste DNS viaggiano cifrate (DNS-over-TLS). Solo Linux.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool DnsCifrato { get; set; }

        /// <summary>
        /// Le proprietà del profilo di rete così com'erano, per rimetterle identiche: un profilo
        /// può contenere più di quanto si veda nei campi qui sopra. Solo Linux.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public Dictionary<string, string>? Grezzo { get; set; }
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

    private static bool StessoIndirizzo(Richiesta a, Richiesta b) =>
        a.Indirizzo.Trim() == b.Indirizzo.Trim()
        && a.Maschera.Trim() == b.Maschera.Trim()
        && a.Gateway.Trim() == b.Gateway.Trim();

    /// <summary>Vero se le due configurazioni producono la stessa identica scheda.</summary>
    public static bool Equivalenti(Richiesta a, Richiesta b)
    {
        if (a.IpAutomatico != b.IpAutomatico || a.DnsAutomatico != b.DnsAutomatico) return false;
        if (!a.IpAutomatico && !StessoIndirizzo(a, b)) return false;
        if (!a.DnsAutomatico && a.DnsCifrato != b.DnsCifrato) return false;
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
            if (r.DnsCifrato) dns += ", cifrati";
        }

        return $"{ip} · {dns}";
    }
}
