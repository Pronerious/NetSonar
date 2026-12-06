using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NetSonar.Setup
{
    /// <summary>Quello che installatore e disinstallatore devono sapere allo stesso modo.</summary>
    public static class Prodotto
    {
        public const string Nome = "NetSonar";
        public const string Editore = "Pr0n3";
        public const string Eseguibile = "NetSonar.exe";
        public const string Disinstallatore = "Disinstalla.exe";
        public const string ChiaveDisinstalla = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\NetSonar";
        public const string NomeCollegamento = "NetSonar.lnk";

        public static string Versione
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        public static string CartellaPredefinita =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Nome);

        public static string Registro = Path.Combine(Path.GetTempPath(), "NetSonar-installazione.log");

        public static void Scrivi(string riga)
        {
            try { File.AppendAllText(Registro, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + riga + Environment.NewLine); }
            catch { }
        }

        /// <summary>Chiude le copie di NetSonar avviate da questa cartella, altrimenti il file resta bloccato.</summary>
        public static void ChiudiIstanze(string cartella)
        {
            string atteso = Path.GetFullPath(Path.Combine(cartella, Eseguibile));
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Eseguibile)))
            {
                try
                {
                    string percorso = p.MainModule?.FileName;
                    if (percorso == null || !string.Equals(Path.GetFullPath(percorso), atteso, StringComparison.OrdinalIgnoreCase))
                        continue;
                    Scrivi("Chiudo NetSonar in esecuzione (pid " + p.Id + ")");
                    if (!p.CloseMainWindow() || !p.WaitForExit(4000)) { p.Kill(); p.WaitForExit(4000); }
                }
                catch (Exception ex) { Scrivi("Impossibile chiudere il pid " + p.Id + ": " + ex.Message); }
                finally { p.Dispose(); }
            }
        }

        /// <summary>
        /// Avvia NetSonar SENZA i privilegi dell'installatore: passando da explorer.exe il
        /// programma parte come l'utente normale, come se l'avesse aperto dal menu Start.
        /// </summary>
        public static void AvviaSenzaPrivilegi(string eseguibile)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + eseguibile + "\"") { UseShellExecute = false }); }
            catch (Exception ex) { Scrivi("Avvio non riuscito: " + ex.Message); }
        }

        public static RegistryKey ApriBase(RegistryHive hive) =>
            RegistryKey.OpenBaseKey(hive, Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default);
    }

    /// <summary>Crea collegamenti .lnk con l'interfaccia COM di Windows, senza dipendenze esterne.</summary>
    public static class Collegamento
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        private class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        private interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder f, int c, IntPtr d, int fl);
            void GetIDList(out IntPtr p);
            void SetIDList(IntPtr p);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder n, int c);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string n);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder d, int c);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string d);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder a, int c);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string a);
            void GetHotkey(out short h);
            void SetHotkey(short h);
            void GetShowCmd(out int s);
            void SetShowCmd(int s);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder p, int c, out int i);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string p, int i);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string p, int r);
            void Resolve(IntPtr h, int f);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string f);
        }

        public static void Crea(string fileLnk, string destinazione, string descrizione)
        {
            var link = (IShellLinkW)new ShellLink();
            link.SetPath(destinazione);
            link.SetWorkingDirectory(Path.GetDirectoryName(destinazione));
            link.SetDescription(descrizione);
            link.SetIconLocation(destinazione, 0);
            Directory.CreateDirectory(Path.GetDirectoryName(fileLnk));
            ((IPersistFile)link).Save(fileLnk, true);
            Marshal.FinalReleaseComObject(link);
        }
    }

    /// <summary>Colori e controlli scuri, coerenti con NetSonar.</summary>
    public static class Tema
    {
        public static readonly Color Fondo = Color.FromArgb(10, 15, 21);
        public static readonly Color Superficie = Color.FromArgb(18, 26, 36);
        public static readonly Color Linea = Color.FromArgb(53, 70, 90);
        public static readonly Color Testo = Color.FromArgb(232, 238, 246);
        public static readonly Color Tenue = Color.FromArgb(140, 155, 173);
        public static readonly Color Accento = Color.FromArgb(53, 211, 153);
        public static readonly Color AccentoScuro = Color.FromArgb(21, 128, 92);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr h, int a, ref int v, int s);

        public static void BarraTitoloScura(Form f)
        {
            try { int si = 1; if (DwmSetWindowAttribute(f.Handle, 20, ref si, 4) != 0) DwmSetWindowAttribute(f.Handle, 19, ref si, 4); }
            catch { }
        }

        public static Button Pulsante(string testo, bool primario)
        {
            var b = new Button
            {
                Text = testo, AutoSize = false, Height = 36, Width = 150,
                FlatStyle = FlatStyle.Flat, Cursor = Cursors.Hand,
                BackColor = primario ? Accento : Superficie,
                ForeColor = primario ? Fondo : Testo,
                Font = new Font("Segoe UI", 9.75f, primario ? FontStyle.Bold : FontStyle.Regular),
            };
            b.FlatAppearance.BorderColor = primario ? Accento : Linea;
            b.FlatAppearance.MouseOverBackColor = primario ? Color.FromArgb(80, 225, 172) : Color.FromArgb(26, 37, 50);
            return b;
        }

        public static Label Etichetta(string testo, float dim = 9.75f, bool tenue = true, FontStyle stile = FontStyle.Regular) => new Label
        {
            Text = testo, AutoSize = false, ForeColor = tenue ? Tenue : Testo, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", dim, stile),
        };

        public static CheckBox Spunta(string testo, bool valore) => new CheckBox
        {
            Text = testo, Checked = valore, AutoSize = true, ForeColor = Testo, BackColor = Color.Transparent,
            Font = new Font("Segoe UI", 9.75f), FlatStyle = FlatStyle.Standard,
        };

        /// <summary>Il simbolo sonar, disegnato.</summary>
        public static void DisegnaLogo(Graphics g, Rectangle r)
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            float c = r.X + r.Width / 2f, m = r.Width, cy = r.Y + r.Height / 2f;
            using (var p1 = new Pen(AccentoScuro, Math.Max(1.5f, m / 22)))
                g.DrawEllipse(p1, c - m * 0.39f, cy - m * 0.39f, m * 0.78f, m * 0.78f);
            using (var p2 = new Pen(Accento, Math.Max(1.5f, m / 22)))
                g.DrawEllipse(p2, c - m * 0.25f, cy - m * 0.25f, m * 0.5f, m * 0.5f);
            using (var b = new SolidBrush(Accento))
                g.FillEllipse(b, c - m * 0.11f, cy - m * 0.11f, m * 0.22f, m * 0.22f);
        }
    }
}
