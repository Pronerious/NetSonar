using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NetSonar.Core;
using NetSonar.Core.Diagnostica;

namespace NetSonar.App;

public partial class MainWindow : Window
{
    private static readonly CultureInfo Italiano = CultureInfo.GetCultureInfo("it-IT");

    private readonly Motore _motore = new();
    private List<Referto> _referti = new();

    private readonly ObservableCollection<VoceReferto> _vociReferto = new();
    private readonly ObservableCollection<VoceCorrezione> _vociCorrezione = new();
    private readonly ObservableCollection<Gruppo> _gruppiConnessione = new();
    private readonly ObservableCollection<PuntoVista> _puntiRipristino = new();

    /// <summary>Vero mentre un'operazione lunga è in corso: evita due modifiche di rete sovrapposte.</summary>
    private bool _occupato;

    /// <summary>La scheda mostrata in Connessione e la sua configurazione IP letta all'ultimo caricamento.</summary>
    private Scheda? _schedaRete;
    private ConfigurazioneRete.Richiesta? _ipAttuale;
    private bool _connessioneCaricata;
    private readonly List<RadioButton> _chipDns = new();

    public MainWindow()
    {
        InitializeComponent();

        listaReferti.ItemsSource = _vociReferto;
        listaCorrezioni.ItemsSource = _vociCorrezione;
        listaGruppi.ItemsSource = _gruppiConnessione;
        listaRipristini.ItemsSource = _puntiRipristino;

        // Nome, versione e autore da un posto solo: se cambia Identita cambia tutto,
        // finestra compresa. Scriverli a mano nel XAML significa dimenticarseli.
        Title = $"{Identita.Nome} — Assistente di connessione";
        runVersione.Text = $"{Identita.Nome} {Identita.Versione}";
        runAutore.Text = Identita.Autore;

        CostruisciChipDns();

        Loaded += async (_, _) =>
        {
            BarraTitoloScura();
            AggiornaBadgeAdmin();
            AvviaOnde(onda1, onda2);
            CostruisciGuida();
            await GestisciArgomentiAsync();
        };
    }

    /// <summary>
    /// Dopo il riavvio come amministratore il programma riparte dalla schermata da cui
    /// l'utente era partito, invece di costringerlo a ritrovarla.
    /// </summary>
    private async Task GestisciArgomentiAsync()
    {
        var argomenti = Environment.GetCommandLineArgs().Skip(1).ToList();
        string? vista = argomenti
            .FirstOrDefault(a => a.StartsWith("--vista=", StringComparison.OrdinalIgnoreCase))?
            .Substring("--vista=".Length).ToLowerInvariant();
        bool analizza = argomenti.Any(a => a.Equals("--analizza", StringComparison.OrdinalIgnoreCase));

        switch (vista)
        {
            case "connessione": navConnessione.IsChecked = true; break;
            case "ripristino": navRipristino.IsChecked = true; break;
            case "correzioni": navCorrezioni.IsChecked = true; break;
        }

        if (analizza) await EseguiAnalisiAsync(mostraAvanzamento: vista is null);
    }

    // ══════════════════════════════════════════════════════════
    //  Aspetto
    // ══════════════════════════════════════════════════════════

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int valore, int dim);

    /// <summary>Chiede a Windows la barra del titolo scura, per non avere una striscia bianca in cima.</summary>
    private void BarraTitoloScura()
    {
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            int acceso = 1;
            // 20 su Windows 11 e sulle build recenti di Windows 10, 19 su quelle precedenti.
            if (DwmSetWindowAttribute(hwnd, 20, ref acceso, sizeof(int)) != 0)
                DwmSetWindowAttribute(hwnd, 19, ref acceso, sizeof(int));
        }
        catch { }
    }

    /// <summary>Impulsi sonar concentrici: due onde sfasate che si allargano e svaniscono.</summary>
    private static void AvviaOnde(System.Windows.Shapes.Ellipse a, System.Windows.Shapes.Ellipse b)
    {
        void Anima(System.Windows.Shapes.Ellipse e, double ritardo)
        {
            e.RenderTransformOrigin = new Point(0.5, 0.5);
            var scala = new ScaleTransform(0.3, 0.3);
            e.RenderTransform = scala;

            var durata = TimeSpan.FromSeconds(2.6);
            var ripeti = new RepeatBehavior(TimeSpan.FromSeconds(2.6));

            var cresci = new DoubleAnimation(0.3, 1.0, durata)
            {
                BeginTime = TimeSpan.FromSeconds(ritardo),
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            var svanisci = new DoubleAnimation(0.55, 0.0, durata)
            {
                BeginTime = TimeSpan.FromSeconds(ritardo),
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            scala.BeginAnimation(ScaleTransform.ScaleXProperty, cresci);
            scala.BeginAnimation(ScaleTransform.ScaleYProperty, cresci);
            e.BeginAnimation(OpacityProperty, svanisci);
        }

        Anima(a, 0);
        Anima(b, 1.3);
    }

    private void AggiornaBadgeAdmin()
    {
        bool admin = Sistema.SiamoAmministratori;
        txtAdmin.Text = admin ? "amministratore" : "modalità lettura";
        txtAdmin.Foreground = (Brush)FindResource(admin ? "bAccento" : "bTestoTenue");
    }

    // ══════════════════════════════════════════════════════════
    //  Navigazione
    // ══════════════════════════════════════════════════════════

    private void Naviga(object sender, RoutedEventArgs e)
    {
        if (vistaAnalisi is null) return; // durante l'inizializzazione

        void Mostra(UIElement v, string titolo, string sotto)
        {
            vistaAnalisi.Visibility = Visibility.Collapsed;
            vistaConnessione.Visibility = Visibility.Collapsed;
            vistaCorrezioni.Visibility = Visibility.Collapsed;
            vistaRipristino.Visibility = Visibility.Collapsed;
            vistaQualita.Visibility = Visibility.Collapsed;
            vistaInterferenze.Visibility = Visibility.Collapsed;
            vistaGuida.Visibility = Visibility.Collapsed;
            v.Visibility = Visibility.Visible;
            txtTitolo.Text = titolo;
            txtSottotitolo.Text = sotto;
        }

        if (sender == navAnalisi)
            Mostra(vistaAnalisi, "Analisi", "Misura la connessione di questo PC e dice cosa si può migliorare.");
        else if (sender == navConnessione)
        {
            Mostra(vistaConnessione, "Connessione", "Tutto quello che c'è da sapere sulla tua rete, e come cambiare IP e DNS.");
            // La pagina si carica da sola: non serve aver fatto l'analisi per vedere com'è configurata la rete.
            if (!_connessioneCaricata) _ = CaricaConnessioneAsync();
        }
        else if (sender == navCorrezioni)
            Mostra(vistaCorrezioni, "Correzioni", "Scegli cosa applicare. Ogni modifica è annullabile.");
        else if (sender == navRipristino)
        {
            Mostra(vistaRipristino, "Ripristino", "Rimetti com'erano le impostazioni cambiate da NetSonar.");
            CaricaRipristini();
        }
        else if (sender == navQualita)
            Mostra(vistaQualita, "Qualità", "Quanto è regolare la connessione, e come si comporta quando è sotto sforzo.");
        else if (sender == navInterferenze)
            Mostra(vistaInterferenze, "Interferenze", "Cosa si mette fra il tuo PC e Internet.");
        else if (sender == navGuida)
            Mostra(vistaGuida, "Guida", "Cosa fa questo programma e perché ogni correzione serve.");

        AggiornaPulsantiBasso();
    }

    private void AggiornaPulsantiBasso()
    {
        bool analizzato = _referti.Count > 0;
        btnRianalizza.Visibility = analizzato && vistaAnalisi.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        btnApplica.Visibility = vistaCorrezioni.Visibility == Visibility.Visible && _vociCorrezione.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;

        btnRianalizza.IsEnabled = !_occupato;
        btnApplica.IsEnabled = !_occupato;
        btnApplicaRete.IsEnabled = !_occupato;
        btnAnnullaRete.IsEnabled = !_occupato;
        btnAnalizza.IsEnabled = !_occupato;
    }

    private void Occupato(bool valore)
    {
        _occupato = valore;
        Cursor = valore ? System.Windows.Input.Cursors.AppStarting : null;
        AggiornaPulsantiBasso();
    }

    // ══════════════════════════════════════════════════════════
    //  Analisi
    // ══════════════════════════════════════════════════════════

    private async void Analizza_Click(object sender, RoutedEventArgs e) => await EseguiAnalisiAsync(mostraAvanzamento: true);

    /// <param name="mostraAvanzamento">
    /// Vero per le onde a tutto schermo nella pagina Analisi; falso quando l'analisi
    /// riparte da sola dopo un'applicazione e l'utente sta guardando un'altra pagina.
    /// </param>
    private async Task EseguiAnalisiAsync(bool mostraAvanzamento)
    {
        if (_occupato) return;
        Occupato(true);

        if (mostraAvanzamento)
        {
            pnlAvvio.Visibility = Visibility.Collapsed;
            pnlEsito.Visibility = Visibility.Collapsed;
            pnlAvanzamento.Visibility = Visibility.Visible;
            AvviaOnde(ondaA, ondaB);
        }

        var avanzamento = new Progress<string>(m =>
        {
            txtAvanzamento.Text = m;
            txtStato.Text = m;
        });

        try
        {
            _referti = await _motore.AnalizzaAsync(null, avanzamento);
            MostraEsito();
        }
        catch (Exception ex)
        {
            pnlAvanzamento.Visibility = Visibility.Collapsed;
            if (_referti.Count == 0) pnlAvvio.Visibility = Visibility.Visible;
            else pnlEsito.Visibility = Visibility.Visible;
            txtStato.Text = "Analisi non riuscita.";
            MessageBox.Show(this, ex.Message, "Analisi non riuscita",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            Occupato(false);
        }

        // Anche il pannello Connessione mostra valori che l'analisi potrebbe aver visto cambiati.
        if (_referti.Count > 0) await CaricaConnessioneAsync();
    }

    private void MostraEsito()
    {
        pnlAvanzamento.Visibility = Visibility.Collapsed;
        pnlAvvio.Visibility = Visibility.Collapsed;
        pnlEsito.Visibility = Visibility.Visible;

        var ctx = _motore.Contesto!;
        txtScheda.Text = ctx.Scheda.Nome + "\n" + ctx.Scheda.VelocitaLeggibile;

        // ---- riepilogo ----
        int daFare = _referti.Count(r => r.Correggibile);
        int aPosto = _referti.Count(r => r.Esito == Esito.Ottimale);

        txtPunteggio.Text = daFare == 0 ? "✓" : daFare.ToString();
        txtEsitoTitolo.Text = daFare == 0
            ? "È già tutto a posto"
            : daFare == 1 ? "C'è una cosa da sistemare" : $"Ci sono {daFare} cose da sistemare";
        txtEsitoRiga.Text = daFare == 0
            ? $"Ho controllato {_referti.Count} impostazioni e sono tutte corrette. Non c'è niente da fare."
            : $"Su {_referti.Count} controlli, {aPosto} sono già a posto. Vai in Correzioni per vedere cosa propongo e scegliere.";

        // ---- elenco ----
        _vociReferto.Clear();
        foreach (var r in _referti.OrderBy(r => Ordine(r.Esito)).ThenBy(r => r.Categoria))
            _vociReferto.Add(VoceReferto.Da(r, this));

        // ---- correzioni ----
        _vociCorrezione.Clear();
        foreach (var r in _referti.Where(r => r.Correggibile))
            _vociCorrezione.Add(VoceCorrezione.Crea(r, this));
        txtCorrezioniVuote.Visibility = _vociCorrezione.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_vociCorrezione.Count == 0)
            txtCorrezioniVuote.Text = "Non c'è niente da correggere: la connessione è già configurata bene.";

        txtStato.Text = daFare == 0
            ? "Analisi completata: nessuna correzione necessaria."
            : $"Analisi completata: {daFare} correzioni proposte.";

        AggiornaPulsantiBasso();
    }

    private static int Ordine(Esito e) => e switch
    {
        Esito.Problema => 0, Esito.DaMigliorare => 1, Esito.Errore => 2,
        Esito.Informativo => 3, Esito.Ottimale => 4, _ => 5
    };

    // ══════════════════════════════════════════════════════════
    //  Applicazione delle correzioni
    // ══════════════════════════════════════════════════════════

    private async void Applica_Click(object sender, RoutedEventArgs e)
    {
        if (_occupato) return;

        var scelte = _vociCorrezione.Where(v => v.Scelto).ToList();
        if (scelte.Count == 0)
        {
            MessageBox.Show(this, "Non hai selezionato nessuna correzione.", "Niente da applicare",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!Sistema.SiamoAmministratori)
        {
            ChiediElevazione("Per modificare le impostazioni di rete servono i privilegi di amministratore.\n\n"
                + "Vuoi riavviare NetSonar come amministratore? L'analisi ripartirà da sola "
                + "e ti ritroverai nella pagina Correzioni.",
                "--vista=correzioni", "--analizza");
            return;
        }

        var conferma = MessageBox.Show(this,
            $"Sto per applicare {scelte.Count} correzioni:\n"
            + string.Join("\n", scelte.Select(s => $"· {s.Nome}: {s.Da} → {s.A}"))
            + "\n\nPrima di toccare qualsiasi cosa salvo un punto di ripristino con i valori attuali, "
            + "così si può tornare indietro in qualsiasi momento dalla pagina Ripristino.\n\n"
            + "La connessione potrebbe cadere per qualche secondo. Procedo?",
            "Conferma", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (conferma != MessageBoxResult.OK) return;

        Occupato(true);
        var avanzamento = new Progress<string>(m => txtStato.Text = m);
        bool applicato = false;

        try
        {
            var daApplicare = _referti.Where(r => scelte.Any(s => s.Id == r.Id)).ToList();
            var (esiti, percorso) = await _motore.ApplicaAsync(daApplicare, CartellaDati(), avanzamento);
            applicato = true;

            string NomeDi(string id) => daApplicare.FirstOrDefault(r => r.Id == id)?.Nome ?? id;
            int ok = esiti.Count(x => x.Riuscita);
            int ko = esiti.Count - ok;
            bool riavvioPc = daApplicare.Any(r => r.RichiedeRiavvioPc
                                                  && esiti.Any(x => x.RilevatoreId == r.Id && x.Riuscita));

            MessageBox.Show(this,
                $"Applicate {ok} correzioni su {esiti.Count}."
                + (ok > 0 ? "\n\n" + string.Join("\n", esiti.Where(x => x.Riuscita)
                    .Select(x => $"✓ {NomeDi(x.RilevatoreId)}")) : "")
                + (ko > 0 ? "\n\nNon riuscite:\n" + string.Join("\n", esiti.Where(x => !x.Riuscita)
                    .Select(x => $"✗ {NomeDi(x.RilevatoreId)}: {x.Errore}")) : "")
                + "\n\nPunto di ripristino salvato in:\n" + percorso
                + (riavvioPc
                    ? "\n\nAlcune modifiche diventano attive solo dopo un riavvio del PC "
                      + "(usa Riavvia, non Arresta il sistema)."
                    : "")
                + "\n\nOra rifaccio l'analisi per controllare il risultato.",
                "Fatto", MessageBoxButton.OK, ko > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Applicazione non riuscita",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Occupato(false);
        }

        if (applicato)
        {
            CaricaRipristini();
            await EseguiAnalisiAsync(mostraAvanzamento: false);
        }
    }

    // ══════════════════════════════════════════════════════════
    //  Privilegi
    // ══════════════════════════════════════════════════════════

    /// <summary>Chiede se riavviare come amministratore, e in caso riparte con questi argomenti.</summary>
    private void ChiediElevazione(string messaggio, params string[] argomenti)
    {
        var scelta = MessageBox.Show(this, messaggio, "Servono i privilegi di amministratore",
            MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (scelta == MessageBoxResult.Yes) RiavviaComeAmministratore(argomenti);
    }

    private void RiavviaComeAmministratore(params string[] argomenti)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return;
            Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = string.Join(" ", argomenti),
            });
            Application.Current.Shutdown();
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // L'utente ha risposto No alla richiesta di Windows: non è un errore, si resta come prima.
            txtStato.Text = "Riavvio come amministratore annullato.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Non sono riuscito a riavviare con i privilegi richiesti.\n" + ex.Message,
                "Riavvio non riuscito", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    internal static string CartellaDati()
    {
        var p = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NetSonar");
        Directory.CreateDirectory(p);
        return p;
    }

    // ══════════════════════════════════════════════════════════
    //  Connessione: lettura
    // ══════════════════════════════════════════════════════════

    private async Task CaricaConnessioneAsync()
    {
        txtConnessioneStato.Text = "Leggo la configurazione…";
        txtConnessioneStato.Visibility = Visibility.Visible;

        try
        {
            var (scheda, gruppi, attuale) = await Task.Run(() =>
            {
                var s = Scheda.Principale();
                if (s is null) return (null, new List<Gruppo>(), null);
                return ((Scheda?)s, InfoConnessione.Raccogli(s), (ConfigurazioneRete.Richiesta?)ConfigurazioneRete.LeggiAttuale(s));
            });

            _gruppiConnessione.Clear();
            if (scheda is null || attuale is null)
            {
                txtConnessioneStato.Text = "Nessuna scheda di rete attiva con un indirizzo IP. Controlla il cavo o il Wi-Fi.";
                pnlEditorRete.Visibility = Visibility.Collapsed;
                return;
            }

            foreach (var g in gruppi) _gruppiConnessione.Add(g);
            _schedaRete = scheda;
            _ipAttuale = attuale;
            _connessioneCaricata = true;

            txtScheda.Text = scheda.Nome + "\n" + scheda.VelocitaLeggibile;
            txtSchedaRete.Text = $"Scheda: {scheda.Nome} — {scheda.Descrizione}";
            txtConnessioneStato.Visibility = Visibility.Collapsed;
            pnlEditorRete.Visibility = Visibility.Visible;
            MostraRichiesta(attuale);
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
        foreach (var p in ProfiloDns.Disponibili)
            _chipDns.Add(new RadioButton { Content = p.Nome, Tag = p });
        _chipDns.Add(new RadioButton { Content = "Personalizzati", Tag = null });

        foreach (var c in _chipDns)
        {
            c.GroupName = "dns";
            c.Style = (Style)FindResource("chip");
            c.Checked += ProfiloDns_Changed;
            pnlProfiliDns.Children.Add(c);
        }
    }

    /// <summary>Riporta nei campi una configurazione: quella attuale, o quella appena letta dopo un cambio.</summary>
    private void MostraRichiesta(ConfigurazioneRete.Richiesta r)
    {
        txtIp.Text = r.Indirizzo;
        txtMaschera.Text = string.IsNullOrWhiteSpace(r.Maschera) ? "255.255.255.0" : r.Maschera;
        txtGateway.Text = r.Gateway;
        (r.IpAutomatico ? rbIpAuto : rbIpFisso).IsChecked = true;
        ModoIp_Changed(this, new RoutedEventArgs());

        txtDns1.Text = r.DnsPrimario;
        txtDns2.Text = r.DnsSecondario;

        RadioButton chip;
        if (r.DnsAutomatico)
            chip = _chipDns.First(c => Equals(c.Tag, ProfiloDns.Automatico));
        else
        {
            var profilo = ProfiloDns.Riconosci(r.DnsPrimario, r.DnsSecondario);
            chip = _chipDns.First(c => Equals(c.Tag, profilo)); // profilo null → «Personalizzati»
        }
        chip.IsChecked = true;
        ProfiloDns_Changed(chip, new RoutedEventArgs());

        txtProblemiRete.Visibility = Visibility.Collapsed;
    }

    private void ModoIp_Changed(object sender, RoutedEventArgs e)
    {
        if (grigliaIp is null) return;
        bool fisso = rbIpFisso.IsChecked == true;
        grigliaIp.IsEnabled = fisso;
        grigliaIp.Opacity = fisso ? 1 : 0.5;
        txtNotaIp.Text = fisso
            ? "Scegli un indirizzo libero della tua rete, fuori dall'intervallo che il router assegna da solo, "
              + "altrimenti un altro dispositivo potrebbe ricevere lo stesso indirizzo."
            : "Il router assegna indirizzo, maschera e gateway. È la scelta giusta quasi sempre. "
              + "Qui sotto vedi quelli assegnati adesso.";
    }

    private void ProfiloDns_Changed(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { IsChecked: true } chip || grigliaDns is null) return;

        if (chip.Tag is ProfiloDns profilo)
        {
            grigliaDns.IsEnabled = false;
            grigliaDns.Opacity = 0.5;
            txtDescrizioneDns.Text = profilo.Descrizione;
            if (profilo != ProfiloDns.Automatico)
            {
                txtDns1.Text = profilo.Primario;
                txtDns2.Text = profilo.Secondario;
            }
            else if (_ipAttuale is not null)
            {
                // Con i DNS automatici mostra quelli che il router sta dando adesso.
                txtDns1.Text = _ipAttuale.DnsAutomatico ? _ipAttuale.DnsPrimario : "";
                txtDns2.Text = _ipAttuale.DnsAutomatico ? _ipAttuale.DnsSecondario : "";
            }
        }
        else
        {
            grigliaDns.IsEnabled = true;
            grigliaDns.Opacity = 1;
            txtDescrizioneDns.Text = "Scrivi tu gli indirizzi dei server DNS. Il secondo è facoltativo, ma consigliato: "
                                   + "se il primo non risponde, il PC usa l'altro.";
        }
    }

    private ConfigurazioneRete.Richiesta LeggiRichiesta()
    {
        var chip = _chipDns.FirstOrDefault(c => c.IsChecked == true);
        var profilo = chip?.Tag as ProfiloDns;
        bool dnsAuto = profilo == ProfiloDns.Automatico;

        return new ConfigurazioneRete.Richiesta
        {
            IpAutomatico = rbIpFisso.IsChecked != true,
            Indirizzo = txtIp.Text.Trim(),
            Maschera = txtMaschera.Text.Trim(),
            Gateway = txtGateway.Text.Trim(),
            DnsAutomatico = dnsAuto,
            DnsPrimario = dnsAuto ? "" : (profilo?.Primario ?? txtDns1.Text.Trim()),
            DnsSecondario = dnsAuto ? "" : (profilo?.Secondario ?? txtDns2.Text.Trim()),
        };
    }

    private void AnnullaRete_Click(object sender, RoutedEventArgs e)
    {
        if (_ipAttuale is not null) MostraRichiesta(_ipAttuale);
    }

    private async void ApplicaRete_Click(object sender, RoutedEventArgs e)
    {
        if (_occupato || _schedaRete is null || _ipAttuale is null) return;

        var nuova = LeggiRichiesta();
        var problemi = ConfigurazioneRete.Verifica(nuova);
        if (problemi.Count > 0)
        {
            txtProblemiRete.Text = string.Join("\n", problemi.Select(p => "· " + p));
            txtProblemiRete.Visibility = Visibility.Visible;
            return;
        }
        txtProblemiRete.Visibility = Visibility.Collapsed;

        if (ConfigurazioneRete.Equivalenti(nuova, _ipAttuale))
        {
            MessageBox.Show(this, "La scheda è già configurata così: non c'è niente da cambiare.",
                "Niente da applicare", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!Sistema.SiamoAmministratori)
        {
            ChiediElevazione("Per cambiare indirizzo IP e DNS servono i privilegi di amministratore.\n\n"
                + "Vuoi riavviare NetSonar come amministratore? Ti ritroverai in questa pagina "
                + "(i valori scritti qui andranno reinseriti).",
                "--vista=connessione");
            return;
        }

        var conferma = MessageBox.Show(this,
            $"Scheda: {_schedaRete.Nome}\n\n"
            + $"Adesso:  {ConfigurazioneRete.Descrivi(_ipAttuale)}\n"
            + $"Dopo:    {ConfigurazioneRete.Descrivi(nuova)}\n\n"
            + "Salvo prima la configurazione attuale. La connessione cadrà per qualche secondo; "
            + "poi controllo che Internet risponda e, se non risponde, ti propongo di tornare indietro.\n\nProcedo?",
            "Conferma il cambio", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (conferma != MessageBoxResult.OK) return;

        Occupato(true);
        var avanzamento = new Progress<string>(m => txtStato.Text = m);
        var scheda = _schedaRete;

        try
        {
            txtStato.Text = "Salvo la configurazione attuale…";
            var (esito, percorso) = await Motore.ApplicaConfigurazioneIpAsync(scheda, nuova, CartellaDati(), avanzamento);

            if (string.IsNullOrEmpty(percorso))
            {
                // Rifiutata dai controlli: non è stato toccato niente.
                txtProblemiRete.Text = esito.Errore ?? "Configurazione non valida.";
                txtProblemiRete.Visibility = Visibility.Visible;
                return;
            }

            bool funziona = false;
            if (esito.Riuscita)
            {
                txtStato.Text = "Controllo che Internet risponda…";
                funziona = await ConfigurazioneRete.VerificaCollegamentoAsync(scheda, TimeSpan.FromSeconds(30));
            }

            if (esito.Riuscita && funziona)
            {
                txtStato.Text = "Nuova configurazione applicata: Internet risponde.";
                MessageBox.Show(this,
                    "Fatto. Internet risponde con la nuova configurazione.\n\n"
                    + ConfigurazioneRete.Descrivi(nuova)
                    + "\n\nSe vuoi tornare a quella di prima la trovi nella pagina Ripristino.",
                    "Configurazione applicata", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                string motivo = esito.Riuscita
                    ? "La configurazione è stata applicata, ma Internet non risponde."
                    : "La configurazione non è stata applicata del tutto:\n" + (esito.Errore ?? "errore sconosciuto");
                if (esito.Passi.Count > 0)
                    motivo += "\n\nPassaggi eseguiti:\n" + string.Join("\n", esito.Passi.Select(p => "· " + p));

                var torna = MessageBox.Show(this,
                    motivo + "\n\nRimetto la configurazione di prima?\n"
                    + ConfigurazioneRete.Descrivi(_ipAttuale),
                    "Qualcosa non va", MessageBoxButton.YesNo, MessageBoxImage.Warning);

                if (torna == MessageBoxResult.Yes)
                {
                    txtStato.Text = "Rimetto la configurazione di prima…";
                    var punto = await Motore.LeggiPuntoAsync(percorso);
                    var esiti = await Motore.RipristinaAsync(punto, null, avanzamento);
                    bool ok = esiti.All(x => x.Riuscita);
                    txtStato.Text = ok ? "Configurazione di prima rimessa." : "Ripristino non riuscito.";
                    MessageBox.Show(this,
                        ok ? "Ho rimesso la configurazione di prima."
                           : "Non sono riuscito a rimettere la configurazione di prima:\n"
                             + string.Join("\n", esiti.Where(x => !x.Riuscita).Select(x => "· " + x.Errore))
                             + "\n\nPuoi riprovare dalla pagina Ripristino.",
                        "Ripristino", MessageBoxButton.OK, ok ? MessageBoxImage.Information : MessageBoxImage.Error);
                }
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Cambio non riuscito", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Occupato(false);
        }

        CaricaRipristini();
        await CaricaConnessioneAsync();
    }

    // ══════════════════════════════════════════════════════════
    //  Ripristino
    // ══════════════════════════════════════════════════════════

    private void CaricaRipristini()
    {
        _puntiRipristino.Clear();
        foreach (var (percorso, punto) in Motore.ElencaPuntiRipristino(CartellaDati()))
            _puntiRipristino.Add(PuntoVista.Da(percorso, punto));
        txtRipristiniVuoti.Visibility = _puntiRipristino.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AggiornaRipristini_Click(object sender, RoutedEventArgs e) => CaricaRipristini();

    private void ApriCartellaRipristini_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{CartellaDati()}\"") { UseShellExecute = true }); }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Cartella non aperta", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async void Ripristina_Click(object sender, RoutedEventArgs e)
    {
        if (_occupato || (sender as FrameworkElement)?.Tag is not PuntoVista pv) return;

        var scelte = pv.Voci.Where(v => v.Scelto).ToList();
        if (scelte.Count == 0)
        {
            MessageBox.Show(this, "Non hai scelto nessuna voce da ripristinare.", "Niente da fare",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!Sistema.SiamoAmministratori)
        {
            ChiediElevazione("Per rimettere i valori di prima servono i privilegi di amministratore.\n\n"
                + "Vuoi riavviare NetSonar come amministratore? Ti ritroverai nella pagina Ripristino.",
                "--vista=ripristino");
            return;
        }

        var conferma = MessageBox.Show(this,
            "Rimetto questi valori:\n" + string.Join("\n", scelte.Select(s => $"· {s.Nome}: {s.Originale}"))
            + "\n\nLa connessione potrebbe cadere per qualche secondo. Procedo?",
            "Conferma il ripristino", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (conferma != MessageBoxResult.OK) return;

        Occupato(true);
        var avanzamento = new Progress<string>(m => txtStato.Text = m);
        bool fatto = false;

        try
        {
            var esiti = await Motore.RipristinaAsync(pv.Punto, scelte.Select(s => s.Id), avanzamento);
            fatto = true;

            string NomeDi(string id) => pv.Voci.FirstOrDefault(v => v.Id == id)?.Nome ?? id;
            int ok = esiti.Count(x => x.Riuscita);
            int ko = esiti.Count - ok;
            txtStato.Text = $"Ripristinate {ok} voci su {esiti.Count}.";

            MessageBox.Show(this,
                $"Ripristinate {ok} voci su {esiti.Count}."
                + (ok > 0 ? "\n\n" + string.Join("\n", esiti.Where(x => x.Riuscita)
                    .Select(x => $"✓ {NomeDi(x.RilevatoreId)}")) : "")
                + (ko > 0 ? "\n\nNon riuscite:\n" + string.Join("\n", esiti.Where(x => !x.Riuscita)
                    .Select(x => $"✗ {NomeDi(x.RilevatoreId)}: {x.Errore}")) : "")
                + "\n\nAlcuni valori diventano attivi solo dopo un riavvio del PC.",
                "Ripristino", MessageBoxButton.OK, ko > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Ripristino non riuscito", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Occupato(false);
        }

        if (fatto)
        {
            await CaricaConnessioneAsync();
            if (_referti.Count > 0) await EseguiAnalisiAsync(mostraAvanzamento: false);
        }
    }

    private void EliminaRipristino_Click(object sender, RoutedEventArgs e)
    {
        if (_occupato || (sender as FrameworkElement)?.Tag is not PuntoVista pv) return;

        var conferma = MessageBox.Show(this,
            $"Elimino il punto di ripristino del {pv.Titolo}?\n\n"
            + "Il file verrà cancellato e non potrai più usarlo per tornare a quei valori. "
            + "Le impostazioni di rete attuali non cambiano.",
            "Elimina punto di ripristino", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (conferma != MessageBoxResult.Yes) return;

        try
        {
            File.Delete(pv.Percorso);
            txtStato.Text = "Punto di ripristino eliminato.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Eliminazione non riuscita", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        CaricaRipristini();
    }

    // ══════════════════════════════════════════════════════════
    //  Qualità
    // ══════════════════════════════════════════════════════════

    private async void Qualita_Click(object sender, RoutedEventArgs e)
    {
        btnQualita.IsEnabled = false;
        pnlQualitaEsito.Children.Clear();
        pnlQualitaEsito.Visibility = Visibility.Collapsed;
        txtQualitaStato.Visibility = Visibility.Visible;

        var avanzamento = new Progress<string>(m => { txtQualitaStato.Text = m; txtStato.Text = m; });

        try
        {
            var r = await AnalisiQualita.EseguiAsync(true, avanzamento);
            MostraQualita(r);
            txtQualitaStato.Visibility = Visibility.Collapsed;
            txtStato.Text = "Prova di qualità completata.";
        }
        catch (Exception ex)
        {
            txtQualitaStato.Text = "Prova non riuscita: " + ex.Message;
        }
        finally { btnQualita.IsEnabled = true; }
    }

    private void MostraQualita(RefertoQualita r)
    {
        pnlQualitaEsito.Visibility = Visibility.Visible;

        if (r.Avvertenza is not null)
            pnlQualitaEsito.Children.Add(Avviso(r.Avvertenza, (Brush)FindResource("bAmbra")));

        if (r.Riposo is null) return;

        pnlQualitaEsito.Children.Add(SchedaVoto("Voto complessivo", r.VotoComplessivo, grande: true));
        pnlQualitaEsito.Children.Add(SchedaVoto("Tenuta sotto carico", r.VotoBufferbloat,
            extra: $"la latenza passa da {r.Riposo.Media:0} a {r.SottoCarico?.Media ?? 0:0} ms "
                 + $"({r.AumentoSottoCarico:+0;-0;0} ms) con {r.MbitAlSecondo:0} Mbit/s di traffico"));
        pnlQualitaEsito.Children.Add(SchedaVoto("Regolarità (jitter)", r.VotoJitter,
            extra: $"variazione media fra un pacchetto e il successivo: {r.Riposo.Jitter:0.00} ms"));
        pnlQualitaEsito.Children.Add(SchedaVoto("Perdita di pacchetti", r.VotoPerdita,
            extra: $"{r.Riposo.Inviati - r.Riposo.Ricevuti} persi su {r.Riposo.Inviati} inviati"));
    }

    private Border SchedaVoto(string titolo, Voto v, string? extra = null, bool grande = false)
    {
        Brush colore = v.Punteggio switch
        {
            >= 90 => (Brush)FindResource("bAccento"),
            >= 70 => (Brush)FindResource("bAccento"),
            >= 50 => (Brush)FindResource("bAmbra"),
            _ => (Brush)FindResource("bRosso"),
        };

        var griglia = new Grid();
        griglia.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        griglia.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cerchio = new Border
        {
            Width = grande ? 66 : 50, Height = grande ? 66 : 50,
            CornerRadius = new CornerRadius(33),
            Background = (Brush)FindResource("bSuperficieAlta"),
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = v.Lettera, Foreground = colore,
                FontSize = grande ? 24 : 18, FontWeight = FontWeights.SemiBold,
                FontFamily = (FontFamily)FindResource("fTitolo"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            }
        };
        Grid.SetColumn(cerchio, 0);
        griglia.Children.Add(cerchio);

        var testi = new StackPanel { Margin = new Thickness(18, 0, 0, 0) };
        testi.Children.Add(new TextBlock
        {
            Text = titolo, Style = (Style)FindResource("tCorpo"),
            FontWeight = FontWeights.SemiBold, FontSize = grande ? 17 : 15
        });
        testi.Children.Add(new TextBlock
        {
            Text = v.Giudizio, Foreground = colore, FontSize = 13,
            FontFamily = (FontFamily)FindResource("fTesto"), Margin = new Thickness(0, 2, 0, 0)
        });
        if (extra is not null)
            testi.Children.Add(new TextBlock
            {
                Text = extra, Style = (Style)FindResource("tValore"),
                Foreground = (Brush)FindResource("bTestoTenue"),
                FontSize = 12, Margin = new Thickness(0, 7, 0, 0), TextWrapping = TextWrapping.Wrap
            });
        testi.Children.Add(new TextBlock
        {
            Text = v.Spiegazione, Style = (Style)FindResource("tSottotitolo"),
            Margin = new Thickness(0, 8, 0, 0)
        });
        Grid.SetColumn(testi, 1);
        griglia.Children.Add(testi);

        return new Border
        {
            Style = (Style)FindResource("scheda"),
            Margin = new Thickness(0, 0, 0, 12),
            Child = griglia
        };
    }

    private Border Avviso(string testo, Brush colore) => new()
    {
        Background = (Brush)FindResource("bSuperficie"),
        BorderBrush = colore, BorderThickness = new Thickness(3, 0, 0, 0),
        Padding = new Thickness(16, 13, 16, 13), Margin = new Thickness(0, 0, 0, 14),
        Child = new TextBlock { Text = testo, Style = (Style)FindResource("tSottotitolo") }
    };

    // ══════════════════════════════════════════════════════════
    //  Interferenze
    // ══════════════════════════════════════════════════════════

    private async void Interferenze_Click(object sender, RoutedEventArgs e)
    {
        btnInterferenze.IsEnabled = false;
        pnlInterferenze.Children.Clear();
        txtInterferenzeStato.Visibility = Visibility.Visible;

        var avanzamento = new Progress<string>(m => { txtInterferenzeStato.Text = m; txtStato.Text = m; });

        try
        {
            var trovate = await AnalisiInterferenze.EseguiAsync(avanzamento);
            txtInterferenzeStato.Visibility = Visibility.Collapsed;

            if (trovate.Count == 0)
            {
                pnlInterferenze.Children.Add(Avviso(
                    "Nessuna interferenza rilevata. Il traffico non viene ispezionato da programmi "
                    + "di sicurezza, non ci sono VPN attive né proxy configurati.",
                    (Brush)FindResource("bAccento")));
                txtStato.Text = "Nessuna interferenza trovata.";
                return;
            }

            foreach (var i in trovate.OrderByDescending(x => x.Gravita))
            {
                Brush c = i.Gravita switch
                {
                    Gravita.Problema => (Brush)FindResource("bRosso"),
                    Gravita.Attenzione => (Brush)FindResource("bAmbra"),
                    _ => (Brush)FindResource("bTestoTenue"),
                };

                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = i.Titolo, Style = (Style)FindResource("tCorpo"),
                    FontWeight = FontWeights.SemiBold, FontSize = 15, Foreground = c
                });
                sp.Children.Add(new TextBlock
                {
                    Text = i.Dettaglio, Style = (Style)FindResource("tValore"),
                    Foreground = (Brush)FindResource("bTestoTenue"),
                    FontSize = 12, Margin = new Thickness(0, 6, 0, 0)
                });
                sp.Children.Add(new TextBlock
                {
                    Text = i.Spiegazione, Style = (Style)FindResource("tSottotitolo"),
                    Margin = new Thickness(0, 11, 0, 0)
                });
                if (!string.IsNullOrWhiteSpace(i.CosaFare))
                {
                    sp.Children.Add(new TextBlock
                    {
                        Text = "COSA FARE", Style = (Style)FindResource("tEtichetta"),
                        Margin = new Thickness(0, 13, 0, 5)
                    });
                    sp.Children.Add(new TextBlock
                    {
                        Text = i.CosaFare, Style = (Style)FindResource("tSottotitolo")
                    });
                }

                pnlInterferenze.Children.Add(new Border
                {
                    Style = (Style)FindResource("scheda"),
                    Margin = new Thickness(0, 0, 0, 12),
                    Child = sp
                });
            }

            txtStato.Text = $"Trovate {trovate.Count} interferenze.";
        }
        catch (Exception ex)
        {
            txtInterferenzeStato.Text = "Ricerca non riuscita: " + ex.Message;
        }
        finally { btnInterferenze.IsEnabled = true; }
    }

    // ══════════════════════════════════════════════════════════
    //  Guida
    // ══════════════════════════════════════════════════════════

    private void CostruisciGuida()
    {
        pnlGuida.Children.Clear();

        void Titolo(string t) => pnlGuida.Children.Add(new TextBlock
        {
            Text = t, Style = (Style)FindResource("tCorpo"),
            FontWeight = FontWeights.SemiBold, FontSize = 16,
            Margin = new Thickness(0, 22, 0, 8)
        });

        void Testo(string t) => pnlGuida.Children.Add(new TextBlock
        {
            Text = t, Style = (Style)FindResource("tSottotitolo"), Margin = new Thickness(0, 0, 0, 10)
        });

        pnlGuida.Children.Add(new TextBlock
        {
            Text = "Perché si chiama NetSonar", Style = (Style)FindResource("tCorpo"),
            FontWeight = FontWeights.SemiBold, FontSize = 17
        });
        Testo(Identita.SpiegazioneNome);

        Titolo("Cosa fa, in breve");
        Testo("Legge com'è configurata la rete di questo PC, misura come si comporta davvero e "
            + "propone solo le correzioni che servono a questa macchina. Niente valori imparati "
            + "a memoria: ogni cosa viene misurata prima di essere toccata.");

        Titolo("L'analisi non cambia niente");
        Testo("Premere «Analizza» è sempre sicuro: il programma legge e basta, non servono "
            + "nemmeno i privilegi di amministratore. Le modifiche avvengono solo quando scegli "
            + "esplicitamente cosa applicare e confermi. In quel momento NetSonar chiede di "
            + "riavviarsi come amministratore e riparte dalla pagina in cui eri.");

        Titolo("Si può sempre tornare indietro");
        Testo("Prima di ogni modifica viene salvato un punto di ripristino con i valori originali, "
            + "in " + CartellaDati() + ". Il salvataggio avviene prima di toccare qualsiasi cosa: "
            + "anche se il programma venisse chiuso a metà, i valori di partenza sono al sicuro.\n\n"
            + "Nella pagina Ripristino trovi tutti i punti salvati, dal più recente: scegli le voci "
            + "da rimettere com'erano e premi Ripristina. Non serve rifare l'analisi.");

        Titolo("L'MTU, il problema più frequente");
        Testo("È la dimensione massima dei pacchetti. Se la scheda è impostata più alta di quanto "
            + "la linea accetta davvero, i pacchetti pieni vengono buttati via senza alcun errore. "
            + "Il traffico normale si adatta da solo e sembra tutto a posto, ma i giochi e la voce "
            + "usano UDP, che non ha questa difesa: il risultato sono disconnessioni improvvise "
            + "mentre ogni test dice che la linea è perfetta.\n\n"
            + "NetSonar lo misura mandando pacchetti di dimensione crescente finché trova il limite "
            + "reale, e poi imposta esattamente quello.");
        Testo("Due cose da sapere. Primo: Windows tiene due MTU, uno per IPv4 e uno per IPv6, e "
            + "NetSonar legge e imposta quello IPv4 (lo stesso che mostra «netsh interface ipv4 show "
            + "subinterfaces»). Le versioni precedenti leggevano un valore diverso, che restava a 1500: "
            + "per questo l'MTU sembrava non impostato anche quando lo era. Secondo: Windows non lascia "
            + "uscire pacchetti più grandi dell'MTU della scheda, quindi se l'hai già abbassato la misura "
            + "non può andare oltre. In quel caso NetSonar lo dice: per sapere se la linea regge di più, "
            + "rimetti 1500 dalla pagina Ripristino e rifai l'analisi.");

        Titolo("Indirizzo IP e DNS");
        Testo("Nella pagina Connessione puoi passare da indirizzo automatico a fisso e scegliere i DNS "
            + "fra quelli proposti o scriverne di tuoi. NetSonar controlla che i valori abbiano senso "
            + "prima di applicarli, salva quelli attuali e dopo il cambio verifica che Internet risponda: "
            + "se non risponde, propone subito di tornare alla configurazione di prima.");

        Titolo("Cosa non fa");
        Testo("Non disattiva antivirus né firewall: li segnala e basta. Non tocca le impostazioni "
            + "a batteria dei portatili. Non applica «trucchi» non misurabili: se una modifica non "
            + "produce un effetto verificabile, non è qui dentro.");

        Titolo("Disinstallazione");
        Testo("Si disinstalla da Impostazioni → App, come qualsiasi programma. La disinstallazione "
            + "toglie il programma ma non le modifiche fatte alla rete: se vuoi rimettere i valori "
            + "originali, usa prima la pagina Ripristino.");

        Titolo("Chi l'ha fatto");
        Testo($"{Identita.Nome} {Identita.Versione} — di {Identita.Autore}.");
    }
}

// ══════════════════════════════════════════════════════════════
//  Oggetti mostrati negli elenchi
// ══════════════════════════════════════════════════════════════

public sealed class VoceReferto
{
    public string Nome { get; init; } = "";
    public string Sintesi { get; init; } = "";
    public string Valore { get; init; } = "";
    public string Dettagli { get; init; } = "";
    public Visibility VisibilitaDettagli => string.IsNullOrWhiteSpace(Dettagli) ? Visibility.Collapsed : Visibility.Visible;
    public Brush Colore { get; init; } = Brushes.Gray;

    public static VoceReferto Da(Referto r, FrameworkElement risorse) => new()
    {
        Nome = r.Nome,
        Sintesi = r.Sintesi,
        Valore = r.ValoreAttuale,
        Dettagli = string.Join("\n", r.Dettagli.Select(d => "· " + d)),
        Colore = r.Esito switch
        {
            Esito.Ottimale => (Brush)risorse.FindResource("bAccento"),
            Esito.DaMigliorare => (Brush)risorse.FindResource("bAmbra"),
            Esito.Problema => (Brush)risorse.FindResource("bRosso"),
            Esito.Errore => (Brush)risorse.FindResource("bRosso"),
            _ => (Brush)risorse.FindResource("bLineaForte"),
        }
    };
}

public sealed class VoceCorrezione : INotifyPropertyChanged
{
    private bool _scelto = true;
    public bool Scelto
    {
        get => _scelto;
        set { _scelto = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Scelto))); }
    }

    public string Id { get; init; } = "";
    public string Nome { get; init; } = "";
    public string Sintesi { get; init; } = "";
    public string Spiegazione { get; init; } = "";
    public string Da { get; init; } = "";
    public string A { get; init; } = "";
    public string EtichettaRischio { get; init; } = "";
    public Brush ColoreRischio { get; init; } = Brushes.Gray;

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Si chiama Crea e non Da perché Da è già il nome della proprietà col valore di partenza.</summary>
    public static VoceCorrezione Crea(Referto r, FrameworkElement risorse) => new()
    {
        Id = r.Id,
        Nome = r.Nome,
        Sintesi = r.Sintesi,
        Spiegazione = r.Spiegazione
            + (string.IsNullOrWhiteSpace(r.Beneficio) ? "" : "\n\nCosa ci guadagni: " + r.Beneficio)
            + (r.Dettagli.Count > 0 ? "\n\n" + string.Join("\n", r.Dettagli.Select(d => "· " + d)) : ""),
        Da = r.ValoreAttuale,
        A = r.ValoreConsigliato,
        EtichettaRischio = r.Rischio switch
        {
            Rischio.Nullo => "sicuro",
            Rischio.Basso => "rischio basso",
            Rischio.Medio => "rischio medio",
            _ => "rischio alto",
        },
        ColoreRischio = r.Rischio switch
        {
            Rischio.Nullo or Rischio.Basso => (Brush)risorse.FindResource("bAccento"),
            Rischio.Medio => (Brush)risorse.FindResource("bAmbra"),
            _ => (Brush)risorse.FindResource("bRosso"),
        },
    };
}

/// <summary>Un punto di ripristino come appare nella pagina Ripristino.</summary>
public sealed class PuntoVista
{
    public required string Percorso { get; init; }
    public required PuntoRipristino Punto { get; init; }
    public string Titolo { get; init; } = "";
    public string Sottotitolo { get; init; } = "";
    public string Etichetta { get; init; } = "";
    public List<VoceRipristinoVista> Voci { get; init; } = new();

    public static PuntoVista Da(string percorso, PuntoRipristino p)
    {
        var it = CultureInfo.GetCultureInfo("it-IT");
        return new PuntoVista
        {
            Percorso = percorso,
            Punto = p,
            Titolo = p.Creato.ToString("dddd d MMMM yyyy, HH:mm", it),
            Sottotitolo = $"Scheda «{p.SchedaRete}»"
                        + (string.Equals(p.NomePc, Environment.MachineName, StringComparison.OrdinalIgnoreCase)
                            ? "" : $" · salvato sul PC {p.NomePc}")
                        + $" · {p.Voci.Count} {(p.Voci.Count == 1 ? "voce" : "voci")}",
            Etichetta = p.DaVersioneVecchia ? "salvato dalla versione 0.2" : "",
            Voci = p.Voci.Select(v => VoceRipristinoVista.Da(v, p)).ToList(),
        };
    }
}

public sealed class VoceRipristinoVista : INotifyPropertyChanged
{
    private bool _scelto = true;
    public bool Scelto
    {
        get => _scelto;
        set { _scelto = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Scelto))); }
    }

    public string Id { get; init; } = "";
    public string Nome { get; init; } = "";
    /// <summary>Il valore che verrà rimesso, in forma leggibile.</summary>
    public string Originale { get; init; } = "";
    public string Descrizione { get; init; } = "";
    public string Avviso { get; init; } = "";
    public Visibility VisibilitaAvviso => string.IsNullOrEmpty(Avviso) ? Visibility.Collapsed : Visibility.Visible;

    public event PropertyChangedEventHandler? PropertyChanged;

    public static VoceRipristinoVista Da(VoceRipristino v, PuntoRipristino p)
    {
        string originale = Leggibile(v.RilevatoreId, v.ValoreOriginale);
        bool mtuVecchio = p.DaVersioneVecchia && v.RilevatoreId == "rete.mtu";

        return new VoceRipristinoVista
        {
            Id = v.RilevatoreId,
            Nome = v.Nome,
            Originale = originale,
            Descrizione = $"prima: {originale}"
                        + (string.IsNullOrWhiteSpace(v.ValoreApplicato) ? "" : $"   ·   messo: {v.ValoreApplicato}"),
            // La 0.2 leggeva l'MTU sbagliato (sempre 1500): quel valore «originale» può non essere
            // quello che c'era davvero, quindi non lo si propone di default.
            Scelto = !mtuVecchio,
            Avviso = mtuVecchio
                ? "Questo valore è stato salvato dalla versione 0.2, che leggeva l'MTU in modo sbagliato: "
                  + "potrebbe non essere quello che avevi davvero. Spuntalo solo se vuoi proprio tornare a "
                  + originale + "."
                : "",
        };
    }

    private static string Leggibile(string id, string valore)
    {
        if (id == Motore.IdConfigurazioneIp)
        {
            try
            {
                var r = JsonSerializer.Deserialize<ConfigurazioneRete.Richiesta>(valore, Motore.OpzioniJson);
                if (r is not null) return ConfigurazioneRete.Descrivi(r);
            }
            catch { }
            return "configurazione salvata";
        }
        return string.IsNullOrWhiteSpace(valore) ? "(valore predefinito di Windows)" : valore;
    }
}
