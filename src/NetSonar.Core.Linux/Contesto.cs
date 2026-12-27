namespace NetSonar.Core;

/// <summary>
/// Tutto ciò che il programma ha scoperto della macchina, condiviso fra i rilevatori
/// perché le misure costose (l'MTU su tutte) si facciano una volta sola.
/// </summary>
public sealed class Contesto
{
    public required Scheda Scheda { get; init; }
    public required bool Portatile { get; init; }
    public required string DescrizionePc { get; init; }

    /// <summary>Risultato della misura dell'MTU sulla scheda fisica. Null finché non è stata fatta.</summary>
    public MisuraMtu.Risultato? Mtu { get; private set; }

    /// <summary>Vero se il firewall di questo PC (di solito il kill switch della VPN) ha fermato le sonde.</summary>
    public bool MisuraBloccata { get; private set; }

    /// <summary>La VPN da cui passa il traffico, se ce n'è una.</summary>
    public Tunnel? Tunnel { get; private set; }

    /// <summary>La stessa misura, fatta dentro la VPN.</summary>
    public MisuraMtu.Risultato? MtuTunnel { get; private set; }

    /// <summary>
    /// Prepara il contesto analizzando la macchina. Non modifica nulla e non richiede privilegi.
    /// </summary>
    /// <param name="misuraMtu">
    /// Falso per il ripristino: si rimettono valori già noti e non serve aspettare le sonde.
    /// </param>
    public static async Task<Contesto?> CreaAsync(
        Scheda? schedaScelta = null,
        IProgress<string>? avanzamento = null,
        CancellationToken ct = default,
        bool misuraMtu = true)
    {
        avanzamento?.Report("Cerco le schede di rete…");
        var scheda = schedaScelta ?? await Scheda.PrincipaleAsync();
        if (scheda is null) return null;

        avanzamento?.Report($"Scheda scelta: {scheda.Nome}");
        var ctx = new Contesto
        {
            Scheda = scheda,
            Portatile = Sistema.EPortatile(),
            DescrizionePc = Sistema.DescriviPc(),
        };
        if (!misuraMtu) return ctx;

        ctx.Tunnel = (await Vpn.TunnelAttiviAsync()).FirstOrDefault(t => t.StradaPrincipale);

        // Le sonde escono sempre dalla scheda fisica: con una VPN attiva, seguendo la strada
        // normale si misurerebbe il tunnel e si scriverebbe il suo MTU sulla scheda.
        try
        {
            ctx.Mtu = await MisuraMtu.RilevaAsync(scheda.LeggiMtu(), avanzamento, ct, scheda.Nome);
        }
        catch (SondaBloccataException)
        {
            ctx.MisuraBloccata = true;
        }

        if (ctx.Tunnel is { } t)
        {
            avanzamento?.Report($"Misuro l'MTU dentro la VPN ({t.Nome})…");
            try { ctx.MtuTunnel = await MisuraMtu.RilevaAsync(t.Mtu, avanzamento, ct, t.Nome); }
            catch (SondaBloccataException) { }
        }

        return ctx;
    }
}
