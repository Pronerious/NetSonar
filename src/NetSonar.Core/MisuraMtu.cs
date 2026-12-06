using System.Net.NetworkInformation;

namespace NetSonar.Core;

/// <summary>
/// Misura l'MTU reale del percorso verso Internet.
///
/// È il cuore del programma. Nessun valore può essere presunto: 1500 su fibra diretta,
/// 1492 con PPPoE, 1400 e rotti dietro certe VPN, valori strani su alcune reti mobili.
/// Un MTU configurato più alto di quello reale fa sparire in silenzio i pacchetti UDP
/// pieni: il TCP si salva con l'MSS clamping, i giochi e la voce no.
///
/// Un limite da conoscere: Windows non lascia nemmeno partire un pacchetto con
/// «non frammentare» più grande dell'MTU della scheda, e risponde subito «troppo
/// grande» senza spedirlo. La misura quindi non può superare il valore configurato:
/// con la scheda a 1492 si può dimostrare che il percorso accetta 1492, non che
/// rifiuterebbe 1500. Il risultato lo dice esplicitamente (LimitataDallaScheda),
/// invece di scambiare il limite della scheda per quello della linea.
/// </summary>
public static class MisuraMtu
{
    /// <summary>Byte di intestazione IP + ICMP che il payload del ping non comprende.</summary>
    public const int IntestazioneIcmp = 28;

    /// <summary>Il payload più grande che sta in un frame Ethernet standard (MTU 1500).</summary>
    public const int PayloadMax = 1472;

    /// <summary>Sotto questo valore smettiamo di cercare: qualcosa non va nel percorso.</summary>
    public const int PayloadMin = 1200;

    public sealed class Risultato
    {
        public bool Riuscita { get; init; }
        public int MtuRilevato { get; init; }
        public int PayloadMax { get; init; }
        public string Bersaglio { get; init; } = "";
        public string Nota { get; init; } = "";
        public int TentativiEffettuati { get; init; }

        /// <summary>MTU IPv4 della scheda al momento della misura (0 se non è stato possibile leggerlo).</summary>
        public int MtuScheda { get; init; }

        /// <summary>
        /// Vero se la misura si è fermata all'MTU della scheda perché oltre Windows non
        /// lascia provare. Il percorso accetta ALMENO MtuRilevato: potrebbe accettarne di più.
        /// </summary>
        public bool LimitataDallaScheda { get; init; }

        /// <summary>Interpretazione del valore trovato, in italiano.</summary>
        public string Interpretazione => LimitataDallaScheda
            ? $"il percorso accetta almeno {MtuRilevato} byte, cioè tutto quello che la scheda spedisce"
            : MtuRilevato switch
            {
                1500 => "collegamento pulito, nessun incapsulamento aggiuntivo",
                1492 => "tipico di PPPoE: 8 byte di overhead, comune su fibra e DSL italiane",
                1480 => "tipico di un tunnel GRE",
                1460 => "tipico di un tunnel PPPoE dentro un altro incapsulamento",
                >= 1400 and < 1500 => "incapsulamento aggiuntivo, probabile VPN o tunnel",
                < 1400 => "valore insolito: percorso con più livelli di incapsulamento",
                _ => "valore non standard"
            };
    }

    private enum EsitoSonda { Passa, TroppoGrande, NessunaRisposta }

    /// <summary>
    /// Bersagli usati per la misura, in ordine. Se il primo non risponde ai ping
    /// con frammentazione vietata si passa al successivo: alcuni operatori filtrano
    /// selettivamente l'ICMP.
    /// </summary>
    private static readonly string[] Bersagli = { "1.1.1.1", "8.8.8.8", "9.9.9.9", "208.67.222.222" };

    /// <summary>Misura senza conoscere l'MTU della scheda: si prova fino a 1500.</summary>
    public static Task<Risultato> RilevaAsync(IProgress<string>? avanzamento = null, CancellationToken ct = default)
        => RilevaAsync(0, avanzamento, ct);

    /// <summary>
    /// Trova con ricerca binaria il payload più grande che attraversa il percorso
    /// senza essere frammentato, e da quello ricava l'MTU.
    /// </summary>
    /// <param name="mtuScheda">MTU IPv4 configurato sulla scheda; 0 se sconosciuto.</param>
    public static async Task<Risultato> RilevaAsync(
        int mtuScheda, IProgress<string>? avanzamento = null, CancellationToken ct = default)
    {
        // Il pacchetto più grande che ha senso provare. Oltre l'MTU della scheda Windows
        // lo rifiuterebbe in partenza: provarci darebbe solo un falso «troppo grande».
        bool tettoDallaScheda = mtuScheda >= 576 && mtuScheda < PayloadMax + IntestazioneIcmp;
        int tetto = tettoDallaScheda ? mtuScheda - IntestazioneIcmp : PayloadMax;
        int minimo = Math.Min(PayloadMin, tetto);

        foreach (var bersaglio in Bersagli)
        {
            ct.ThrowIfCancellationRequested();
            avanzamento?.Report($"Misuro l'MTU verso {bersaglio}…");

            // Il bersaglio deve prima rispondere a un ping normale, altrimenti
            // un "non passa" della ricerca binaria non significherebbe nulla.
            if (!await RispondeAsync(bersaglio, ct))
            {
                avanzamento?.Report($"{bersaglio} non risponde, provo il successivo");
                continue;
            }

            int tentativi = 0;
            void Conta() => tentativi++;

            // 1. Il caso più frequente: passa il pacchetto più grande che si può provare.
            Conta();
            if (await SondaAsync(bersaglio, tetto, 2, ct) == EsitoSonda.Passa)
            {
                return Riuscito(bersaglio, tetto, tentativi, mtuScheda, limitata: tettoDallaScheda,
                    tettoDallaScheda
                        ? "passa tutto ciò che la scheda può spedire"
                        : "il pacchetto pieno passa senza frammentazione");
            }

            // 2. Ricerca binaria fra il minimo ragionevole e il tetto.
            int migliore = await CercaAsync(bersaglio, minimo, tetto - 1, avanzamento, Conta, ct);
            if (migliore == 0)
            {
                avanzamento?.Report($"Nessun pacchetto sopra {minimo + IntestazioneIcmp} byte passa verso {bersaglio}");
                continue;
            }

            // 3. Conferma. Basta una risposta persa durante la ricerca per sottostimare
            //    il limite: il programma proporrebbe di abbassare l'MTU senza motivo e,
            //    alla misura successiva, di abbassarlo ancora. Il valore subito sopra deve
            //    fallire anche a un controllo più paziente; se invece passa, si riparte da lì.
            for (int giro = 0; giro < 3 && migliore < tetto; giro++)
            {
                Conta();
                if (await SondaAsync(bersaglio, migliore + 1, 3, ct) != EsitoSonda.Passa) break;
                migliore = Math.Max(migliore + 1,
                    await CercaAsync(bersaglio, migliore + 1, tetto, avanzamento, Conta, ct));
            }

            return Riuscito(bersaglio, migliore, tentativi, mtuScheda,
                limitata: tettoDallaScheda && migliore >= tetto,
                $"trovato con {tentativi} sonde");
        }

        return new Risultato
        {
            Riuscita = false,
            MtuScheda = mtuScheda,
            Nota = "Nessun bersaglio ha risposto ai ping con frammentazione vietata. "
                 + "L'operatore o un firewall stanno filtrando l'ICMP: l'MTU non è misurabile "
                 + "e va lasciato com'è."
        };
    }

    private static Risultato Riuscito(string bersaglio, int payload, int tentativi, int mtuScheda, bool limitata, string nota) => new()
    {
        Riuscita = true,
        MtuRilevato = payload + IntestazioneIcmp,
        PayloadMax = payload,
        Bersaglio = bersaglio,
        TentativiEffettuati = tentativi,
        MtuScheda = mtuScheda,
        LimitataDallaScheda = limitata,
        Nota = nota,
    };

    /// <summary>Il payload più grande che passa fra basso e alto compresi; 0 se non ne passa nessuno.</summary>
    private static async Task<int> CercaAsync(
        string bersaglio, int basso, int alto, IProgress<string>? avanzamento, Action conta, CancellationToken ct)
    {
        int migliore = 0;
        while (basso <= alto)
        {
            ct.ThrowIfCancellationRequested();
            int medio = (basso + alto) / 2;
            conta();
            avanzamento?.Report($"Provo {medio + IntestazioneIcmp} byte…");

            if (await SondaAsync(bersaglio, medio, 2, ct) == EsitoSonda.Passa)
            {
                migliore = medio;
                basso = medio + 1;
            }
            else
            {
                alto = medio - 1;
            }
        }
        return migliore;
    }

    /// <summary>Un ping normale, solo per sapere se il bersaglio è vivo.</summary>
    private static async Task<bool> RispondeAsync(string bersaglio, CancellationToken ct)
    {
        for (int i = 0; i < 2; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var ping = new Ping();
                var r = await ping.SendPingAsync(bersaglio, 2000, new byte[32]);
                if (r.Status == IPStatus.Success) return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>
    /// Manda un pacchetto con frammentazione vietata. Una risposta esplicita «troppo grande»
    /// (dalla scheda stessa o da un router lungo la strada) è definitiva; il silenzio
    /// invece può essere una perdita casuale, e si ritenta.
    /// </summary>
    private static async Task<EsitoSonda> SondaAsync(string bersaglio, int payload, int tentativi, CancellationToken ct)
    {
        var opzioni = new PingOptions(64, dontFragment: true);
        var dati = new byte[payload];

        for (int i = 0; i < tentativi; i++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var ping = new Ping();
                var r = await ping.SendPingAsync(bersaglio, 2000, dati, opzioni);

                if (r.Status == IPStatus.Success) return EsitoSonda.Passa;
                if (r.Status is IPStatus.PacketTooBig or IPStatus.BadRoute) return EsitoSonda.TroppoGrande;
            }
            catch { }

            if (i < tentativi - 1) await Task.Delay(120, ct);
        }

        return EsitoSonda.NessunaRisposta;
    }
}
