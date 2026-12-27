namespace NetSonar.Core;

/// <summary>
/// Le modifiche alla scheda passano tutte dal profilo di NetworkManager: restano dopo il
/// riavvio, si vedono nelle impostazioni di rete di KDE e si annullano allo stesso modo.
/// Se servono permessi li chiede NetworkManager con la finestra di autenticazione del desktop.
/// </summary>
public static class NetworkManager
{
    /// <summary>Le sole proprietà che NetSonar scrive. Un punto di ripristino che ne contiene altre viene rifiutato.</summary>
    private static readonly HashSet<string> Gestite = new(StringComparer.Ordinal)
    {
        "802-3-ethernet.mtu", "802-11-wireless.mtu", "802-11-wireless.powersave",
        "ethtool.eee-enabled", "ethtool.pause-autoneg", "ethtool.pause-rx", "ethtool.pause-tx",
        "ethtool.ring-rx", "ethtool.coalesce-rx-usecs",
        "ipv4.method", "ipv4.addresses", "ipv4.gateway", "ipv4.dns", "ipv4.ignore-auto-dns",
        "ipv6.dns", "ipv6.ignore-auto-dns", "connection.dns-over-tls",
    };

    public sealed record ProfiloAttivo(string Uuid, string Nome);

    /// <summary>Il profilo attivo su ogni scheda gestita da NetworkManager.</summary>
    public static async Task<Dictionary<string, ProfiloAttivo>> ProfiliAttiviAsync()
    {
        var risultato = new Dictionary<string, ProfiloAttivo>();
        // Il nome è in fondo di proposito: è l'unico campo che può contenere due punti.
        var u = await Sistema.EseguiAsync("nmcli", ["-t", "-e", "no", "-f", "DEVICE,CON-UUID,CONNECTION", "device"], 10_000);
        if (!u.Ok) return risultato;

        foreach (var riga in u.StdOut.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var c = riga.Split(':', 3);
            if (c.Length == 3 && c[1].Length == 36) risultato[c[0]] = new ProfiloAttivo(c[1], c[2]);
        }
        return risultato;
    }

    /// <summary>I valori salvati nel profilo, così come nmcli li restituisce e li riaccetta.</summary>
    public static async Task<Dictionary<string, string>> LeggiAsync(string uuid, IReadOnlyList<string> proprieta)
    {
        var u = await Sistema.EseguiAsync("nmcli",
            ["-t", "-e", "no", "-f", string.Join(',', proprieta), "connection", "show", "uuid", uuid], 10_000);
        if (!u.Ok) throw new InvalidOperationException($"NetworkManager non legge il profilo: {u.Tutto}");

        // Righe «nome:valore». Quelle di ethtool mancano del tutto quando non sono impostate:
        // si parte quindi da un elenco vuoto e si riempie ciò che c'è.
        var valori = proprieta.ToDictionary(p => p, _ => "");
        foreach (var riga in u.StdOut.Split('\n'))
        {
            var c = riga.Split(':', 2);
            if (c.Length == 2 && valori.ContainsKey(c[0])) valori[c[0]] = c[1].Trim();
        }
        return valori;
    }

    /// <summary>Scrive tutte le proprietà in un colpo solo: o cambiano tutte o nessuna. Null se riuscito.</summary>
    public static async Task<string?> ImpostaAsync(string uuid, IReadOnlyDictionary<string, string> valori)
    {
        if (valori.Keys.FirstOrDefault(k => !Gestite.Contains(k)) is { } estranea)
            return $"«{estranea}» non è una proprietà gestita da NetSonar.";

        var argomenti = new List<string> { "connection", "modify", "uuid", uuid };
        foreach (var (k, v) in valori) { argomenti.Add(k); argomenti.Add(v); }

        // Tempo lungo: potrebbe esserci una finestra di autenticazione aperta.
        var u = await Sistema.EseguiAsync("nmcli", argomenti, 180_000);
        return u.Ok ? null : u.Tutto;
    }

    /// <summary>Applica alla scheda le modifiche del profilo senza far cadere la connessione, se possibile.</summary>
    public static async Task<bool> RiapplicaAsync(string scheda) =>
        (await Sistema.EseguiAsync("nmcli", ["device", "reapply", scheda], 60_000)).Ok;

    /// <summary>Riattiva il profilo da capo: la connessione cade per qualche secondo.</summary>
    public static async Task<string?> RiattivaAsync(string uuid, string scheda)
    {
        var u = await Sistema.EseguiAsync("nmcli",
            ["--wait", "45", "connection", "up", "uuid", uuid, "ifname", scheda], 60_000);
        return u.Ok ? null : u.Tutto;
    }

    /// <summary>I valori di un'interrogazione su una scheda, per esempio IP4.DNS.</summary>
    public static async Task<List<string>> LeggiSchedaAsync(string scheda, string campo)
    {
        var u = await Sistema.EseguiAsync("nmcli", ["-e", "no", "-g", campo, "device", "show", scheda], 10_000);
        return u.Ok
            ? u.StdOut.Split(['\n', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
            : [];
    }
}
