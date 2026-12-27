using System.Text.Json;
using System.Text.RegularExpressions;

namespace NetSonar.Core;

/// <summary>Cosa dichiara il driver della scheda. Solo lettura: ogni metodo restituisce null se il driver non risponde.</summary>
public static partial class Ethtool
{
    public sealed record Anelli(int Rx, int RxMassimo);
    public sealed record Pausa(bool Ricezione, bool Trasmissione);
    public sealed record Eee(bool Abilitato, bool Attivo);
    public sealed record Coalescenza(int MicrosecondiRx, bool Adattiva);
    public sealed record Collegamento(int Mbit, bool DuplexPieno, int MassimoScheda, int MassimoRouter);

    private static async Task<JsonElement?> JsonAsync(string opzione, string scheda)
    {
        var u = await Sistema.EseguiAsync("ethtool", ["--json", opzione, scheda], 10_000);
        if (!u.Ok) return null;
        try
        {
            using var doc = JsonDocument.Parse(u.StdOut);
            return doc.RootElement[0].Clone();
        }
        catch { return null; }
    }

    private static int? Intero(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static bool Vero(JsonElement e, string nome) =>
        e.TryGetProperty(nome, out var v) && v.ValueKind == JsonValueKind.True;

    public static async Task<Anelli?> LeggiAnelliAsync(string scheda) =>
        await JsonAsync("-g", scheda) is { } j && Intero(j, "rx") is int rx && Intero(j, "rx-max") is int max
            ? new Anelli(rx, max) : null;

    public static async Task<Pausa?> LeggiPausaAsync(string scheda)
    {
        if (await JsonAsync("-a", scheda) is not { } j) return null;
        // Con la negoziazione automatica vale ciò che è stato concordato con il router, non ciò che è stato chiesto.
        var fonte = Vero(j, "autonegotiate") && j.TryGetProperty("negotiated", out var n) ? n : j;
        return new Pausa(Vero(fonte, "rx"), Vero(fonte, "tx"));
    }

    public static async Task<Coalescenza?> LeggiCoalescenzaAsync(string scheda) =>
        await JsonAsync("-c", scheda) is { } j && Intero(j, "rx-usecs") is int us
            ? new Coalescenza(us, Vero(j, "adaptive-rx")) : null;

    public static async Task<Eee?> LeggiEeeAsync(string scheda)
    {
        var u = await Sistema.EseguiAsync("ethtool", ["--show-eee", scheda], 10_000);
        var stato = StatoEee().Match(u.StdOut).Groups[1].Value.Trim();
        return stato switch
        {
            "" or "not supported" => null,
            _ => new Eee(stato.StartsWith("enabled", StringComparison.Ordinal),
                         stato.EndsWith("- active", StringComparison.Ordinal)),
        };
    }

    public static async Task<Collegamento?> LeggiCollegamentoAsync(string scheda)
    {
        var u = await Sistema.EseguiAsync("ethtool", [scheda], 10_000);
        var velocita = Velocita().Match(u.StdOut);
        if (!velocita.Success) return null;
        return new Collegamento(
            int.Parse(velocita.Groups[1].Value),
            !u.StdOut.Contains("Duplex: Half", StringComparison.Ordinal),
            Massimo(u.StdOut, "Supported link modes:"),
            Massimo(u.StdOut, "Link partner advertised link modes:"));
    }

    /// <summary>La velocità più alta di un elenco che ethtool distribuisce su più righe; 0 se non c'è.</summary>
    private static int Massimo(string testo, string titolo)
    {
        int inizio = testo.IndexOf("\t" + titolo, StringComparison.Ordinal);
        if (inizio < 0) return 0;
        inizio += titolo.Length + 1;
        // L'elenco finisce alla prima riga che ha un proprio titolo.
        var blocco = string.Join('\n', testo[inizio..].Split('\n')
            .TakeWhile((riga, i) => i == 0 || !riga.Contains(':')));
        return Modalita().Matches(blocco).Select(m => int.Parse(m.Groups[1].Value)).DefaultIfEmpty(0).Max();
    }

    [GeneratedRegex(@"EEE status:(.*)")] private static partial Regex StatoEee();
    [GeneratedRegex(@"Speed: (\d+)Mb/s")] private static partial Regex Velocita();
    [GeneratedRegex(@"\b(\d+)base")] private static partial Regex Modalita();
}
