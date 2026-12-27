namespace NetSonar.Core;

/// <summary>
/// I parametri di rete del kernel. Sono l'unica cosa che richiede davvero root, quindi a
/// scriverli non è il programma ma un aiutante di poche righe, installato in una cartella
/// di sistema, che accetta solo le chiavi elencate qui e finisce subito dopo.
/// </summary>
public static class ParametriKernel
{
    public const string Aiutante = "/usr/lib/netsonar/netsonar-sysctl";
    public const string FileConfigurazione = "/etc/sysctl.d/90-netsonar.conf";

    public const string Coda = "net.core.default_qdisc";
    public const string Congestione = "net.ipv4.tcp_congestion_control";
    public const string SondaMtu = "net.ipv4.tcp_mtu_probing";
    public const string FinestraRicezione = "net.ipv4.tcp_rmem";

    /// <summary>Una modifica: scrivere un valore nel file di NetSonar, oppure toglierlo e rimettere quello di prima.</summary>
    public sealed record Modifica(string Chiave, string Valore, bool Togli = false);

    private const string PrefissoFile = "file:";

    /// <summary>
    /// Com'è adesso un parametro, nella forma che serve per rimetterlo: se il valore veniva già
    /// dal file di NetSonar il ripristino lo riscrive lì, altrimenti lo toglie dal file.
    /// </summary>
    public static string Fotografa(string chiave)
    {
        try
        {
            foreach (var riga in File.ReadLines(FileConfigurazione))
            {
                var c = riga.Split('=', 2, StringSplitOptions.TrimEntries);
                if (c.Length == 2 && c[0] == chiave) return PrefissoFile + c[1];
            }
        }
        catch (IOException) { }
        return Sistema.Sysctl(chiave) ?? "";
    }

    public static Modifica DaFotografia(string chiave, string valore) =>
        valore.StartsWith(PrefissoFile, StringComparison.Ordinal)
            ? new Modifica(chiave, valore[PrefissoFile.Length..])
            : new Modifica(chiave, valore, Togli: true);

    public static string Leggibile(string valore) =>
        valore.StartsWith(PrefissoFile, StringComparison.Ordinal) ? valore[PrefissoFile.Length..] : valore;

    /// <summary>
    /// Applica tutte le modifiche con una sola richiesta di password. Null se riuscito.
    /// L'aiutante controlla ogni valore prima di toccarne uno: o passano tutti o nessuno.
    /// </summary>
    public static async Task<string?> ApplicaAsync(IReadOnlyList<Modifica> modifiche)
    {
        // Solo dal percorso di sistema: eseguire come root un file che l'utente può
        // riscrivere annullerebbe il senso di avere un aiutante separato.
        if (!File.Exists(Aiutante))
            return "Manca il componente di sistema: installa NetSonar dal pacchetto per cambiare i parametri del kernel.";

        var argomenti = new List<string> { Aiutante };
        foreach (var m in modifiche) argomenti.AddRange([m.Togli ? "togli" : "imposta", m.Chiave, m.Valore]);

        var u = await Sistema.EseguiAsync("pkexec", argomenti, 180_000);
        return u.Codice switch
        {
            0 => null,
            126 => "Autorizzazione annullata: non è stato cambiato niente.",
            127 => "Autorizzazione negata: non è stato cambiato niente.",
            _ => u.Tutto,
        };
    }
}
