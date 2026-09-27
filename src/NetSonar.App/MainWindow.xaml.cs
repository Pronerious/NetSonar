using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NetSonar.Core;
using NetSonar.Core.Diagnostica;

namespace NetSonar.App;

public partial class MainWindow : Window
{
    private readonly Motore _motore = new();
    private List<Referto> _referti = new();

    private readonly ObservableCollection<VoceReferto> _vociReferto = new();
    private readonly ObservableCollection<VoceCorrezione> _vociCorrezione = new();
    private readonly ObservableCollection<Gruppo> _gruppiConnessione = new();

    public MainWindow()
    {
        InitializeComponent();

        listaReferti.ItemsSource = _vociReferto;
        listaCorrezioni.ItemsSource = _vociCorrezione;
        listaGruppi.ItemsSource = _gruppiConnessione;

        // Nome, versione e autore da un posto solo: se cambia Identita cambia tutto,
        // finestra compresa. Scriverli a mano nel XAML significa dimenticarseli.
        Title = $"{Identita.Nome} — Assistente di connessione";
        runVersione.Text = $"{Identita.Nome} {Identita.Versione}";
        runAutore.Text = Identita.Autore;

        Loaded += (_, _) =>
        {
            BarraTitoloScura();
            AggiornaBadgeAdmin();
            AvviaOnde(onda1, onda2);
            CostruisciGuida();
        };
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
            Mostra(vistaConnessione, "Connessione", "Tutto quello che c'è da sapere sulla tua rete, spiegato in italiano.");
        else if (sender == navCorrezioni)
            Mostra(vistaCorrezioni, "Correzioni", "Scegli cosa applicare. Ogni modifica è annullabile.");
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
    }

    // ══════════════════════════════════════════════════════════
    //  Analisi
    // ══════════════════════════════════════════════════════════

    private async void Analizza_Click(object sender, RoutedEventArgs e)
    {
        pnlAvvio.Visibility = Visibility.Collapsed;
        pnlEsito.Visibility = Visibility.Collapsed;
        pnlAvanzamento.Visibility = Visibility.Visible;
        AvviaOnde(ondaA, ondaB);
        btnRianalizza.IsEnabled = false;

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
            pnlAvvio.Visibility = Visibility.Visible;
            txtStato.Text = "Analisi non riuscita.";
            MessageBox.Show(this, ex.Message, "Analisi non riuscita",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            btnRianalizza.IsEnabled = true;
        }
    }

    private void MostraEsito()
    {
        pnlAvanzamento.Visibility = Visibility.Collapsed;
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

        // ---- pannello connessione ----
        _gruppiConnessione.Clear();
        foreach (var g in InfoConnessione.Raccogli(ctx.Scheda))
            _gruppiConnessione.Add(g);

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
    //  Applicazione
    // ══════════════════════════════════════════════════════════

    private async void Applica_Click(object sender, RoutedEventArgs e)
    {
        var scelte = _vociCorrezione.Where(v => v.Scelto).ToList();
        if (scelte.Count == 0)
        {
            MessageBox.Show(this, "Non hai selezionato nessuna correzione.", "Niente da applicare",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!Sistema.SiamoAmministratori)
        {
            var scelta = MessageBox.Show(this,
                "Per modificare le impostazioni di rete servono i privilegi di amministratore.\n\n"
                + "Vuoi riavviare NetSonar come amministratore? Dovrai rifare l'analisi.",
                "Servono i privilegi di amministratore", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (scelta == MessageBoxResult.Yes) RiavviaComeAmministratore();
            return;
        }

        var conferma = MessageBox.Show(this,
            $"Sto per applicare {scelte.Count} correzioni.\n\n"
            + "Prima di toccare qualsiasi cosa salvo un punto di ripristino con i valori attuali, "
            + "così si può tornare indietro in qualsiasi momento.\n\n"
            + "La connessione potrebbe cadere per qualche secondo. Procedo?",
            "Conferma", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (conferma != MessageBoxResult.OK) return;

        btnApplica.IsEnabled = false;
        var avanzamento = new Progress<string>(m => txtStato.Text = m);

        try
        {
            var daApplicare = _referti.Where(r => scelte.Any(s => s.Id == r.Id));
            var (esiti, percorso) = await _motore.ApplicaAsync(daApplicare, CartellaDati(), avanzamento);

            int ok = esiti.Count(x => x.Riuscita);
            int ko = esiti.Count - ok;

            MessageBox.Show(this,
                $"Applicate {ok} correzioni su {esiti.Count}."
                + (ko > 0 ? $"\n\n{ko} non sono riuscite:\n" + string.Join("\n",
                    esiti.Where(x => !x.Riuscita).Select(x => "· " + x.Errore)) : "")
                + "\n\nPunto di ripristino salvato in:\n" + percorso
                + "\n\nAlcune modifiche diventano attive solo dopo un riavvio del PC "
                + "(usa Riavvia, non Arresta il sistema).",
                "Fatto", MessageBoxButton.OK, ko > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

            txtStato.Text = $"Applicate {ok} correzioni. Rianalizza per verificare.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Applicazione non riuscita",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            btnApplica.IsEnabled = true;
        }
    }

    private void RiavviaComeAmministratore()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return;
            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" });
            Application.Current.Shutdown();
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
            + "esplicitamente cosa applicare e confermi.");

        Titolo("Si può sempre tornare indietro");
        Testo("Prima di ogni modifica viene salvato un punto di ripristino con i valori originali, "
            + "in " + CartellaDati() + ". Il salvataggio avviene prima di toccare qualsiasi cosa: "
            + "anche se il programma venisse chiuso a metà, i valori di partenza sono al sicuro.");

        Titolo("L'MTU, il problema più frequente");
        Testo("È la dimensione massima dei pacchetti. Se la scheda è impostata più alta di quanto "
            + "la linea accetta davvero, i pacchetti pieni vengono buttati via senza alcun errore. "
            + "Il traffico normale si adatta da solo e sembra tutto a posto, ma i giochi e la voce "
            + "usano UDP, che non ha questa difesa: il risultato sono disconnessioni improvvise "
            + "mentre ogni test dice che la linea è perfetta.\n\n"
            + "NetSonar lo misura mandando pacchetti di dimensione crescente finché trova il limite "
            + "reale, e poi imposta esattamente quello.");

        Titolo("Cosa non fa");
        Testo("Non disattiva antivirus né firewall: li segnala e basta. Non tocca le impostazioni "
            + "a batteria dei portatili. Non applica «trucchi» non misurabili: se una modifica non "
            + "produce un effetto verificabile, non è qui dentro.");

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
    public Brush Colore { get; init; } = Brushes.Gray;

    public static VoceReferto Da(Referto r, FrameworkElement risorse) => new()
    {
        Nome = r.Nome,
        Sintesi = r.Sintesi,
        Valore = r.ValoreAttuale,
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
        Spiegazione = r.Spiegazione,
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
