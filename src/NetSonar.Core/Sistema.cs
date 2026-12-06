using System.Diagnostics;
using System.Security.Principal;
using System.Text;

namespace NetSonar.Core;

/// <summary>Piccoli servizi di sistema condivisi da tutti i rilevatori.</summary>
public static class Sistema
{
    /// <summary>Vero se il processo corrente ha i privilegi di amministratore.</summary>
    public static bool SiamoAmministratori
    {
        get
        {
            try
            {
                using var id = WindowsIdentity.GetCurrent();
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
            }
            catch { return false; }
        }
    }

    /// <summary>Risultato di un processo esterno.</summary>
    public sealed record Uscita(int Codice, string StdOut, string StdErr)
    {
        public bool Ok => Codice == 0;
        public string Tutto => StdOut + (string.IsNullOrEmpty(StdErr) ? "" : "\n" + StdErr);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern uint GetOEMCP();

    /// <summary>
    /// La codifica con cui scrivono netsh, ipconfig e PowerShell quando l'uscita è
    /// rediretta: la code page OEM del sistema (850 su Windows italiano), non UTF-8.
    /// Leggendola come UTF-8 i messaggi d'errore arrivavano con le lettere accentate
    /// rovinate («DF � attivo»).
    /// </summary>
    private static readonly Lazy<Encoding> CodificaConsole = new(() =>
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding((int)GetOEMCP());
        }
        catch { return Encoding.UTF8; }
    });

    /// <summary>
    /// Esegue un programma esterno e ne cattura l'uscita.
    /// Usato per netsh, powercfg e ping: cose che non hanno una API gestita decente.
    /// </summary>
    public static async Task<Uscita> EseguiAsync(string file, string argomenti, int timeoutMs = 30_000)
    {
        var psi = new ProcessStartInfo
        {
            FileName = file,
            Arguments = argomenti,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = CodificaConsole.Value,
            StandardErrorEncoding = CodificaConsole.Value,
        };

        try
        {
            using var p = Process.Start(psi);
            if (p is null) return new Uscita(-1, "", "processo non avviato");

            var tOut = p.StandardOutput.ReadToEndAsync();
            var tErr = p.StandardError.ReadToEndAsync();

            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                return new Uscita(-2, await tOut, "timeout");
            }

            return new Uscita(p.ExitCode, await tOut, await tErr);
        }
        catch (Exception ex)
        {
            return new Uscita(-3, "", ex.Message);
        }
    }

    /// <summary>
    /// Vero se il PC ha una batteria, cioè è un portatile.
    /// Serve per non toccare mai le impostazioni "a batteria": distruggerebbero l'autonomia.
    /// </summary>
    public static bool EPortatile()
    {
        try
        {
            using var cercatore = new System.Management.ManagementObjectSearcher(
                "SELECT * FROM Win32_Battery");
            foreach (var _ in cercatore.Get()) return true;
        }
        catch { }

        // Secondo controllo: il tipo di telaio dichiarato dal BIOS.
        try
        {
            using var cercatore = new System.Management.ManagementObjectSearcher(
                "SELECT ChassisTypes FROM Win32_SystemEnclosure");
            foreach (System.Management.ManagementObject mo in cercatore.Get())
            {
                if (mo["ChassisTypes"] is ushort[] tipi)
                {
                    // 8=Portable 9=Laptop 10=Notebook 11=HandHeld 14=SubNotebook 30=Tablet 31=Convertible 32=Detachable
                    foreach (var t in tipi)
                        if (t is 8 or 9 or 10 or 11 or 14 or 30 or 31 or 32) return true;
                }
            }
        }
        catch { }

        return false;
    }

    /// <summary>Descrizione breve del PC, per il referto e i log.</summary>
    public static string DescriviPc()
    {
        string os = "Windows";
        try
        {
            using var c = new System.Management.ManagementObjectSearcher(
                "SELECT Caption, Version FROM Win32_OperatingSystem");
            foreach (System.Management.ManagementObject mo in c.Get())
            {
                os = $"{mo["Caption"]} ({mo["Version"]})";
                break;
            }
        }
        catch { }
        return $"{Environment.MachineName} · {os} · {(EPortatile() ? "portatile" : "fisso")}";
    }
}
