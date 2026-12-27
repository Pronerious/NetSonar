using System.Globalization;
using System.Text.Json;
using NetSonar.Core;
using NetSonar.Core.Diagnostica;

CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("it-IT");

using var interruzione = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; interruzione.Cancel(); };
var ct = interruzione.Token;

bool colori = !Console.IsOutputRedirected && Environment.GetEnvironmentVariable("NO_COLOR") is null;
string Tinta(string codice, string testo) => colori ? $"\e[{codice}m{testo}\e[0m" : testo;
string Verde(string t) => Tinta("32", t);
string Giallo(string t) => Tinta("33", t);
string Rosso(string t) => Tinta("31", t);
string Tenue(string t) => Tinta("2", t);
string Forte(string t) => Tinta("1", t);

// L'avanzamento va su stderr: l'uscita normale resta pulita per chi la manda in un file.
var avanzamento = new Avanzamento(!Console.IsErrorRedirected);

try
{
    return args.FirstOrDefault() switch
    {
        null or "analizza" or "--json" => await AnalizzaAsync(args.Contains("--json")),
        "applica" => await ApplicaAsync([.. args.Skip(1)]),
        "ripristina" => await RipristinaAsync(args.ElementAtOrDefault(1)),
        "connessione" => await ConnessioneAsync(),
        "qualita" or "qualità" => await QualitaAsync(),
        "interferenze" => await InterferenzeAsync(),
        "--version" or "-V" => Stampa($"{Identita.Nome} {Identita.Versione}"),
        "aiuto" or "--help" or "-h" => Aiuto(),
        var altro => Errore($"Comando sconosciuto: {altro}. Prova: netsonar-cli aiuto"),
    };
}
catch (OperationCanceledException) { return Errore("Interrotto."); }
catch (Exception ex) when (ex is InvalidOperationException or IOException) { return Errore(ex.Message); }

int Stampa(string testo) { Console.WriteLine(testo); return 0; }
int Errore(string testo) { avanzamento.Pulisci(); Console.Error.WriteLine(Rosso(testo)); return 1; }

int Aiuto() => Stampa($"""
    {Forte($"{Identita.Nome} {Identita.Versione}")} — {Identita.Sottotitolo}

      netsonar-cli [analizza] [--json]   controlla la rete, senza modificare niente
      netsonar-cli applica [ID...]       applica le correzioni proposte, o solo quelle indicate
      netsonar-cli ripristina [N]        elenca i punti di ripristino, o rimette il numero N
      netsonar-cli connessione           com'è configurata la rete
      netsonar-cli qualita               latenza a riposo e con la linea piena (circa 15 secondi)
      netsonar-cli interferenze          VPN, firewall, proxy, ispezione del traffico
    """);

async Task<int> AnalizzaAsync(bool json)
{
    var motore = new Motore();
    var referti = await motore.AnalizzaAsync(null, avanzamento, ct);
    avanzamento.Pulisci();

    if (json)
        return Stampa(JsonSerializer.Serialize(referti.Select(r => new
        {
            r.Id, r.Nome, r.Categoria, Esito = r.Esito.ToString(), Attuale = r.ValoreAttuale,
            Consigliato = r.ValoreConsigliato, r.Sintesi, r.Correggibile, r.Facoltativa, r.Dettagli,
        }), Motore.OpzioniJson));

    Console.WriteLine(Tenue(motore.Contesto!.DescrizionePc));
    Console.WriteLine(Tenue(motore.Contesto.Scheda.ToString()));
    foreach (var gruppo in referti.GroupBy(r => r.Categoria))
    {
        Console.WriteLine($"\n{Forte(gruppo.Key)}");
        foreach (var r in gruppo)
        {
            string segno = r.Esito switch
            {
                Esito.Ottimale => Verde("✓"),
                Esito.DaMigliorare => Giallo("!"),
                Esito.Problema or Esito.Errore => Rosso("✗"),
                _ => Tenue("·"),
            };
            string valore = r.ValoreAttuale + (r.ValoreConsigliato.Length > 0 ? $" → {r.ValoreConsigliato}" : "");
            Console.WriteLine($" {segno} {r.Nome}  {Tenue(valore)}");
            Console.WriteLine($"   {r.Sintesi}");
            if (r.Correggibile) Console.WriteLine(Tenue($"   {(r.Facoltativa ? "facoltativa" : "correggibile")}: netsonar-cli applica {r.Id}"));
        }
    }

    int daFare = referti.Count(r => r is { Correggibile: true, Facoltativa: false });
    int segnalati = referti.Count(r => r.SoloSegnalazione && r.Esito is Esito.DaMigliorare or Esito.Problema && !r.Correggibile);
    Console.WriteLine();
    return Stampa(daFare + segnalati == 0
        ? Verde("Niente da correggere.")
        : Giallo($"Da correggere: {daFare}. Da controllare a mano: {segnalati}."));
}

async Task<int> ApplicaAsync(string[] id)
{
    var motore = new Motore();
    var referti = await motore.AnalizzaAsync(null, avanzamento, ct);
    avanzamento.Pulisci();

    if (id.FirstOrDefault(i => !referti.Any(r => r.Id == i && r.Correggibile)) is { } ignoto)
        return Errore($"«{ignoto}» non è fra le correzioni disponibili adesso.");

    // Senza nomi si applicano solo le correzioni vere: quelle facoltative vanno chieste.
    var scelte = referti.Where(r => id.Length > 0 ? id.Contains(r.Id) : r is { Correggibile: true, Facoltativa: false }).ToList();
    if (scelte.Count == 0) return Stampa(Verde("Niente da correggere."));

    foreach (var r in scelte) Console.WriteLine($" · {r.Nome}: {r.ValoreAttuale} → {r.ValoreConsigliato}");
    if (!Conferma("Applico? La connessione potrebbe cadere per qualche secondo.")) return 1;

    var (esiti, percorso) = await motore.ApplicaAsync(scelte, avanzamento, ct);
    avanzamento.Pulisci();
    int codice = Riepilogo(esiti, i => scelte.First(r => r.Id == i).Nome);
    if (scelte.Any(r => r.RichiedeRiavvioPc && esiti.Any(e => e.RilevatoreId == r.Id && e.Riuscita)))
        Console.WriteLine(Giallo("Alcune modifiche diventano attive dopo un riavvio del PC."));
    Console.WriteLine(Tenue($"Punto di ripristino: {percorso}"));
    return codice;
}

async Task<int> RipristinaAsync(string? numero)
{
    var punti = Motore.ElencaPuntiRipristino(Motore.CartellaDati);
    if (punti.Count == 0) return Stampa("Non ci sono punti di ripristino.");

    if (numero is null)
    {
        for (int i = 0; i < punti.Count; i++)
        {
            var p = punti[i].Punto;
            Console.WriteLine($"{Forte($"{i + 1}.")} {p.Creato:dddd d MMMM yyyy, HH:mm}  {Tenue(p.SchedaRete)}");
            foreach (var v in p.Voci) Console.WriteLine($"   {v.Nome}: {Motore.Leggibile(v)}  {Tenue($"(messo: {v.ValoreApplicato})")}");
        }
        return 0;
    }

    if (!int.TryParse(numero, out int n) || n < 1 || n > punti.Count) return Errore($"Scegli un numero da 1 a {punti.Count}.");
    var punto = punti[n - 1].Punto;
    foreach (var v in punto.Voci) Console.WriteLine($" · {v.Nome}: torna a {Motore.Leggibile(v)}");
    if (!Conferma("Ripristino? La connessione potrebbe cadere per qualche secondo.")) return 1;

    var esiti = await Motore.RipristinaAsync(punto, null, avanzamento, ct);
    avanzamento.Pulisci();
    return Riepilogo(esiti, i => punto.Voci.FirstOrDefault(v => v.RilevatoreId == i)?.Nome ?? "Connessione");
}

async Task<int> ConnessioneAsync()
{
    var scheda = await Scheda.PrincipaleAsync();
    if (scheda is null) return Errore("Nessuna scheda di rete attiva con un indirizzo IP.");
    foreach (var g in await InfoConnessione.RaccogliAsync(scheda))
    {
        Console.WriteLine($"\n{Forte(g.Titolo)}");
        foreach (var v in g.Voci) Console.WriteLine($"  {v.Etichetta,-26} {v.Valore}");
    }
    return 0;
}

async Task<int> QualitaAsync()
{
    var r = await AnalisiQualita.EseguiAsync(true, avanzamento, ct);
    avanzamento.Pulisci();
    if (r.Avvertenza is not null) Console.WriteLine(Giallo(r.Avvertenza));
    if (r.Riposo is null) return 1;

    void Voto(string nome, Voto v, string dati) =>
        Console.WriteLine($" {(v.Punteggio >= 70 ? Verde(v.Lettera) : v.Punteggio >= 50 ? Giallo(v.Lettera) : Rosso(v.Lettera)),-3} {Forte(nome)}  {Tenue(dati)}");

    Voto("Complessivo", r.VotoComplessivo, r.VotoComplessivo.Giudizio);
    Voto("Sotto carico", r.VotoBufferbloat, $"da {r.Riposo.Media:0.0} a {r.SottoCarico?.Media ?? 0:0.0} ms con {r.MbitAlSecondo:0} Mbit/s");
    Voto("Regolarità", r.VotoJitter, $"jitter {r.Riposo.Jitter:0.00} ms");
    Voto("Perdita", r.VotoPerdita, $"{r.Riposo.Inviati - r.Riposo.Ricevuti} persi su {r.Riposo.Inviati}");
    return 0;
}

async Task<int> InterferenzeAsync()
{
    var trovate = await AnalisiInterferenze.EseguiAsync(avanzamento, ct);
    avanzamento.Pulisci();
    if (trovate.Count == 0) return Stampa(Verde("Nessuna interferenza rilevata."));
    foreach (var i in trovate.OrderByDescending(x => x.Gravita))
    {
        Console.WriteLine(i.Gravita switch { Gravita.Problema => Rosso(i.Titolo), Gravita.Attenzione => Giallo(i.Titolo), _ => Forte(i.Titolo) });
        Console.WriteLine($"  {Tenue(i.Dettaglio)}\n  {i.CosaFare}\n");
    }
    return 0;
}

int Riepilogo(List<EsitoOperazione> esiti, Func<string, string> nome)
{
    foreach (var e in esiti)
        Console.WriteLine(e.Riuscita ? $" {Verde("✓")} {nome(e.RilevatoreId)}" : $" {Rosso("✗")} {nome(e.RilevatoreId)}: {e.Errore}");
    return esiti.All(e => e.Riuscita) ? 0 : 1;
}

bool Conferma(string domanda)
{
    // Senza un terminale davanti nessuno può rispondere: meglio non fare niente.
    if (Console.IsInputRedirected) { Errore("Serve una conferma: esegui il comando da un terminale."); return false; }
    Console.Write($"{domanda} [s/N] ");
    return Console.ReadLine()?.Trim().ToLowerInvariant() is "s" or "si" or "sì";
}

/// <summary>Una riga che si riscrive da sola; muta se stderr non è un terminale.</summary>
internal sealed class Avanzamento(bool attivo) : IProgress<string>
{
    public void Report(string messaggio) { if (attivo) Console.Error.Write($"\r\e[2K\e[2m{messaggio}\e[0m"); }
    public void Pulisci() { if (attivo) Console.Error.Write("\r\e[2K"); }
}
