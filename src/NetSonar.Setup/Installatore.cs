using System;
using System.IO;
using System.Reflection;
using Microsoft.Win32;

namespace NetSonar.Setup
{
    /// <summary>
    /// Fa l'installazione vera e propria. Le cartelle e la chiave di registro sono
    /// opzioni, così si può provare tutto in una cartella temporanea senza toccare il sistema.
    /// </summary>
    public sealed class Installatore
    {
        public string Cartella = Prodotto.CartellaPredefinita;
        public bool CollegamentoDesktop = true;
        public string CartellaMenu = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
        public string CartellaDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
        public RegistryHive Hive = RegistryHive.LocalMachine;
        public string Chiave = Prodotto.ChiaveDisinstalla;

        public string PercorsoEseguibile => Path.Combine(Cartella, Prodotto.Eseguibile);

        public void Installa(IProgress<string> avanzamento)
        {
            Prodotto.Scrivi("=== Installazione " + Prodotto.Versione + " in " + Cartella);

            avanzamento?.Report("Chiudo NetSonar se è aperto…");
            Prodotto.ChiudiIstanze(Cartella);

            avanzamento?.Report("Copio i file…");
            Directory.CreateDirectory(Cartella);
            long byteTotali = 0;
            byteTotali += Estrai("payload/" + Prodotto.Eseguibile, Path.Combine(Cartella, Prodotto.Eseguibile));
            byteTotali += Estrai("payload/" + Prodotto.Disinstallatore, Path.Combine(Cartella, Prodotto.Disinstallatore));

            avanzamento?.Report("Creo i collegamenti…");
            Collegamento.Crea(Path.Combine(CartellaMenu, Prodotto.NomeCollegamento), PercorsoEseguibile,
                "Analizza e corregge la connessione di rete");
            string desktop = Path.Combine(CartellaDesktop, Prodotto.NomeCollegamento);
            if (CollegamentoDesktop)
                Collegamento.Crea(desktop, PercorsoEseguibile, "Analizza e corregge la connessione di rete");
            else if (File.Exists(desktop))
                File.Delete(desktop);

            avanzamento?.Report("Registro il programma in Windows…");
            string disinstalla = Path.Combine(Cartella, Prodotto.Disinstallatore);
            using (var baseKey = Prodotto.ApriBase(Hive))
            using (var k = baseKey.CreateSubKey(Chiave))
            {
                k.SetValue("DisplayName", Prodotto.Nome);
                k.SetValue("DisplayVersion", Prodotto.Versione);
                k.SetValue("Publisher", Prodotto.Editore);
                k.SetValue("DisplayIcon", PercorsoEseguibile + ",0");
                k.SetValue("InstallLocation", Cartella);
                k.SetValue("UninstallString", "\"" + disinstalla + "\"");
                k.SetValue("QuietUninstallString", "\"" + disinstalla + "\" /S");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)(byteTotali / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }

            Prodotto.Scrivi("Installazione completata");
            avanzamento?.Report("Fatto.");
        }

        /// <summary>Scrive prima in un file temporaneo e poi sostituisce: un'interruzione non lascia un exe a metà.</summary>
        private static long Estrai(string risorsa, string destinazione)
        {
            string temporaneo = destinazione + ".nuovo";
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(risorsa))
            {
                if (s == null) throw new InvalidOperationException("Il pacchetto di installazione è incompleto: manca " + risorsa);
                using (var f = File.Create(temporaneo)) s.CopyTo(f);
            }
            if (File.Exists(destinazione)) File.Delete(destinazione);
            File.Move(temporaneo, destinazione);
            Prodotto.Scrivi("Scritto " + destinazione);
            return new FileInfo(destinazione).Length;
        }

        /// <summary>La cartella di un'installazione precedente, se c'è: si aggiorna lì.</summary>
        public static string CartellaEsistente()
        {
            try
            {
                using (var b = Prodotto.ApriBase(RegistryHive.LocalMachine))
                using (var k = b.OpenSubKey(Prodotto.ChiaveDisinstalla))
                    return k?.GetValue("InstallLocation") as string;
            }
            catch { return null; }
        }
    }
}
