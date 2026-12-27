namespace NetSonar.Core.Diagnostica;

/// <summary>Il ping della prova di qualità. Misura i decimi di millisecondo, che per il jitter contano.</summary>
public static partial class AnalisiQualita
{
    /// <summary>Il tempo di andata e ritorno in millisecondi; null se non è arrivata risposta.</summary>
    private static async Task<double?> EcoAsync(string bersaglio, int timeoutMs)
    {
        var eco = await Icmp.InviaAsync(bersaglio, 32, timeoutMs);
        return eco.Esito == EsitoEco.Risposta ? eco.Millisecondi : null;
    }
}
