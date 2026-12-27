using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using NetSonar.Core;
using NetSonar.Core.Diagnostica;

namespace NetSonar.App;

public sealed partial class MainWindow : Window
{
    private readonly Motore _motore = new();
    private List<Referto> _referti = [];

    private readonly ObservableCollection<VoceReferto> _vociReferto = [];
    private readonly ObservableCollection<VoceCorrezione> _vociCorrezione = [];
    private readonly ObservableCollection<PuntoVista> _puntiRipristino = [];

    /// <summary>Vero mentre un'operazione lunga è in corso: evita due modifiche di rete sovrapposte.</summary>
    private bool _occupato;

    /// <summary>La scheda mostrata in Connessione e la sua configurazione letta all'ultimo caricamento.</summary>
    private Scheda? _schedaRete;
    private ConfigurazioneRete.Richiesta? _ipAttuale;
    private readonly List<RadioButton> _chipDns = [];

    private readonly IProgress<string> _stato;
    private readonly Dictionary<RadioButton, (Control Vista, string Titolo, string Sotto)> _pagine;

    public MainWindow()
    {
        InitializeComponent();

        Title = $"{Identita.Nome} — Assistente di connessione";
        txtVersione.Text = $"{Identita.Nome} {Identita.Versione}\ndi {Identita.Autore}";
        _stato = new Progress<string>(m => txtStato.Text = m);

        listaReferti.ItemsSource = _vociReferto;
        listaCorrezioni.ItemsSource = _vociCorrezione;
        listaRipristini.ItemsSource = _puntiRipristino;

        _pagine = new()
        {
            [navAnalisi] = (vistaAnalisi, "Analisi", "Misura la connessione di questo PC e dice cosa si può migliorare."),
            [navConnessione] = (vistaConnessione, "Connessione", "Tutto quello che c'è da sapere sulla tua rete, e come cambiare IP e DNS."),
            [navCorrezioni] = (vistaCorrezioni, "Correzioni", "Scegli cosa applicare. Ogni modifica è annullabile."),
            [navRipristino] = (vistaRipristino, "Ripristino", "Rimetti com'erano le impostazioni cambiate da NetSonar."),
            [navQualita] = (vistaQualita, "Qualità", "Quanto è regolare la connessione, e come si comporta quando è sotto sforzo."),
            [navInterferenze] = (vistaInterferenze, "Interferenze", "Cosa si mette fra il tuo PC e Internet."),
            [navGuida] = (vistaGuida, "Guida", "Cosa fa questo programma e perché ogni correzione serve."),
        };
        foreach (var nav in _pagine.Keys)
            nav.IsCheckedChanged += (s, _) => { if (((RadioButton)s!).IsChecked == true) Naviga((RadioButton)s); };

        btnAnalizza.Click += async (_, _) => await EseguiAnalisiAsync(mostraAvanzamento: true);
        btnRianalizza.Click += async (_, _) => await EseguiAnalisiAsync(mostraAvanzamento: true);
        btnApplica.Click += async (_, _) => await ApplicaCorrezioniAsync();
        btnApplicaRete.Click += async (_, _) => await ApplicaReteAsync();
        btnAnnullaRete.Click += (_, _) => { if (_ipAttuale is not null) MostraRichiesta(_ipAttuale); };
        btnApriCartella.Click += async (_, _) => await Launcher.LaunchDirectoryInfoAsync(Directory.CreateDirectory(Motore.CartellaDati));
        btnQualita.Click += async (_, _) => await ProvaQualitaAsync();
        btnInterferenze.Click += async (_, _) => await CercaInterferenzeAsync();
        rbIpAuto.IsCheckedChanged += (_, _) => AggiornaModoIp();
        rbIpFisso.IsCheckedChanged += (_, _) => AggiornaModoIp();

        CostruisciChipDns();
        CostruisciGuida();
        navAnalisi.IsChecked = true;
    }

    // ══════════════════════════════════════════════════════════
    //  Navigazione e stato
    // ══════════════════════════════════════════════════════════

    private void Naviga(RadioButton scelta)
    {
        foreach (var (nav, pagina) in _pagine) pagina.Vista.IsVisible = nav == scelta;
        txtTitolo.Text = _pagine[scelta].Titolo;
        txtSottotitolo.Text = _pagine[scelta].Sotto;

        // Queste due pagine si caricano da sole: non serve aver fatto l'analisi.
        if (scelta == navConnessione && _schedaRete is null) _ = CaricaConnessioneAsync();
        if (scelta == navRipristino) CaricaRipristini();
        AggiornaPulsanti();
    }

    private void AggiornaPulsanti()
    {
        btnRianalizza.IsVisible = _referti.Count > 0 && vistaAnalisi.IsVisible && !_occupato;
        btnApplica.IsVisible = _vociCorrezione.Count > 0 && vistaCorrezioni.IsVisible;
        foreach (var b in new[] { btnApplica, btnApplicaRete, btnAnnullaRete, btnAnalizza, btnQualita, btnInterferenze })
            b.IsEnabled = !_occupato;
        listaRipristini.IsEnabled = !_occupato;
        Cursor = _occupato ? new Cursor(StandardCursorType.AppStarting) : Cursor.Default;
    }

    /// <summary>
    /// Esegue un'operazione lunga una alla volta, e trasforma un errore imprevisto in un messaggio
    /// invece che nella chiusura del programma.
    /// </summary>
    private async Task EseguiAsync(string titoloErrore, Func<Task> operazione)
    {
        if (_occupato) return;
        _occupato = true;
        AggiornaPulsanti();
        try
        {
            await operazione();
        }
        catch (Exception ex)
        {
            txtStato.Text = titoloErrore + ".";
            await Dialogo.AvvisaAsync(this, titoloErrore, ex.Message);
        }
        finally
        {
            _occupato = false;
            AggiornaPulsanti();
        }
    }

    // ══════════════════════════════════════════════════════════
    //  Analisi
    // ══════════════════════════════════════════════════════════

    /// <param name="mostraAvanzamento">
    /// Vero per le onde a tutto schermo nella pagina Analisi; falso quando l'analisi riparte
    /// da sola dopo un'applicazione e l'utente sta guardando un'altra pagina.
    /// </param>
    private async Task EseguiAnalisiAsync(bool mostraAvanzamento)
    {
        await EseguiAsync("Analisi non riuscita", async () =>
        {
            if (mostraAvanzamento) MostraOnde(true);
            try
            {
                var avanzamento = new Progress<string>(m => { txtAvanzamento.Text = m; txtStato.Text = m; });
                _referti = await _motore.AnalizzaAsync(null, avanzamento);
                MostraEsito();
            }
            finally
            {
                MostraOnde(false);
            }
        });
        if (_referti.Count > 0) await CaricaConnessioneAsync();
    }

    /// <summary>L'impulso che si allarga e svanisce, presente solo mentre si misura.</summary>
    private void MostraOnde(bool accese)
    {
        foreach (var onda in pnlOnde.Children.Where(c => c.Classes.Contains("onda")).ToList()) pnlOnde.Children.Remove(onda);
        if (accese) pnlOnde.Children.Insert(0, new Ellipse { Classes = { "onda" } });

        pnlAvanzamento.IsVisible = accese;
        pnlAvvio.IsVisible = !accese && _referti.Count == 0;
        pnlEsito.IsVisible = !accese && _referti.Count > 0;
    }

    private void MostraEsito()
    {
        var ctx = _motore.Contesto!;
        txtScheda.Text = $"{ctx.Scheda.Nome}\n{ctx.Scheda.VelocitaLeggibile}";
        badgeVpn.IsVisible = ctx.Tunnel is not null;
        txtVpn.Text = $"VPN attiva · {ctx.Tunnel?.Nome}";

        // ---- riepilogo ----
        int daFare = _referti.Count(r => r is { Correggibile: true, Facoltativa: false });
        int daVedere = _referti.Count(r => !r.Correggibile && r.Esito is Esito.DaMigliorare or Esito.Problema && r.SoloSegnalazione);
        int facoltative = _referti.Count(r => r.Facoltativa);
        int totale = daFare + daVedere;

        txtPunteggio.Text = totale == 0 ? "✓" : totale.ToString();
        txtEsitoTitolo.Text = totale switch
        {
            // Senza la misura più importante non si può promettere che vada tutto bene.
            0 when ctx.Mtu is not { Riuscita: true } => "Finora tutto a posto",
            0 => "È già tutto a posto",
            1 => "C'è una cosa da sistemare",
            _ => $"Ci sono {totale} cose da sistemare",
        };
        txtEsitoRiga.Text = (daFare, daVedere) switch
        {
            (0, 0) => "Nessuna impostazione da correggere."
                      + (facoltative > 0 ? " In Correzioni trovi una scelta facoltativa, se ti interessa." : ""),
            (0, _) => "NetSonar non può correggerle da solo: sotto trovi cosa controllare.",
            (_, 0) => "Vai in Correzioni per vedere cosa propongo e scegliere.",
            _ => $"{daFare} si correggono da Correzioni; per le altre sotto trovi cosa controllare.",
        };
        if (ctx.MisuraBloccata && ctx.Tunnel is not null)
            txtEsitoRiga.Text += " Con la VPN attiva però l'MTU della linea non si può misurare: scollegala e rianalizza per un controllo completo.";

        // ---- elenchi ----
        _vociReferto.Clear();
        foreach (var r in _referti.OrderBy(r => Ordine(r.Esito))) _vociReferto.Add(new VoceReferto(r));
        _vociCorrezione.Clear();
        foreach (var r in _referti.Where(r => r.Correggibile).OrderBy(r => r.Facoltativa)) _vociCorrezione.Add(new VoceCorrezione(r));

        txtCorrezioniVuote.IsVisible = daFare == 0;
        txtCorrezioniVuote.Text = _vociCorrezione.Count == 0
            ? "Non c'è niente da correggere: la connessione è già configurata bene."
            : "Non c'è niente da correggere. Quella qui sotto è una scelta possibile, non un difetto: spuntala solo se ti serve.";
        txtStato.Text = daFare == 0 ? "Analisi completata: nessuna correzione necessaria." : $"Analisi completata: correzioni proposte {daFare}.";
    }

    private static int Ordine(Esito e) => e switch
    {
        Esito.Problema => 0, Esito.DaMigliorare => 1, Esito.Errore => 2, Esito.Informativo => 3, Esito.Ottimale => 4, _ => 5,
    };

    // ══════════════════════════════════════════════════════════
    //  Applicazione delle correzioni
    // ══════════════════════════════════════════════════════════

    private async Task ApplicaCorrezioniAsync()
    {
        var scelte = _vociCorrezione.Where(v => v.Scelto).ToList();
        if (scelte.Count == 0)
        {
            await Dialogo.AvvisaAsync(this, "Niente da applicare", "Non hai selezionato nessuna correzione.");
            return;
        }

        if (!await Dialogo.ChiediAsync(this, "Applico le correzioni?",
                string.Join("\n", scelte.Select(s => $"· {s.Nome}: {s.Da} → {s.A}"))
                + "\n\nPrima salvo un punto di ripristino con i valori attuali: si torna indietro in qualsiasi momento "
                + "dalla pagina Ripristino.\n\nLa connessione potrebbe cadere per qualche secondo.", "Applica"))
            return;

        bool fatto = false;
        await EseguiAsync("Applicazione non riuscita", async () =>
        {
            var referti = scelte.Select(s => s.Referto).ToList();
            var (esiti, percorso) = await _motore.ApplicaAsync(referti, _stato);
            fatto = true;

            bool riavvio = referti.Any(r => r.RichiedeRiavvioPc && esiti.Any(e => e.RilevatoreId == r.Id && e.Riuscita));
            await RiepilogaAsync("Correzioni", esiti, id => referti.First(r => r.Id == id).Nome,
                $"\n\nPunto di ripristino:\n{percorso}"
                + (riavvio ? "\n\nAlcune modifiche diventano attive dopo un riavvio del PC." : ""));
        });
        // Rianalizzo per mostrare com'è adesso, non come dovrebbe essere.
        if (fatto) await EseguiAnalisiAsync(mostraAvanzamento: false);
    }

    private async Task RiepilogaAsync(string titolo, List<EsitoOperazione> esiti, Func<string, string> nome, string coda = "")
    {
        int ok = esiti.Count(e => e.Riuscita);
        txtStato.Text = $"{titolo}: {ok} riuscite su {esiti.Count}.";
        await Dialogo.AvvisaAsync(this, ok == esiti.Count ? "Fatto" : ok == 0 ? "Non riuscito" : "Riuscito in parte",
            string.Join("\n", esiti.Select(e => e.Riuscita
                ? $"✓ {nome(e.RilevatoreId)}"
                : $"✗ {nome(e.RilevatoreId)}: {e.Errore}")) + coda);
    }

    // ══════════════════════════════════════════════════════════
    //  Connessione: lettura
    // ══════════════════════════════════════════════════════════

    private async Task CaricaConnessioneAsync()
    {
        txtConnessioneStato.IsVisible = true;
        txtConnessioneStato.Text = "Leggo la configurazione…";
        try
        {
            var scheda = await Scheda.PrincipaleAsync();
            if (scheda is null)
            {
                listaGruppi.ItemsSource = null;
                pnlEditorRete.IsVisible = false;
                _schedaRete = null;
                txtConnessioneStato.Text = "Nessuna scheda di rete attiva con un indirizzo IP. Controlla il cavo o il Wi-Fi.";
                return;
            }

            listaGruppi.ItemsSource = await InfoConnessione.RaccogliAsync(scheda);
            _ipAttuale = scheda.HaProfilo ? await ConfigurazioneRete.LeggiAttualeAsync(scheda) : null;
            _schedaRete = scheda;

            txtScheda.Text = $"{scheda.Nome}\n{scheda.VelocitaLeggibile}";
            txtSchedaRete.Text = $"Profilo «{scheda.ProfiloNome}» su {scheda.Nome}";
            pnlEditorRete.IsVisible = _ipAttuale is not null;
            txtConnessioneStato.IsVisible = _ipAttuale is null;
            txtConnessioneStato.Text = "Questa scheda non è gestita da NetworkManager: qui si può solo leggere com'è configurata.";
            if (_ipAttuale is not null) MostraRichiesta(_ipAttuale);
        }
        catch (Exception ex)
        {
            txtConnessioneStato.Text = "Non sono riuscito a leggere la configurazione: " + ex.Message;
        }
    }

    // ══════════════════════════════════════════════════════════
    //  Connessione: cambio di IP e DNS
    // ══════════════════════════════════════════════════════════

    private void CostruisciChipDns()
    {
        foreach (var p in ProfiloDns.Disponibili) _chipDns.Add(new RadioButton { Content = p.Nome, Tag = p });
        _chipDns.Add(new RadioButton { Content = "Personalizzati" });
        foreach (var c in _chipDns)
        {
            c.GroupName = "dns";
            c.Classes.Add("chip");
            c.IsCheckedChanged += (s, _) => { if (((RadioButton)s!).IsChecked == true) MostraProfiloDns(((RadioButton)s).Tag as ProfiloDns); };
            pnlProfiliDns.Children.Add(c);
        }
    }

    /// <summary>Riporta nei campi una configurazione.</summary>
    private void MostraRichiesta(ConfigurazioneRete.Richiesta r)
    {
        txtIp.Text = r.Indirizzo;
        txtMaschera.Text = r.Maschera;
        txtGateway.Text = r.Gateway;
        (r.IpAutomatico ? rbIpAuto : rbIpFisso).IsChecked = true;
        AggiornaModoIp();

        var profilo = r.DnsAutomatico ? ProfiloDns.Automatico : ProfiloDns.Riconosci(r.DnsPrimario, r.DnsSecondario);
        _chipDns.First(c => Equals(c.Tag, profilo)).IsChecked = true; // nessun profilo → «Personalizzati»
        MostraProfiloDns(profilo);
        txtDns1.Text = r.DnsPrimario;
        txtDns2.Text = r.DnsSecondario;
        chkDnsCifrato.IsChecked = r.DnsCifrato;
        txtProblemiRete.IsVisible = false;
    }

    private void AggiornaModoIp()
    {
        bool fisso = rbIpFisso.IsChecked == true;
        grigliaIp.IsEnabled = fisso;
        grigliaIp.Opacity = fisso ? 1 : 0.5;
        txtNotaIp.Text = fisso
            ? "Scegli un indirizzo libero della tua rete, fuori dall'intervallo che il router assegna da solo, "
              + "altrimenti un altro dispositivo potrebbe ricevere lo stesso indirizzo."
            : "Il router assegna indirizzo, maschera e gateway. È la scelta giusta quasi sempre.";
    }

    private void MostraProfiloDns(ProfiloDns? profilo)
    {
        grigliaDns.IsEnabled = profilo is null;
        grigliaDns.Opacity = profilo is null ? 1 : 0.5;
        txtDescrizioneDns.Text = profilo?.Descrizione
            ?? "Scrivi tu gli indirizzi dei server DNS. Il secondo è facoltativo, ma consigliato: "
             + "se il primo non risponde, il PC usa l'altro.";

        if (profilo == ProfiloDns.Automatico)
        {
            // Mostra quelli che il router sta dando adesso, se si conoscono.
            txtDns1.Text = _ipAttuale is { DnsAutomatico: true } ? _ipAttuale.DnsPrimario : "";
            txtDns2.Text = _ipAttuale is { DnsAutomatico: true } ? _ipAttuale.DnsSecondario : "";
        }
        else if (profilo is not null)
        {
            txtDns1.Text = profilo.Primario;
            txtDns2.Text = profilo.Secondario;
        }

        bool puoCifrare = profilo?.NomeTls.Length > 0;
        chkDnsCifrato.IsEnabled = puoCifrare;
        if (!puoCifrare) chkDnsCifrato.IsChecked = false;
        txtNotaCifrato.Text = puoCifrare
            ? "L'operatore non può vedere né modificare i nomi dei siti che chiedi. Se una rete blocca la porta 853, i siti non si aprono: in quel caso spegnila."
            : "Disponibile con Cloudflare, Google, Quad9 e AdGuard.";
    }

    private ConfigurazioneRete.Richiesta LeggiRichiesta()
    {
        var profilo = _chipDns.First(c => c.IsChecked == true).Tag as ProfiloDns;
        bool automatici = profilo == ProfiloDns.Automatico;
        string dns1 = txtDns1.Text?.Trim() ?? "", dns2 = txtDns2.Text?.Trim() ?? "";
        // Per server personalizzati il nome del certificato non si conosce: la cifratura
        // resta solo se sono gli stessi che il profilo usa già cifrati.
        bool cifrato = profilo is not null
            ? chkDnsCifrato.IsChecked == true
            : _ipAttuale is { DnsCifrato: true } a && a.DnsPrimario == dns1 && a.DnsSecondario == dns2;
        return new ConfigurazioneRete.Richiesta
        {
            IpAutomatico = rbIpFisso.IsChecked != true,
            Indirizzo = txtIp.Text?.Trim() ?? "",
            Maschera = txtMaschera.Text?.Trim() ?? "",
            Gateway = txtGateway.Text?.Trim() ?? "",
            DnsAutomatico = automatici,
            DnsPrimario = automatici ? "" : dns1,
            DnsSecondario = automatici ? "" : dns2,
            DnsCifrato = !automatici && cifrato,
        };
    }

    private async Task ApplicaReteAsync()
    {
        if (_occupato || _schedaRete is not { } scheda || _ipAttuale is not { } attuale) return;

        var nuova = LeggiRichiesta();
        var problemi = ConfigurazioneRete.VerificaCompleta(nuova);
        txtProblemiRete.IsVisible = problemi.Count > 0;
        txtProblemiRete.Text = string.Join("\n", problemi.Select(p => "· " + p));
        if (problemi.Count > 0) return;

        if (ConfigurazioneRete.Equivalenti(nuova, attuale))
        {
            await Dialogo.AvvisaAsync(this, "Niente da applicare", "La scheda è già configurata così.");
            return;
        }

        if (!await Dialogo.ChiediAsync(this, "Cambio la configurazione di rete?",
                $"Adesso:\n{ConfigurazioneRete.Descrivi(attuale)}\n\nDopo:\n{ConfigurazioneRete.Descrivi(nuova)}\n\n"
                + "Salvo prima la configurazione attuale. Poi controllo che Internet risponda e, se non risponde, "
                + "ti propongo di tornare indietro.", "Cambia"))
            return;

        await EseguiAsync("Cambio non riuscito", async () =>
        {
            var (esito, percorso) = await Motore.ApplicaConfigurazioneIpAsync(scheda, nuova, _stato);

            bool funziona = false;
            if (esito.Riuscita)
            {
                txtStato.Text = "Controllo che Internet risponda…";
                funziona = await ConfigurazioneRete.VerificaCollegamentoAsync(scheda, TimeSpan.FromSeconds(30));
            }

            if (funziona)
            {
                bool vpn = (await Vpn.TunnelAttiviAsync()).Any(t => t.StradaPrincipale);
                txtStato.Text = "Nuova configurazione applicata: Internet risponde.";
                await Dialogo.AvvisaAsync(this, "Configurazione applicata",
                    ConfigurazioneRete.Descrivi(nuova)
                    + (vpn
                        ? "\n\nInternet risponde, ma attraverso la VPN: i nuovi DNS entreranno in uso, e si potranno "
                          + "verificare davvero, quando la scolleghi."
                        : "\n\nInternet risponde con la nuova configurazione.")
                    + "\n\nQuella di prima è nella pagina Ripristino.");
                return;
            }

            string motivo = esito.Riuscita
                ? "La configurazione è stata applicata, ma Internet non risponde."
                : "La configurazione non è stata applicata:\n" + (esito.Errore ?? "errore sconosciuto");
            if (await Dialogo.ChiediAsync(this, "Qualcosa non va",
                    $"{motivo}\n\nRimetto la configurazione di prima?\n{ConfigurazioneRete.Descrivi(attuale)}", "Rimetti com'era", "Lascia così"))
            {
                var esiti = await Motore.RipristinaAsync(await Motore.LeggiPuntoAsync(percorso), null, _stato);
                await RiepilogaAsync("Ripristino", esiti, _ => "Indirizzo IP e DNS");
            }
        });

        CaricaRipristini();
        await CaricaConnessioneAsync();
    }

    // ══════════════════════════════════════════════════════════
    //  Ripristino
    // ══════════════════════════════════════════════════════════

    private void CaricaRipristini()
    {
        _puntiRipristino.Clear();
        foreach (var (percorso, punto) in Motore.ElencaPuntiRipristino(Motore.CartellaDati))
            _puntiRipristino.Add(new PuntoVista(percorso, punto));
        txtRipristiniVuoti.IsVisible = _puntiRipristino.Count == 0;
    }

    private async void Ripristina_Click(object? sender, RoutedEventArgs e)
    {
        if (_occupato || (sender as Control)?.DataContext is not PuntoVista pv) return;

        var scelte = pv.Voci.Where(v => v.Scelto).ToList();
        if (scelte.Count == 0)
        {
            await Dialogo.AvvisaAsync(this, "Niente da fare", "Non hai scelto nessuna voce da ripristinare.");
            return;
        }

        if (!await Dialogo.ChiediAsync(this, "Rimetto i valori di prima?",
                string.Join("\n", scelte.Select(s => $"· {s.Nome}: {s.Originale}"))
                + "\n\nLa connessione potrebbe cadere per qualche secondo.", "Ripristina"))
            return;

        bool fatto = false;
        await EseguiAsync("Ripristino non riuscito", async () =>
        {
            var esiti = await Motore.RipristinaAsync(pv.Punto, scelte.Select(s => s.Id), _stato);
            fatto = true;
            await RiepilogaAsync("Ripristino", esiti, id => pv.Voci.FirstOrDefault(v => v.Id == id)?.Nome ?? "Connessione");
        });

        if (!fatto) return;
        if (_referti.Count > 0) await EseguiAnalisiAsync(mostraAvanzamento: false);
        else await CaricaConnessioneAsync();
    }

    private async void EliminaRipristino_Click(object? sender, RoutedEventArgs e)
    {
        if (_occupato || (sender as Control)?.DataContext is not PuntoVista pv) return;
        if (!await Dialogo.ChiediAsync(this, "Elimino il punto di ripristino?",
                $"{pv.Titolo}\n\nIl file verrà cancellato e non potrai più usarlo per tornare a quei valori. "
                + "Le impostazioni di rete attuali non cambiano.", "Elimina"))
            return;

        await EseguiAsync("Eliminazione non riuscita", () =>
        {
            File.Delete(pv.Percorso);
            txtStato.Text = "Punto di ripristino eliminato.";
            return Task.CompletedTask;
        });
        CaricaRipristini();
    }

    // ══════════════════════════════════════════════════════════
    //  Qualità e interferenze
    // ══════════════════════════════════════════════════════════

    private Task ProvaQualitaAsync() => EseguiAsync("Prova non riuscita", async () =>
    {
        listaVoti.ItemsSource = null;
        txtQualitaAvviso.IsVisible = false;
        txtQualitaStato.IsVisible = true;
        try
        {
            var tunnel = (await Vpn.TunnelAttiviAsync()).FirstOrDefault(t => t.StradaPrincipale);
            var r = await AnalisiQualita.EseguiAsync(true, new Progress<string>(m => { txtQualitaStato.Text = m; txtStato.Text = m; }));

            string avviso = string.Join("\n", new[]
            {
                tunnel is null ? null : $"La prova è passata dalla VPN ({tunnel.Nome}): i voti riguardano la linea e la VPN insieme.",
                r.Avvertenza,
            }.Where(a => a is not null));
            txtQualitaAvviso.Text = avviso;
            txtQualitaAvviso.IsVisible = avviso.Length > 0;

            if (r.Riposo is not null)
                listaVoti.ItemsSource = new[]
                {
                    new VoceVoto("Voto complessivo", r.VotoComplessivo),
                    new VoceVoto("Tenuta sotto carico", r.VotoBufferbloat,
                        $"la latenza passa da {r.Riposo.Media:0.0} a {r.SottoCarico?.Media ?? 0:0.0} ms con {r.MbitAlSecondo:0} Mbit/s di traffico"),
                    new VoceVoto("Regolarità (jitter)", r.VotoJitter,
                        $"variazione media fra un pacchetto e il successivo: {r.Riposo.Jitter:0.00} ms"),
                    new VoceVoto("Perdita di pacchetti", r.VotoPerdita,
                        $"{r.Riposo.Inviati - r.Riposo.Ricevuti} persi su {r.Riposo.Inviati} inviati"),
                };
            txtStato.Text = "Prova di qualità completata.";
        }
        finally { txtQualitaStato.IsVisible = false; }
    });

    private Task CercaInterferenzeAsync() => EseguiAsync("Ricerca non riuscita", async () =>
    {
        listaInterferenze.ItemsSource = null;
        txtInterferenzeStato.IsVisible = true;
        txtInterferenzeStato.Text = "";
        var trovate = await AnalisiInterferenze.EseguiAsync(
            new Progress<string>(m => { txtInterferenzeStato.Text = m; txtStato.Text = m; }));

        listaInterferenze.ItemsSource = trovate.OrderByDescending(i => i.Gravita).Select(i => new VoceInterferenza(i)).ToList();
        // Dopo l'ultimo avviso di avanzamento, che arriva in coda, resta il risultato.
        await Task.Yield();
        txtInterferenzeStato.IsVisible = trovate.Count == 0;
        txtInterferenzeStato.Text = "Nessuna interferenza: non ci sono VPN attive, firewall in conflitto o proxy, "
                                  + "e il traffico cifrato non viene ispezionato.";
        txtStato.Text = trovate.Count == 0 ? "Nessuna interferenza trovata." : $"Interferenze trovate: {trovate.Count}.";
    });

    // ══════════════════════════════════════════════════════════
    //  Guida
    // ══════════════════════════════════════════════════════════

    private void CostruisciGuida()
    {
        void Capitolo(string titolo, string testo)
        {
            pnlGuida.Children.Add(new TextBlock { Text = titolo, Classes = { "nome" }, Margin = new Thickness(0, 0, 0, 8) });
            pnlGuida.Children.Add(new TextBlock { Text = testo, Classes = { "sotto" }, Margin = new Thickness(0, 0, 0, 26) });
        }

        Capitolo("Perché si chiama NetSonar", Identita.SpiegazioneNome);

        Capitolo("L'analisi non cambia niente",
            "Premere «Analizza» è sempre sicuro: il programma legge e misura soltanto, senza chiedere password. "
            + "Le modifiche avvengono solo quando scegli cosa applicare e confermi.");

        Capitolo("Dove finiscono le correzioni",
            "Quelle della scheda (MTU, risparmio energetico, IP, DNS) vengono salvate nel profilo di NetworkManager, lo "
            + "stesso che vedi nelle impostazioni di sistema: restano dopo il riavvio. Quelle del kernel finiscono in un "
            + "solo file, " + ParametriKernel.FileConfigurazione + ", e sono le uniche a richiedere la password. Il file "
            + "sparisce quando le ripristini tutte. Le impostazioni di CachyOS non vengono toccate.");

        Capitolo("Si può sempre tornare indietro",
            "Prima di ogni modifica viene salvato un punto di ripristino con i valori originali in " + Motore.CartellaDati
            + ". Avviene prima di toccare qualsiasi cosa: anche se il programma venisse chiuso a metà, i valori di partenza "
            + "sono al sicuro.");

        Capitolo("L'MTU, il problema più frequente",
            "È la dimensione massima dei pacchetti. Se la scheda è impostata più alta di quanto la linea accetta davvero, i "
            + "pacchetti pieni possono essere buttati via senza errori. Il traffico normale si adatta da solo e sembra tutto a posto, "
            + "ma i giochi e la voce usano UDP, che non ha questa difesa.\n\n"
            + "NetSonar lo misura mandando pacchetti di dimensione crescente finché trova il limite reale, e poi imposta "
            + "esattamente quello. Il kernel non lascia uscire pacchetti più grandi dell'MTU della scheda: se l'hai già "
            + "abbassato, la misura non può andare oltre.");

        Capitolo("Se usi una VPN",
            "Con la VPN accesa il traffico passa da un tunnel che ha un MTU suo, più basso. NetSonar fa uscire le sonde dalla "
            + "scheda fisica per non confondere le due cose; se il kill switch le blocca, lo dice invece di inventare un "
            + "valore. Per controllare la linea scollega la VPN e rifai l'analisi.");

        Capitolo("Cosa manca rispetto a Windows",
            "Il limitatore di rete, l'algoritmo di Nagle da registro e la condivisione degli aggiornamenti sono problemi di "
            + "Windows: qui non esistono. Al loro posto ci sono controlli che hanno senso su Linux, come la coda di uscita, "
            + "il risparmio energetico del Wi-Fi e il percorso delle richieste DNS.");

        Capitolo("Cosa non fa",
            "Non disattiva firewall né VPN: li segnala e basta. Non applica «trucchi» non misurabili. Le scelte che non "
            + "correggono un difetto sono segnate come facoltative e non vengono mai spuntate da sole.");

        Capitolo("Da terminale", "Le stesse funzioni sono disponibili con netsonar-cli. Per l'elenco: netsonar-cli aiuto");

        Capitolo("Disinstallazione",
            "Con pacman, come qualsiasi pacchetto. Le modifiche alla rete restano: se vuoi i valori originali, "
            + "usa prima la pagina Ripristino.");
    }
}
