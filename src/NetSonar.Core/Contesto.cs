using System.Net.Sockets;

namespace NetSonar.Core;

/// <summary>
/// Tutto cio' che il programma ha scoperto della macchina, condiviso fra i rilevatori
/// perché le misure costose (l'MTU su tutte) si facciano una volta sola.
/// </summary>
public sealed class Contesto
{
    public required Scheda Scheda { get; init; }
    public required bool Amministratori { get; init; }
    public required bool Portatile { get; init; }
    public required string DescrizionePc { get; init; }

    /// <summary>Risultato della misura dell'MTU. Null finché non è stata fatta.</summary>
    public MisuraMtu.Risultato? Mtu { get; set; }

    /// <summary>Elenco delle proprietà avanzate realmente esposte dal driver.</summary>
    public Dictionary<string, string> ProprietaDisponibili { get; init; } = new();

    /// <summary>Tutte le schede trovate, per poter cambiare bersaglio dall'interfaccia.</summary>
    public List<Scheda> TutteLeSchede { get; init; } = new();

    /// <summary>
    /// Prepara il contesto analizzando la macchina. Non modifica nulla e non
    /// richiede privilegi: l'analisi deve poter girare da utente normale.
    /// </summary>
    /// <param name="misuraMtu">
    /// Falso per il ripristino: si rimettono valori già noti e non serve aspettare
    /// mezzo minuto di sonde.
    /// </param>
    public static async Task<Contesto?> CreaAsync(
        Scheda? schedaScelta = null,
        IProgress<string>? avanzamento = null,
        CancellationToken ct = default,
        bool misuraMtu = true)
    {
        avanzamento?.Report("Cerco le schede di rete…");
        var schede = Scheda.Elenca();
        var scheda = schedaScelta ?? Scheda.Principale(schede);

        if (scheda is null) return null;

        avanzamento?.Report($"Scheda scelta: {scheda.Nome}");

        var ctx = new Contesto
        {
            Scheda = scheda,
            Amministratori = Sistema.SiamoAmministratori,
            Portatile = Sistema.EPortatile(),
            DescrizionePc = Sistema.DescriviPc(),
            ProprietaDisponibili = scheda.ElencaProprietaDisponibili(),
            TutteLeSchede = schede,
        };

        if (misuraMtu)
        {
            // La misura deve sapere fin dove può spingersi: oltre l'MTU della scheda
            // Windows rifiuta i pacchetti prima ancora di spedirli.
            int mtuScheda = scheda.LeggiMtu(AddressFamily.InterNetwork);
            ctx.Mtu = await MisuraMtu.RilevaAsync(Math.Max(0, mtuScheda), avanzamento, ct);
        }

        return ctx;
    }
}
