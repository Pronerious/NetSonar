using System.Globalization;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace NetSonar.Core;

/// <summary>
/// Quello che mostrano «ip», «nmcli» e «resolvectl» messi insieme, raccolto
/// e tradotto in italiano comprensibile. Niente sigle senza spiegazione.
/// </summary>
public static partial class InfoConnessione
{
    public static async Task<List<Gruppo>> RaccogliAsync(Scheda scheda)
    {
        var props = NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.Name == scheda.Nome);
        var ip = props?.GetIPProperties();
        ConfigurazioneRete.Richiesta? rete = scheda.HaProfilo ? await ConfigurazioneRete.LeggiAttualeAsync(scheda) : null;
        var tunnel = (await Vpn.TunnelAttiviAsync()).FirstOrDefault(t => t.StradaPrincipale);

        var gruppi = new List<Gruppo>();

        // ---------------- Scheda ----------------
        var g1 = new Gruppo { Titolo = "La scheda di rete", Sottotitolo = "Il pezzo di hardware che collega il PC alla rete" };
        g1.Voci.Add(new Voce("Nome", scheda.Nome, "Il nome che il kernel dà alla scheda, in base a dove è montata."));
        g1.Voci.Add(new Voce("Modello", scheda.Descrizione, "Il modello del chip di rete montato sul PC."));
        g1.Voci.Add(new Voce("Driver", scheda.Driver.Length > 0 ? scheda.Driver : "—",
            "Il modulo del kernel che fa funzionare la scheda. Si aggiorna insieme al kernel: non c'è niente da scaricare."));
        g1.Voci.Add(new Voce("Profilo di rete", scheda.HaProfilo ? scheda.ProfiloNome : "nessuno",
            "Il profilo di NetworkManager in uso. È lo stesso che vedi nelle impostazioni di sistema, "
            + "ed è lì che NetSonar salva le correzioni."));
        g1.Voci.Add(new Voce("Indirizzo fisico (MAC)", FormattaMac(props),
            "Il codice di fabbrica della scheda. Serve al router per riconoscere questo PC."));
        g1.Voci.Add(new Voce("Tipo di collegamento", scheda.ECablata ? "Cavo di rete" : "Wi-Fi",
            "Il cavo è sempre preferibile per giocare: latenza più bassa e più stabile."));
        gruppi.Add(g1);

        // ---------------- Velocità ----------------
        var g2 = new Gruppo
        {
            Titolo = "Velocità del collegamento",
            Sottotitolo = "Quanto è veloce il tratto fra il PC e il router, non la linea Internet",
        };
        g2.Voci.Add(new Voce("Velocità", scheda.VelocitaLeggibile, "La velocità concordata fra la scheda e il router."));
        g2.Voci.Add(new Voce("MTU", scheda.LeggiMtu() is > 0 and var mtu ? $"{mtu} byte" : "—",
            "La dimensione massima di un pacchetto. Se è più grande di quella che la linea accetta davvero, "
            + "i pacchetti grossi possono perdersi in silenzio: è la causa classica dei crash intermittenti nei giochi."));
        gruppi.Add(g2);

        // ---------------- VPN ----------------
        if (tunnel is not null)
        {
            var programmi = Vpn.ProgrammiInEsecuzione();
            var gv = new Gruppo { Titolo = "VPN", Sottotitolo = "Il traffico verso Internet passa da qui, non direttamente dalla linea" };
            gv.Voci.Add(new Voce("Programma", programmi.Count > 0 ? string.Join(", ", programmi) : "—",
                "I programmi VPN in esecuzione su questo PC."));
            gv.Voci.Add(new Voce("Interfaccia", $"{tunnel.Nome}, MTU {tunnel.Mtu} byte",
                "La scheda virtuale creata dalla VPN. L'MTU è più basso perché ogni pacchetto viaggia dentro un altro.", Evidenzia: true));
            gruppi.Add(gv);
        }

        // ---------------- Indirizzo IP ----------------
        var (indirizzo, maschera, gateway) = ConfigurazioneRete.LeggiIndirizzo(scheda.Nome);
        bool dhcp = rete?.IpAutomatico ?? true;
        var g3 = new Gruppo { Titolo = "Indirizzo IP", Sottotitolo = "Il numero che identifica questo PC dentro la rete di casa" };
        g3.Voci.Add(new Voce("Assegnazione", dhcp ? "Automatica (DHCP)" : "Manuale (IP fisso)",
            "Automatica significa che è il router a decidere l'indirizzo. Manuale significa "
            + "che l'hai scelto tu e resta sempre lo stesso.", Evidenzia: !dhcp));
        g3.Voci.Add(new Voce("Indirizzo IPv4", OTratto(indirizzo),
            "L'indirizzo di questo PC nella rete locale. Vale solo dentro casa: da Internet non è visibile."));
        g3.Voci.Add(new Voce("Maschera di sottorete", OTratto(maschera),
            "Definisce quanto è grande la rete locale. Quasi sempre 255.255.255.0, che permette fino a 254 dispositivi."));
        g3.Voci.Add(new Voce("Gateway predefinito", OTratto(gateway),
            "L'indirizzo del router: è la porta da cui esce il traffico verso Internet."));
        if (await ConfigurazioneRete.ScadenzaAsync(scheda.Nome) is { } scadenza)
            g3.Voci.Add(new Voce("Scadenza assegnazione",
                scadenza.ToString("dddd d MMMM yyyy, 'ore' HH:mm", CultureInfo.GetCultureInfo("it-IT")),
                "Fino a quando l'indirizzo resta riservato a questo PC. Si rinnova da solo."));
        gruppi.Add(g3);

        // ---------------- DNS ----------------
        bool manuali = rete is { DnsAutomatico: false };
        var g4 = new Gruppo { Titolo = "Server DNS", Sottotitolo = "Chi traduce i nomi dei siti negli indirizzi numerici" };
        g4.Voci.Add(new Voce("Assegnazione", manuali ? "Manuale" : "Automatica (dal router)",
            "Automatica significa che usi i DNS del tuo operatore. Manuale significa che ne "
            + "hai scelti altri: spesso più veloci e più rispettosi della privacy.", Evidenzia: manuali));
        string[] server = [rete?.DnsPrimario ?? "", rete?.DnsSecondario ?? ""];
        for (int i = 0; i < server.Length; i++)
        {
            if (i > 0 && server[i].Length == 0) continue;
            string chi = RiconosciDns(server[i]);
            g4.Voci.Add(new Voce(i == 0 ? "Server DNS primario" : "Server DNS alternativo",
                OTratto(server[i]) + (chi.Length > 0 ? $"  ({chi})" : ""),
                "Il PC gli chiede a quale indirizzo corrisponde ogni sito che apri. "
                + "Un DNS lento fa sembrare lenta tutta la navigazione."));
        }
        g4.Voci.Add(new Voce("Richieste cifrate", rete?.DnsCifrato == true ? "Sì (DNS-over-TLS)" : "No",
            "Se cifrate, l'operatore non può vedere né modificare i nomi dei siti che chiedi."));
        if (tunnel is not null)
            g4.Voci.Add(new Voce("Con la VPN attiva", "decide la VPN",
                "Finché la VPN è collegata di solito impone i propri DNS. Quelli qui sopra tornano in uso quando la scolleghi.", Evidenzia: true));
        gruppi.Add(g4);

        // ---------------- IPv6 ----------------
        var g5 = new Gruppo { Titolo = "IPv6", Sottotitolo = "Il sistema di indirizzi più recente, affiancato a quello classico" };
        var ipv6 = ip?.UnicastAddresses.Select(a => a.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6 && !a.IsIPv6LinkLocal && !a.IsIPv6UniqueLocal);
        g5.Voci.Add(new Voce("Indirizzo IPv6", ipv6?.ToString() ?? "—",
            "L'indirizzo IPv6 pubblico di questo PC, se l'operatore ne fornisce uno. Se manca non è un problema."));
        gruppi.Add(g5);

        return gruppi;
    }

    private static string OTratto(string v) => v.Length > 0 ? v : "—";

    private static string FormattaMac(NetworkInterface? ni)
    {
        var b = ni?.GetPhysicalAddress().GetAddressBytes();
        return b is { Length: > 0 } ? string.Join(":", b.Select(x => x.ToString("x2"))) : "—";
    }
}
