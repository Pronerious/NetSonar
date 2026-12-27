using System.Net.NetworkInformation;

namespace NetSonar.Core.Diagnostica;

/// <summary>Il ping di Windows, usato dalla prova di qualità.</summary>
public static partial class AnalisiQualita
{
    /// <summary>Il tempo di andata e ritorno in millisecondi; null se non è arrivata risposta.</summary>
    private static async Task<double?> EcoAsync(string bersaglio, int timeoutMs)
    {
        try
        {
            using var p = new Ping();
            var r = await p.SendPingAsync(bersaglio, timeoutMs);
            return r.Status == IPStatus.Success ? r.RoundtripTime : null;
        }
        catch { return null; }
    }
}
