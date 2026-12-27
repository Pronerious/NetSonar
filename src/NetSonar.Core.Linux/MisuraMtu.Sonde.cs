namespace NetSonar.Core;

/// <summary>Il firewall di questo PC impedisce alle sonde di uscire dalla scheda.</summary>
public sealed class SondaBloccataException(string scheda)
    : Exception($"Il firewall non lascia uscire le sonde da {scheda}.");

/// <summary>Le sonde ICMP di Linux.</summary>
public static partial class MisuraMtu
{
    /// <summary>Un ping normale, solo per sapere se il bersaglio è vivo.</summary>
    private static async Task<bool> RispondeAsync(string bersaglio, string? scheda, CancellationToken ct)
    {
        for (int i = 0; i < 2; i++)
        {
            var eco = await Icmp.InviaAsync(bersaglio, 32, 2000, scheda, ct: ct);
            if (eco.Esito == EsitoEco.Risposta) return true;
            // Inutile provare gli altri bersagli: non è la linea a rifiutare, è questo PC.
            if (eco.Esito == EsitoEco.Bloccato) throw new SondaBloccataException(scheda ?? "questo PC");
        }
        return false;
    }

    /// <summary>
    /// Manda un pacchetto con frammentazione vietata. Una risposta esplicita «troppo grande»
    /// (dalla scheda stessa o da un router lungo la strada) è definitiva; il silenzio
    /// invece può essere una perdita casuale, e si ritenta.
    /// </summary>
    private static async Task<EsitoSonda> SondaAsync(
        string bersaglio, int payload, int tentativi, string? scheda, CancellationToken ct)
    {
        for (int i = 0; i < tentativi; i++)
        {
            var eco = await Icmp.InviaAsync(bersaglio, payload, 2000, scheda, nonFrammentare: true, ct);
            if (eco.Esito == EsitoEco.Risposta) return EsitoSonda.Passa;
            if (eco.Esito == EsitoEco.TroppoGrande) return EsitoSonda.TroppoGrande;
            if (i < tentativi - 1) await Task.Delay(120, ct);
        }
        return EsitoSonda.NessunaRisposta;
    }
}
