namespace NetSonar.Core;

/// <summary>
/// Un controllo indipendente: sa analizzare una cosa sola, sa correggerla e sa annullarla.
/// Aggiungere una nuova ottimizzazione significa scrivere una di queste classi, nient'altro.
/// </summary>
public interface IRilevatore
{
    /// <summary>Identificatore stabile, usato nei punti di ripristino.</summary>
    string Id { get; }
    string Nome { get; }
    string Categoria { get; }

    /// <summary>Guarda com'è messo il sistema. Non modifica nulla, non serve l'amministratore.</summary>
    Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default);

    /// <summary>Applica la correzione. Richiede l'amministratore.</summary>
    Task<EsitoOperazione> ApplicaAsync(Contesto ctx, CancellationToken ct = default);

    /// <summary>Rimette il valore che c'era prima, letto dal punto di ripristino.</summary>
    Task<EsitoOperazione> RipristinaAsync(Contesto ctx, string valoreOriginale, CancellationToken ct = default);
}

/// <summary>Base comoda: implementa i casi banali e lascia ai figli solo la sostanza.</summary>
public abstract class RilevatoreBase : IRilevatore
{
    public abstract string Id { get; }
    public abstract string Nome { get; }
    public abstract string Categoria { get; }

    public abstract Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default);

    public virtual Task<EsitoOperazione> ApplicaAsync(Contesto ctx, CancellationToken ct = default)
        => Task.FromResult(EsitoOperazione.Fallita(Id, "Questo controllo è solo informativo."));

    public virtual Task<EsitoOperazione> RipristinaAsync(Contesto ctx, string valoreOriginale, CancellationToken ct = default)
        => Task.FromResult(EsitoOperazione.Fallita(Id, "Questo controllo non modifica nulla."));

    /// <summary>Referto già pronto per il caso "non riguarda questo PC".</summary>
    protected Referto NonApplicabile(string motivo) => new()
    {
        Id = Id,
        Nome = Nome,
        Categoria = Categoria,
        Esito = Esito.NonApplicabile,
        ValoreAttuale = "—",
        Sintesi = motivo,
        MotivoNonApplicabile = motivo,
        Rischio = Rischio.Nullo,
    };

    protected Referto Errore(string messaggio) => new()
    {
        Id = Id,
        Nome = Nome,
        Categoria = Categoria,
        Esito = Esito.Errore,
        ValoreAttuale = "?",
        Sintesi = messaggio,
        Rischio = Rischio.Nullo,
    };
}
