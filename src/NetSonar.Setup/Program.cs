using System;
using System.Linq;
using System.Windows.Forms;

namespace NetSonar.Setup
{
    internal static class Program
    {
        /// <summary>
        /// Senza argomenti mostra la finestra. Per le installazioni automatiche:
        /// /S (silenziosa), /D=cartella, /NODESKTOP.
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            bool silenziosa = args.Any(a => a.Equals("/S", StringComparison.OrdinalIgnoreCase));
            var inst = new Installatore();
            string esistente = Installatore.CartellaEsistente();
            if (!string.IsNullOrWhiteSpace(esistente)) inst.Cartella = esistente;

            foreach (var a in args)
            {
                if (a.StartsWith("/D=", StringComparison.OrdinalIgnoreCase)) inst.Cartella = a.Substring(3).Trim('"');
                if (a.Equals("/NODESKTOP", StringComparison.OrdinalIgnoreCase)) inst.CollegamentoDesktop = false;
            }

            if (silenziosa)
            {
                try { inst.Installa(null); return 0; }
                catch (Exception ex) { Prodotto.Scrivi("ERRORE: " + ex); return 1; }
            }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new FinestraSetup(inst));
            return 0;
        }
    }
}
