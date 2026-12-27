using System.Text.Json;

namespace NetSonar.Core.Rilevatori;

/// <summary>
/// Un controllo la cui correzione vive nel profilo di NetworkManager.
/// Chi applica raccoglie tutte le modifiche e le attiva sulla scheda una volta sola.
/// </summary>
public abstract class RilevatoreProfilo : RilevatoreBase
{
    /// <summary>Cosa scrivere nel profilo per correggere. Le chiavi sono anche ciò che si salva per il ripristino.</summary>
    protected abstract IReadOnlyDictionary<string, string> Correzione(Contesto ctx);

    /// <summary>Rilegge il valore dal kernel: null se la correzione è attiva, altrimenti cosa non va.</summary>
    public abstract Task<string?> VerificaAsync(Contesto ctx);

    /// <summary>I valori attuali delle stesse proprietà, nella forma da salvare nel punto di ripristino.</summary>
    public async Task<string> FotografaAsync(Contesto ctx) =>
        JsonSerializer.Serialize(
            await NetworkManager.LeggiAsync(ctx.Scheda.ProfiloUuid, [.. Correzione(ctx).Keys]), Motore.OpzioniJson);

    public override async Task<EsitoOperazione> ApplicaAsync(Contesto ctx, CancellationToken ct = default) =>
        await NetworkManager.ImpostaAsync(ctx.Scheda.ProfiloUuid, Correzione(ctx)) is { } errore
            ? EsitoOperazione.Fallita(Id, errore)
            : EsitoOperazione.Ok(Id, "Salvato nel profilo di rete.");

    /// <summary>Se la scheda non è gestita da NetworkManager si segnala soltanto: non c'è dove salvare la correzione.</summary>
    protected static void AdattaAlProfilo(Referto r, Contesto ctx)
    {
        if (ctx.Scheda.HaProfilo || !r.Correggibile) return;
        r.SoloSegnalazione = true;
        r.Dettagli.Add("Questa scheda non è gestita da NetworkManager: NetSonar può segnalare il problema ma non correggerlo.");
    }
}

/// <summary>Un controllo la cui correzione è un parametro del kernel.</summary>
public abstract class RilevatoreSysctl : RilevatoreBase
{
    public abstract string Chiave { get; }
    public abstract string ValoreCorretto(Contesto ctx);

    /// <summary>Vero se il valore è attivo subito; falso se vale dalla prossima attivazione della scheda.</summary>
    public virtual string? Verifica(Contesto ctx) =>
        Sistema.Sysctl(Chiave) == ValoreCorretto(ctx) ? null : $"il kernel riporta ancora {Sistema.Sysctl(Chiave)}";
}
