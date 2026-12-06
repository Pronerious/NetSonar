using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NetSonar.Setup
{
    /// <summary>
    /// Toglie NetSonar: collegamenti, programma, voce in Impostazioni → App e, se richiesto,
    /// i punti di ripristino. Le impostazioni di rete cambiate restano: per quelle c'è Ripristino.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            bool silenziosa = args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase));
            string cartella = Path.GetDirectoryName(Application.ExecutablePath);
            string dati = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Prodotto.Nome);
            bool togliDati = false;

            if (!silenziosa)
            {
                Application.EnableVisualStyles();
                var r = MessageBox.Show(
                    "Vuoi disinstallare NetSonar?\n\n"
                    + "Attenzione: le impostazioni di rete cambiate con NetSonar NON vengono rimesse com'erano. "
                    + "Se vuoi i valori originali, annulla e usa prima la pagina Ripristino del programma.",
                    "Disinstalla NetSonar", MessageBoxButtons.OKCancel, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);
                if (r != DialogResult.OK) return 1;

                if (Directory.Exists(dati))
                    togliDati = MessageBox.Show(
                        "Elimino anche i punti di ripristino salvati in\n" + dati + "?\n\n"
                        + "Se li tieni, reinstallando NetSonar potrai ancora usarli.",
                        "Disinstalla NetSonar", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            }

            try
            {
                Prodotto.Scrivi("=== Disinstallazione da " + cartella);
                Prodotto.ChiudiIstanze(cartella);

                foreach (var f in new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), Prodotto.NomeCollegamento),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), Prodotto.NomeCollegamento),
                    Path.Combine(cartella, Prodotto.Eseguibile),
                })
                    TryDelete(f);

                using (var b = Prodotto.ApriBase(RegistryHive.LocalMachine))
                    b.DeleteSubKeyTree(Prodotto.ChiaveDisinstalla, false);

                if (togliDati)
                    try { Directory.Delete(dati, true); } catch (Exception ex) { Prodotto.Scrivi("Dati non eliminati: " + ex.Message); }

                // Un programma non può cancellare sé stesso mentre gira: lo fa cmd dopo qualche secondo.
                Process.Start(new ProcessStartInfo("cmd.exe",
                    "/d /c ping 127.0.0.1 -n 4 >nul & del /f /q \"" + Application.ExecutablePath + "\" & rmdir \"" + cartella + "\"")
                { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });

                Prodotto.Scrivi("Disinstallazione completata");
                if (!silenziosa)
                    MessageBox.Show("NetSonar è stato disinstallato.", "Disinstalla NetSonar",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception ex)
            {
                Prodotto.Scrivi("ERRORE: " + ex);
                if (!silenziosa)
                    MessageBox.Show("Disinstallazione non riuscita:\n" + ex.Message, "Disinstalla NetSonar",
                        MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static void TryDelete(string f)
        {
            try { if (File.Exists(f)) { File.Delete(f); Prodotto.Scrivi("Eliminato " + f); } }
            catch (Exception ex) { Prodotto.Scrivi("Non eliminato " + f + ": " + ex.Message); }
        }
    }
}
