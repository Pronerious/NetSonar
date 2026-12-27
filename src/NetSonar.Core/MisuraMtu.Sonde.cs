using System.Net.NetworkInformation;

namespace NetSonar.Core;

/// <summary>Le sonde ICMP di Windows.</summary>
public static partial class MisuraMtu
{
    /// <summary>Un ping normale, solo per sapere se il bersaglio è vivo.</summary>
    private static async Task<bool> RispondeAsync(string bersaglio, string? scheda, CancellationToken ct)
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
    private static async Task<EsitoSonda> SondaAsync(string bersaglio, int payload, int tentativi, string? scheda, CancellationToken ct)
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
