using System.Globalization;
using Avalonia.Media;
using NetSonar.Core;
using NetSonar.Core.Diagnostica;

namespace NetSonar.App;

// Gli oggetti mostrati negli elenchi: traducono i dati del motore in testo e colore.

public sealed class VoceReferto(Referto r)
{
    public string Nome => r.Nome;
    public string Sintesi => r.Sintesi;
    public string Valore => r.ValoreAttuale;
    public string Dettagli { get; } = string.Join("\n",
        new[] { r.Spiegazione, string.Join("\n", r.Dettagli.Select(d => "· " + d)) }.Where(t => t.Length > 0));
    public IBrush Colore { get; } = App.Tinta(r.Esito switch
    {
        Esito.Ottimale => "bAccento",
        Esito.DaMigliorare => "bAmbra",
        Esito.Problema or Esito.Errore => "bRosso",
        _ => "bLineaForte",
    });
}

public sealed class VoceCorrezione(Referto r)
{
    public Referto Referto => r;
    /// <summary>Le correzioni vere partono spuntate; quelle facoltative le sceglie l'utente.</summary>
    public bool Scelto { get; set; } = !r.Facoltativa;
    public string Nome => r.Nome;
    public string Sintesi => r.Sintesi;
    public string Da => r.ValoreAttuale;
    public string A => r.ValoreConsigliato;
    public string Spiegazione { get; } = r.Spiegazione
        + (r.Beneficio.Length > 0 ? "\n\nCosa ci guadagni: " + r.Beneficio : "")
        + (r.Dettagli.Count > 0 ? "\n\n" + string.Join("\n", r.Dettagli.Select(d => "· " + d)) : "");
    public string EtichettaRischio => r.Facoltativa ? "facoltativa" : r.Rischio switch
    {
        Rischio.Nullo => "sicuro",
        Rischio.Basso => "rischio basso",
        Rischio.Medio => "rischio medio",
        _ => "rischio alto",
    };
    public IBrush ColoreRischio { get; } = App.Tinta(r.Facoltativa ? "bTestoTenue" : r.Rischio switch
    {
        Rischio.Nullo or Rischio.Basso => "bAccento",
        Rischio.Medio => "bAmbra",
        _ => "bRosso",
    });
}

/// <summary>Un punto di ripristino come appare nella pagina Ripristino.</summary>
public sealed class PuntoVista(string percorso, PuntoRipristino p)
{
    public string Percorso => percorso;
    public PuntoRipristino Punto => p;
    public string Titolo { get; } = p.Creato.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.GetCultureInfo("it-IT"));
    public string Sottotitolo { get; } = $"Scheda {p.SchedaRete} · {p.Voci.Count} {(p.Voci.Count == 1 ? "voce" : "voci")}";
    public List<VoceRipristinoVista> Voci { get; } = p.Voci.Select(v => new VoceRipristinoVista(v)).ToList();
}

public sealed class VoceRipristinoVista(VoceRipristino v)
{
    public bool Scelto { get; set; } = true;
    public string Id => v.RilevatoreId;
    public string Nome => v.Nome;
    /// <summary>Il valore che verrà rimesso, in forma leggibile.</summary>
    public string Originale { get; } = Motore.Leggibile(v);
    public string Descrizione => $"prima: {Originale}" + (v.ValoreApplicato.Length > 0 ? $"   ·   messo: {v.ValoreApplicato}" : "");
}

public sealed class VoceVoto(string titolo, Voto v, string dati = "")
{
    public string Titolo => titolo;
    public string Lettera => v.Lettera;
    public string Giudizio => v.Giudizio;
    public string Spiegazione => v.Spiegazione;
    public string Dati => dati;
    public IBrush Colore { get; } = App.Tinta(v.Punteggio >= 70 ? "bAccento" : v.Punteggio >= 50 ? "bAmbra" : "bRosso");
}

public sealed class VoceInterferenza(Interferenza i)
{
    public string Titolo => i.Titolo;
    public string Dettaglio => i.Dettaglio;
    public string Spiegazione => i.Spiegazione;
    public string CosaFare => i.CosaFare;
    public IBrush Colore { get; } = App.Tinta(i.Gravita switch
    {
        Gravita.Problema => "bRosso",
        Gravita.Attenzione => "bAmbra",
        _ => "bTesto",
    });
}
