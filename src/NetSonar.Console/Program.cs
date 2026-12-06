using System.Text;
using NetSonar.Core;
using NetSonar.Core.Diagnostica;

// Banco di prova del motore: analizza e stampa, non modifica mai nulla.
// I separatori sono ASCII di proposito: la console di Windows e i vari
// editor trattano i caratteri di disegno in modo incoerente, e non vale
// la pena rischiare di corrompere un file per due cornici.

Console.OutputEncoding = Encoding.UTF8;

void Titolo(string t)
{
    Console.WriteLine();
    Console.WriteLine("  " + new string('=', 66));
    Console.WriteLine("   " + t);
    Console.WriteLine("  " + new string('=', 66));
}

Console.WriteLine();
Console.WriteLine($"  {Identita.Nome} {Identita.Versione} - banco di prova del motore");
Console.WriteLine($"  di {Identita.Autore} - questo strumento analizza soltanto, non applica nulla");

// ---------------- schede trovate ----------------
Titolo("SCHEDE DI RETE");
var schede = Scheda.Elenca();
foreach (var s in schede)
{
    string segno = s.EAttiva ? "*" : " ";
    Console.WriteLine($"  {segno} {s.Nome,-22} {s.Descrizione}");
    Console.WriteLine($"      {s.VelocitaLeggibile,-12} stato={s.Stato}  ipv4={s.HaIndirizzoIPv4}  gateway={s.HaGateway}");
    Console.WriteLine($"      chiave: {s.ChiaveClasse ?? "NON TROVATA"}{(s.DriverGenerico ? "   [driver generico Microsoft]" : "")}");
}

var principale = Scheda.Principale(schede);
if (principale is null)
{
    Console.WriteLine();
    Console.WriteLine("  Nessuna scheda attiva con un indirizzo IP: mi fermo.");
    return 1;
}

Console.WriteLine();
Console.WriteLine($"  Scheda scelta: {principale}");

// ---------------- MTU: le due letture a confronto ----------------
// La 0.2 leggeva IPv4InterfaceProperties.Mtu, che resta a 1500 anche quando l'MTU IPv4
// è stato abbassato: da qui il «risulta sempre non impostato». Qui si vedono affiancate.
Titolo("MTU: COSA RIPORTA WINDOWS");
int mtu4 = principale.LeggiMtu(System.Net.Sockets.AddressFamily.InterNetwork);
int mtu6 = principale.LeggiMtu(System.Net.Sockets.AddressFamily.InterNetworkV6);
int mtuDotNet = -1;
try
{
    mtuDotNet = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces()
        .First(n => n.Id == principale.Guid).GetIPProperties().GetIPv4Properties().Mtu;
}
catch { }
Console.WriteLine($"  Indice interfaccia                     : {principale.Indice}");
Console.WriteLine($"  MTU IPv4 (come netsh e Get-NetIPInterface): {mtu4}");
Console.WriteLine($"  MTU IPv6                               : {mtu6}");
Console.WriteLine($"  .NET IPv4Properties.Mtu (lettura 0.2)  : {mtuDotNet}"
    + (mtuDotNet != mtu4 ? "   <- diverso: era questo l'errore" : ""));
Console.WriteLine($"  Struttura MIB_IPINTERFACE_ROW          : {InterfacciaIp.DimensioneStruttura} byte (attesi 168)");

// ---------------- proprieta' esposte dal driver ----------------
Titolo("PROPRIETA AVANZATE ESPOSTE DAL DRIVER");
var disponibili = principale.ElencaProprietaDisponibili();
Console.WriteLine($"  Trovate {disponibili.Count} proprieta'. Le righe con -> sono quelle che il programma sa gestire.");
Console.WriteLine();
foreach (var (chiave, etichetta) in disponibili.OrderBy(x => x.Key))
{
    bool nota = NetSonar.Core.Rilevatori.BaseConoscenza.PerChiave(chiave) is not null;
    string valore = principale.LeggiProprieta(chiave) ?? "?";
    Console.WriteLine($"  {(nota ? "->" : "  ")} {chiave,-26} = {valore,-8} {etichetta}");
}

// ---------------- pannello connessione ----------------
Titolo("PANNELLO CONNESSIONE");
foreach (var gruppo in InfoConnessione.Raccogli(principale))
{
    Console.WriteLine();
    Console.WriteLine($"  [{gruppo.Titolo}]");
    Console.WriteLine($"   {gruppo.Sottotitolo}");
    foreach (var v in gruppo.Voci)
        Console.WriteLine($"     {v.Etichetta,-28} {v.Valore}");
}

// ---------------- analisi ----------------
Titolo("ANALISI");
var avanzamento = new Progress<string>(m => Console.WriteLine($"   . {m}"));
var motore = new Motore();
List<Referto> referti;

try
{
    referti = await motore.AnalizzaAsync(principale, avanzamento);
}
catch (Exception ex)
{
    Console.WriteLine($"  Analisi non riuscita: {ex.Message}");
    return 1;
}

var ctx = motore.Contesto!;
Console.WriteLine();
Console.WriteLine($"  PC             : {ctx.DescrizionePc}");
Console.WriteLine($"  Amministratore : {(ctx.Amministratori ? "si" : "no (l'analisi funziona lo stesso)")}");

string mtu = ctx.Mtu?.Riuscita == true
    ? $"{ctx.Mtu.MtuRilevato} - {ctx.Mtu.Interpretazione}"
      + (ctx.Mtu.LimitataDallaScheda ? " [misura limitata dall'MTU della scheda]" : "")
    : ctx.Mtu?.Nota ?? "non misurato";
Console.WriteLine($"  MTU misurato   : {mtu}");
Console.WriteLine();

foreach (var gruppo in referti.GroupBy(r => r.Categoria))
{
    Console.WriteLine($"  [{gruppo.Key}]");
    foreach (var r in gruppo)
    {
        string segno = r.Esito switch
        {
            Esito.Ottimale => " OK   ",
            Esito.DaMigliorare => " MIGL ",
            Esito.Problema => " PROBL",
            Esito.NonApplicabile => " n/d  ",
            Esito.Errore => " ERR  ",
            _ => " info ",
        };
        Console.WriteLine($"   [{segno}] {r.Nome,-42} {r.ValoreAttuale,-24} -> {r.ValoreConsigliato}");
        if (!string.IsNullOrWhiteSpace(r.Sintesi))
            Console.WriteLine($"             {r.Sintesi}");
        if (r.Id == "rete.mtu")
            foreach (var d in r.Dettagli)
                Console.WriteLine($"               · {d}");
    }
    Console.WriteLine();
}

Console.WriteLine($"  RIEPILOGO: {referti.Count} controlli - "
    + $"{referti.Count(r => r.Esito == Esito.Ottimale)} già a posto - "
    + $"{referti.Count(r => r.Correggibile)} correggibili - "
    + $"{referti.Count(r => r.Esito == Esito.NonApplicabile)} non applicabili");

// ---------------- interferenze ----------------
Titolo("INTERFERENZE");
var interferenze = await AnalisiInterferenze.EseguiAsync(avanzamento);
Console.WriteLine();
if (interferenze.Count == 0)
{
    Console.WriteLine("  Nessuna interferenza rilevata.");
}
else
{
    foreach (var i in interferenze)
    {
        Console.WriteLine($"  [{i.Gravita}] {i.Titolo}");
        Console.WriteLine($"     {i.Dettaglio}");
        Console.WriteLine();
    }
}

Console.WriteLine("  (il banco di prova non applica nulla)");
Console.WriteLine();
return 0;
