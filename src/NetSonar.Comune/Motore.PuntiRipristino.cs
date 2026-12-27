using System.Text.Json;

namespace NetSonar.Core;

/// <summary>Lettura e scrittura dei punti di ripristino: uguale su ogni sistema.</summary>
public sealed partial class Motore
{
    /// <summary>Id della voce di ripristino che conserva indirizzo IP e DNS.</summary>
    public const string IdConfigurazioneIp = "rete.configurazione-ip";

    /// <summary>Tutti i punti di ripristino salvati, dal più recente. I file illeggibili si saltano.</summary>
    public static List<(string Percorso, PuntoRipristino Punto)> ElencaPuntiRipristino(string cartella)
    {
        var elenco = new List<(string, PuntoRipristino)>();
        if (!Directory.Exists(cartella)) return elenco;

        foreach (var file in Directory.EnumerateFiles(cartella, "ripristino-*.json"))
        {
            try
            {
                var punto = JsonSerializer.Deserialize<PuntoRipristino>(File.ReadAllText(file), OpzioniJson);
                if (punto is not null && punto.Voci.Count > 0) elenco.Add((file, punto));
            }
            catch { /* file rovinato o di un'altra versione: non deve bloccare l'elenco */ }
        }

        return elenco.OrderByDescending(x => x.Item2.Creato).ToList();
    }

    public static async Task<PuntoRipristino> LeggiPuntoAsync(string percorsoFile, CancellationToken ct = default)
    {
        var json = await File.ReadAllTextAsync(percorsoFile, ct);
        return JsonSerializer.Deserialize<PuntoRipristino>(json, OpzioniJson)
               ?? throw new InvalidDataException("Punto di ripristino illeggibile.");
    }

    private static async Task<string> SalvaAsync(PuntoRipristino punto, string cartella, CancellationToken ct)
    {
        Directory.CreateDirectory(cartella);
        string nome = $"ripristino-{punto.Creato:yyyyMMdd-HHmmss}";
        string percorso = Path.Combine(cartella, nome + ".json");
        for (int n = 2; File.Exists(percorso); n++)
            percorso = Path.Combine(cartella, $"{nome}-{n}.json");

        await File.WriteAllTextAsync(percorso, JsonSerializer.Serialize(punto, OpzioniJson), ct);
        return percorso;
    }

    public static readonly JsonSerializerOptions OpzioniJson = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}
