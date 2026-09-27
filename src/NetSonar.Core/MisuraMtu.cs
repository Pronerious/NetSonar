using System.Net.NetworkInformation;

namespace NetSonar.Core;

/// <summary>
/// Misura l'MTU reale del percorso verso Internet.
///
/// È il cuore del programma. Nessun valore può essere presunto: 1500 su fibra diretta,
/// 1492 con PPPoE, 1400 e rotti dietro certe VPN, valori strani su alcune reti mobili.
/// Un MTU configurato più alto di quello reale fa sparire in silenzio i pacchetti UDP
/// pieni: il TCP si salva con l'MSS clamping, i giochi e la voce no.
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

        /// <summary>Interpretazione del valore trovato, in italiano.</summary>
        public string Interpretazione => MtuRilevato switch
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

    /// <summary>
    /// Bersagli usati per la misura, in ordine. Se il primo non risponde ai ping
    /// con frammentazione vietata si passa al successivo: alcuni operatori filtrano
    /// selettivamente l'ICMP.
    /// </summary>
    private static readonly string[] Bersagli = { "1.1.1.1", "8.8.8.8", "9.9.9.9", "208.67.222.222" };

    /// <summary>
    /// Trova con ricerca binaria il payload più grande che attraversa il percorso
    /// senza essere frammentato, e da quello ricava l'MTU.
    /// </summary>
    public static async Task<Risultato> RilevaAsync(IProgress<string>? avanzamento = null, CancellationToken ct = default)
    {
        foreach (var bersaglio in Bersagli)
        {
            ct.ThrowIfCancellationRequested();
            avanzamento?.Report($"Misuro l'MTU verso {bersaglio}…");

            // Il bersaglio deve prima rispondere a un ping normale, altrimenti
            // un "non passa" della ricerca binaria non significherebbe nulla.
            if (!await RispondeAsync(bersaglio, 64, ct))
            {
                avanzamento?.Report($"{bersaglio} non risponde, provo il successivo");
                continue;
            }

            int tentativi = 0;

            // Caso rapido: se passa il pacchetto pieno, l'MTU è 1500 e abbiamo finito.
            tentativi++;
            if (await PassaAsync(bersaglio, PayloadMax, ct))
            {
                return new Risultato
                {
                    Riuscita = true,
                    MtuRilevato = PayloadMax + IntestazioneIcmp,
                    PayloadMax = PayloadMax,
                    Bersaglio = bersaglio,
                    TentativiEffettuati = tentativi,
                    Nota = "il pacchetto pieno passa senza frammentazione"
                };
            }

            // Ricerca binaria fra il minimo ragionevole e il massimo.
            int basso = PayloadMin, alto = PayloadMax - 1, migliore = 0;
            while (basso <= alto)
            {
                ct.ThrowIfCancellationRequested();
                int medio = (basso + alto) / 2;
                tentativi++;
                avanzamento?.Report($"Provo {medio + IntestazioneIcmp} byte…");

                if (await PassaAsync(bersaglio, medio, ct))
                {
                    migliore = medio;
                    basso = medio + 1;
                }
                else
                {
                    alto = medio - 1;
                }
            }

            if (migliore > 0)
            {
                return new Risultato
                {
                    Riuscita = true,
                    MtuRilevato = migliore + IntestazioneIcmp,
                    PayloadMax = migliore,
                    Bersaglio = bersaglio,
                    TentativiEffettuati = tentativi,
                    Nota = $"trovato con {tentativi} sonde"
                };
            }

            avanzamento?.Report($"Nessun pacchetto sopra {PayloadMin} passa verso {bersaglio}");
        }

        return new Risultato
        {
            Riuscita = false,
            Nota = "Nessun bersaglio ha risposto ai ping con frammentazione vietata. "
                 + "L'operatore o un firewall stanno filtrando l'ICMP: l'MTU non è misurabile "
                 + "e va lasciato com'è."
        };
    }

    /// <summary>Un ping normale, solo per sapere se il bersaglio è vivo.</summary>
    private static async Task<bool> RispondeAsync(string bersaglio, int payload, CancellationToken ct)
    {
        for (int i = 0; i < 2; i++)
        {
            try
            {
                using var ping = new Ping();
                var r = await ping.SendPingAsync(bersaglio, 2000, new byte[payload]);
                if (r.Status == IPStatus.Success) return true;
            }
            catch { }
            ct.ThrowIfCancellationRequested();
        }
        return false;
    }

    /// <summary>
    /// Vero se un pacchetto di questa dimensione attraversa il percorso senza
    /// essere frammentato. Ritenta una volta: una singola perdita non deve
    /// far credere che il pacchetto sia troppo grande.
    /// </summary>
    private static async Task<bool> PassaAsync(string bersaglio, int payload, CancellationToken ct)
    {
        var opzioni = new PingOptions(64, dontFragment: true);
        var dati = new byte[payload];

        for (int tentativo = 0; tentativo < 2; tentativo++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var ping = new Ping();
                var r = await ping.SendPingAsync(bersaglio, 2500, dati, opzioni);

                if (r.Status == IPStatus.Success) return true;

                // Questi due dicono esplicitamente "troppo grande": nessun motivo di ritentare.
                if (r.Status is IPStatus.PacketTooBig or IPStatus.BadRoute) return false;
            }
            catch { }
        }

        return false;
    }
}
