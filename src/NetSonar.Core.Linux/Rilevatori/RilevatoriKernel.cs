using System.Text.Json;

namespace NetSonar.Core.Rilevatori;

/// <summary>La coda di uscita: decide se un download può far aspettare un gioco.</summary>
public sealed class RilevatoreCoda : RilevatoreSysctl
{
    private static readonly string[] Buone = ["fq_codel", "fq", "cake", "fq_pie"];

    public override string Id => "rete.coda";
    public override string Nome => "Gestione della coda di uscita";
    public override string Categoria => "Sistema";
    public override string Chiave => ParametriKernel.Coda;
    public override string ValoreCorretto(Contesto ctx) => "fq_codel";

    public override async Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        var code = await CodeAsync(ctx.Scheda.Nome);
        // Il Wi-Fi moderno ha fq_codel dentro il kernel e si presenta senza coda.
        bool interna = code.Count > 0 && code.All(c => c == "noqueue");
        bool predefinita = Buone.Contains(Sistema.Sysctl(Chiave) ?? "");
        // Se la coda della scheda non si può leggere, vale quella predefinita.
        bool buona = interna || (code.Count > 0 ? code.All(Buone.Contains) : predefinita);
        bool dalRiavvio = !buona && predefinita;
        string attuale = interna ? "interna al Wi-Fi" : code.Count > 0 ? string.Join(", ", code) : Sistema.Sysctl(Chiave) ?? "?";

        return new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = attuale,
            ValoreConsigliato = buona || dalRiavvio ? "" : "fq_codel",
            Esito = buona ? Esito.Ottimale : dalRiavvio ? Esito.Informativo : Esito.DaMigliorare,
            Rischio = Rischio.Nullo,
            RichiedeRiavvioPc = true,
            Sintesi = buona
                ? "Il traffico leggero (giochi, voce) non resta in fila dietro a quello pesante."
                : dalRiavvio
                ? "Già corretta nel sistema: la scheda la userà dal prossimo riavvio del PC."
                : "I pacchetti escono in ordine di arrivo: un caricamento pesante fa aspettare tutto il resto.",
            Spiegazione =
                "Quando la scheda ha più pacchetti di quanti ne può spedire, li mette in coda. Una coda semplice li "
                + "serve in ordine di arrivo; fq_codel li divide per connessione e tiene corta la fila, così un "
                + "caricamento in corso non rallenta il gioco. È quella predefinita di CachyOS.",
            Beneficio = "Latenza stabile anche mentre il PC sta inviando dati.",
        };
    }

    /// <summary>Le code effettive della scheda, escluso il contenitore «mq» delle schede con più canali.</summary>
    private static async Task<List<string>> CodeAsync(string scheda)
    {
        var u = await Sistema.EseguiAsync("tc", ["-j", "qdisc", "show", "dev", scheda], 5_000);
        if (!u.Ok) return [];
        try
        {
            using var doc = JsonDocument.Parse(u.StdOut);
            return doc.RootElement.EnumerateArray().Select(q => q.GetProperty("kind").GetString()!)
                .Where(k => k is not ("mq" or "ingress" or "clsact")).Distinct().ToList();
        }
        catch { return []; }
    }
}

/// <summary>L'algoritmo che decide a che velocità spedire i dati TCP.</summary>
public sealed class RilevatoreCongestione : RilevatoreSysctl
{
    public override string Id => "rete.congestione";
    public override string Nome => "Controllo della congestione TCP";
    public override string Categoria => "Sistema";
    public override string Chiave => ParametriKernel.Congestione;
    public override string ValoreCorretto(Contesto ctx) => Disponibile() ?? "cubic";

    /// <summary>La versione più recente di BBR offerta da questo kernel; quello di CachyOS ha anche la terza.</summary>
    private static string? Disponibile()
    {
        string pronti = Sistema.Sysctl("net.ipv4.tcp_available_congestion_control") ?? "";
        string moduli = $"/lib/modules/{Sistema.LeggiFile("/proc/sys/kernel/osrelease")}/kernel/net/ipv4";
        return new[] { "bbr3", "bbr" }.FirstOrDefault(n =>
            pronti.Split(' ').Contains(n)
            || (Directory.Exists(moduli) && Directory.EnumerateFiles(moduli, $"tcp_{n}.ko*").Any()));
    }

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        string attuale = Sistema.Sysctl(Chiave) ?? "?";
        string? bbr = Disponibile();
        bool giaBbr = attuale.StartsWith("bbr", StringComparison.Ordinal);
        if (!giaBbr && bbr is null) return Task.FromResult(NonApplicabile("Questo kernel non offre alternative a " + attuale + "."));

        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = attuale,
            ValoreConsigliato = giaBbr ? "" : bbr!,
            Esito = giaBbr ? Esito.Ottimale : Esito.Informativo,
            Facoltativa = !giaBbr,
            Sintesi = giaBbr
                ? "Usa BBR: regola l'invio misurando la linea invece di aspettare le perdite."
                : $"{attuale} va bene. {bbr} può rendere più veloci gli invii su linee lontane o che perdono pacchetti; "
                  + "non cambia i download né i giochi.",
            Spiegazione =
                "Quando il PC spedisce dati via TCP deve indovinare quanto veloce può andare. Cubic accelera finché "
                + "perde un pacchetto, poi rallenta. BBR misura banda e ritardo e si regola su quelli.\n\n"
                + "Vale solo per ciò che questo PC invia: caricamenti, backup, dirette. I download dipendono "
                + "dall'algoritmo del server, e i giochi usano UDP. Per questo è una scelta facoltativa e non una correzione.",
            Beneficio = "Caricamenti più costanti verso server lontani o su linee con perdite.",
        };
        return Task.FromResult(r);
    }
}

/// <summary>La difesa del TCP quando un router scarta i pacchetti grossi senza dirlo.</summary>
public sealed class RilevatoreSondaMtu : RilevatoreSysctl
{
    public override string Id => "rete.mtu-tcp";
    public override string Nome => "Difesa dai router muti";
    public override string Categoria => "Sistema";
    public override string Chiave => ParametriKernel.SondaMtu;
    public override string ValoreCorretto(Contesto ctx) => "1";

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        bool accesa = Sistema.Sysctl(Chiave) is "1" or "2";
        // Serve solo dove i messaggi «troppo grande» non arrivano: se la misura è riuscita, arrivano.
        // Il kill switch di una VPN non conta: lì è il PC a bloccare, non la linea.
        bool filtrato = ctx.Mtu is { Riuscita: false };

        return Task.FromResult(new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = accesa ? "accesa" : "spenta",
            ValoreConsigliato = filtrato && !accesa ? "accesa" : "",
            Esito = filtrato && !accesa ? Esito.DaMigliorare : Esito.Ottimale,
            Rischio = Rischio.Nullo,
            Sintesi = accesa
                ? "Se una connessione si blocca sui pacchetti grossi, il kernel li rimpicciolisce da solo."
                : filtrato
                    ? "La linea filtra i messaggi di errore: se un pacchetto è troppo grande il PC non lo viene a sapere."
                    : "Non serve: nessun segno di router che scartano pacchetti in silenzio.",
            Spiegazione =
                "Quando un pacchetto è troppo grande, il router dovrebbe rispondere con un messaggio di errore. Alcuni "
                + "operatori filtrano quei messaggi e la connessione resta appesa: certe pagine non si aprono, altre sì. "
                + "Con questa opzione il kernel se ne accorge e prova da solo con pacchetti più piccoli.",
            Beneficio = "Le connessioni TCP non restano appese; quando non serve non fa nulla.",
        });
    }
}

/// <summary>Quanti dati possono essere in viaggio: limita la velocità dei download da server lontani.</summary>
public sealed class RilevatoreFinestraTcp : RilevatoreSysctl
{
    private const double SecondiRiferimento = 0.030;   // andata e ritorno verso un server europeo
    private const long Consigliato = 33_554_432;       // il predefinito dei kernel recenti

    public override string Id => "rete.finestra-tcp";
    public override string Nome => "Finestra di ricezione TCP";
    public override string Categoria => "Sistema";
    public override string Chiave => ParametriKernel.FinestraRicezione;

    public override string ValoreCorretto(Contesto ctx)
    {
        var v = Valori();
        return $"{v[0]} {v[1]} {Consigliato}";
    }

    private long[] Valori()
    {
        var v = (Sistema.Sysctl(Chiave) ?? "").Split(' ').Select(x => long.TryParse(x, out long n) ? n : 0).ToArray();
        return v.Length == 3 ? v : [4096, 131072, 0];
    }

    public override Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        long massimo = Valori()[2];
        if (massimo == 0) return Task.FromResult(Errore("Non riesco a leggere la finestra di ricezione."));

        long bps = ctx.Scheda.VelocitaBps > 0 ? ctx.Scheda.VelocitaBps : 1_000_000_000;
        // Metà dello spazio serve al kernel per la gestione: i dati in viaggio sono circa l'altra metà.
        long necessari = Math.Min(Consigliato, (long)(bps / 8.0 * SecondiRiferimento * 2));
        bool basta = massimo >= necessari;

        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = $"{massimo / 1048576.0:0.#} MB",
            ValoreConsigliato = basta ? "" : $"{Consigliato / 1048576} MB",
            Esito = basta ? Esito.Ottimale : Esito.DaMigliorare,
            Rischio = Rischio.Nullo,
            Sintesi = basta
                ? $"Abbastanza grande per riempire un collegamento da {ctx.Scheda.VelocitaLeggibile}."
                : $"Un singolo download non può sfruttare tutto il collegamento da {ctx.Scheda.VelocitaLeggibile}.",
            Spiegazione =
                "È quanti dati il PC accetta prima di dover confermare. Più la linea è veloce e il server lontano, "
                + "più dati sono in viaggio: se la finestra è piccola il server si ferma ad aspettare. "
                + "Il kernel la usa solo quando serve, quindi un massimo alto non occupa memoria.",
            Beneficio = "Download singoli più veloci da server lontani.",
        };
        r.Dettagli.Add($"Per {ctx.Scheda.VelocitaLeggibile} e {SecondiRiferimento * 1000:0} ms di distanza servono circa {necessari / 1048576.0:0.#} MB.");
        return Task.FromResult(r);
    }
}

/// <summary>Chi risponde davvero alle richieste DNS: su Linux due configurazioni possono contraddirsi.</summary>
public sealed class RilevatoreDns : RilevatoreBase
{
    private const string Collegamento = "/run/systemd/resolve/stub-resolv.conf";

    public override string Id => "dns.percorso";
    public override string Nome => "Percorso delle richieste DNS";
    public override string Categoria => "Sistema";

    public override async Task<Referto> AnalizzaAsync(Contesto ctx, CancellationToken ct = default)
    {
        var stato = await Sistema.EseguiAsync("systemctl", ["is-active", "systemd-resolved"], 5_000);
        string? destinazione = null;
        try { destinazione = File.ResolveLinkTarget("/etc/resolv.conf", true)?.FullName; } catch (IOException) { }

        var server = new List<string>();
        try
        {
            server = File.ReadLines("/etc/resolv.conf").Where(r => r.StartsWith("nameserver ", StringComparison.Ordinal))
                .Select(r => r[11..].Trim()).ToList();
        }
        catch (IOException) { }

        bool resolved = stato.StdOut.Trim() == "active";
        bool collegato = destinazione?.StartsWith("/run/systemd/resolve/", StringComparison.Ordinal) == true
                      || server.Contains("127.0.0.53");
        string elenco = server.Count > 0 ? string.Join(", ", server) : "nessuno";

        var r = new Referto
        {
            Id = Id, Nome = Nome, Categoria = Categoria,
            ValoreAttuale = collegato ? "systemd-resolved" : elenco,
            SoloSegnalazione = true,
            Spiegazione =
                "Le applicazioni leggono /etc/resolv.conf per sapere a chi chiedere gli indirizzi dei siti. Su CachyOS "
                + "quel file rimanda a systemd-resolved, che conosce i DNS di ogni rete e può cifrare le richieste. "
                + "Se un programma lo sostituisce, i DNS scelti nelle impostazioni di rete vengono ignorati.",
        };

        if (server.Count == 0)
        {
            r.Esito = Esito.Problema;
            r.Sintesi = "Nessun server DNS configurato: i siti non si possono aprire per nome.";
        }
        else if (!resolved || collegato)
        {
            r.Esito = Esito.Ottimale;
            r.Sintesi = collegato
                ? "Le richieste passano da systemd-resolved, come previsto da CachyOS."
                : $"Le richieste vanno direttamente a {elenco}.";
        }
        else if (ctx.Tunnel is not null)
        {
            r.Esito = Esito.Informativo;
            r.Sintesi = $"Con la VPN attiva le richieste vanno al suo server ({elenco}), non ai DNS del profilo di rete. "
                      + "È normale: evita che i siti visitati si vedano fuori dal tunnel.";
        }
        else
        {
            r.Esito = Esito.DaMigliorare;
            r.ValoreConsigliato = "systemd-resolved";
            r.Sintesi = $"/etc/resolv.conf è stato sostituito: si usa {elenco} e i DNS del profilo di rete vengono ignorati.";
            r.Dettagli.Add("Succede quando una VPN si chiude male. Per rimetterlo a posto, da terminale: "
                         + $"sudo ln -sf {Collegamento} /etc/resolv.conf");
        }
        return r;
    }
}
