using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace NetSonar.Setup
{
    /// <summary>Una sola pagina: cartella, opzioni, Installa. Poi la stessa pagina mostra l'esito.</summary>
    public sealed class FinestraSetup : Form
    {
        private readonly Installatore _inst;
        private readonly TextBox _cartella;
        private readonly CheckBox _desktop, _avvia;
        private readonly Label _stato, _titolo, _testo;
        private readonly ProgressBar _barra;
        private readonly Button _installa, _annulla, _sfoglia;
        private bool _finito;

        public FinestraSetup(Installatore inst)
        {
            _inst = inst;
            Text = "Installazione di NetSonar " + Prodotto.Versione;
            ClientSize = new Size(620, 400);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Tema.Fondo;
            ForeColor = Tema.Testo;
            Font = new Font("Segoe UI", 9.75f);
            AutoScaleMode = AutoScaleMode.Dpi;
            try
            {
                using (var s = typeof(FinestraSetup).Assembly.GetManifestResourceStream("NetSonar.ico"))
                    if (s != null) Icon = new Icon(s);
            }
            catch { }

            var logo = new Panel { Location = new Point(32, 30), Size = new Size(56, 56), BackColor = Color.Transparent };
            logo.Paint += (o, e) => Tema.DisegnaLogo(e.Graphics, logo.ClientRectangle);

            _titolo = Tema.Etichetta("Installa NetSonar", 17f, false, FontStyle.Bold);
            _titolo.SetBounds(104, 30, 480, 34);
            var sotto = Tema.Etichetta("Versione " + Prodotto.Versione + " · di " + Prodotto.Editore);
            sotto.SetBounds(106, 64, 480, 22);

            _testo = Tema.Etichetta(
                "NetSonar analizza la connessione di questo PC, spiega cosa trova e corregge solo il necessario. "
                + "L'installazione copia il programma, crea i collegamenti e lo registra in Impostazioni → App, "
                + "da dove potrai disinstallarlo.");
            _testo.SetBounds(32, 110, 556, 62);

            var lblCartella = Tema.Etichetta("Cartella di installazione", 9f);
            lblCartella.SetBounds(32, 184, 300, 20);
            _cartella = new TextBox
            {
                Text = inst.Cartella, BackColor = Tema.Superficie, ForeColor = Tema.Testo,
                BorderStyle = BorderStyle.FixedSingle, Font = new Font("Segoe UI", 10f),
            };
            _cartella.SetBounds(32, 206, 440, 28);
            _sfoglia = Tema.Pulsante("Sfoglia…", false);
            _sfoglia.SetBounds(482, 204, 106, 30);
            _sfoglia.Click += Sfoglia;

            _desktop = Tema.Spunta("Crea un collegamento sul desktop", inst.CollegamentoDesktop);
            _desktop.Location = new Point(32, 248);
            _avvia = Tema.Spunta("Avvia NetSonar al termine", true);
            _avvia.Location = new Point(32, 276);

            _barra = new ProgressBar { Style = ProgressBarStyle.Marquee, Visible = false };
            _barra.SetBounds(32, 312, 556, 6);
            _stato = Tema.Etichetta("", 9f);
            _stato.SetBounds(32, 324, 556, 20);

            _installa = Tema.Pulsante("Installa", true);
            _installa.SetBounds(438, 346, 150, 36);
            _installa.Click += async (o, e) => await Clic();
            _annulla = Tema.Pulsante("Annulla", false);
            _annulla.SetBounds(278, 346, 150, 36);
            _annulla.Click += (o, e) => Close();

            Controls.AddRange(new Control[] { logo, _titolo, sotto, _testo, lblCartella, _cartella, _sfoglia,
                _desktop, _avvia, _barra, _stato, _installa, _annulla });
            AcceptButton = _installa;
            CancelButton = _annulla;

            if (!string.IsNullOrWhiteSpace(Installatore.CartellaEsistente()))
            {
                _titolo.Text = "Aggiorna NetSonar";
                _installa.Text = "Aggiorna";
                _testo.Text += "\n\nÈ già installata una versione: verrà sostituita. I punti di ripristino restano dove sono.";
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Tema.BarraTitoloScura(this);
        }

        private void Sfoglia(object sender, EventArgs e)
        {
            using (var d = new FolderBrowserDialog { Description = "Dove installare NetSonar", SelectedPath = _cartella.Text })
            {
                if (d.ShowDialog(this) != DialogResult.OK) return;
                // Scelta una cartella generica (es. D:\Programmi) si installa in una sottocartella NetSonar.
                string p = d.SelectedPath;
                if (!string.Equals(Path.GetFileName(p.TrimEnd('\\')), Prodotto.Nome, StringComparison.OrdinalIgnoreCase))
                    p = Path.Combine(p, Prodotto.Nome);
                _cartella.Text = p;
            }
        }

        private async Task Clic()
        {
            if (_finito)
            {
                if (_avvia.Checked) Prodotto.AvviaSenzaPrivilegi(_inst.PercorsoEseguibile);
                Close();
                return;
            }

            string cartella = _cartella.Text.Trim();
            try
            {
                cartella = Path.GetFullPath(cartella);
                if (!Path.IsPathRooted(cartella) || cartella.Length <= 3) throw new ArgumentException();
            }
            catch
            {
                MessageBox.Show(this, "La cartella indicata non è valida.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _inst.Cartella = cartella;
            _inst.CollegamentoDesktop = _desktop.Checked;
            foreach (Control c in new Control[] { _cartella, _sfoglia, _desktop, _installa, _annulla }) c.Enabled = false;
            _barra.Visible = true;

            var avanzamento = new Progress<string>(m => _stato.Text = m);
            try
            {
                await Task.Run(() => _inst.Installa(avanzamento));
                _finito = true;
                _barra.Visible = false;
                _titolo.Text = "NetSonar è installato";
                _testo.Text = "Lo trovi nel menu Start" + (_desktop.Checked ? " e sul desktop" : "")
                            + ". Si disinstalla da Impostazioni → App.\n\nCartella: " + cartella;
                _stato.Text = "";
                _installa.Text = "Fine";
                _installa.Enabled = true;
                _annulla.Visible = false;
            }
            catch (Exception ex)
            {
                Prodotto.Scrivi("ERRORE: " + ex);
                _barra.Visible = false;
                _stato.Text = "Installazione non riuscita.";
                MessageBox.Show(this, ex.Message + "\n\nDettagli in " + Prodotto.Registro, "Installazione non riuscita",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                foreach (Control c in new Control[] { _cartella, _sfoglia, _desktop, _installa, _annulla }) c.Enabled = true;
            }
        }
    }
}
