using System.Diagnostics;

namespace NetSonar.Core;

/// <summary>Piccoli servizi di sistema condivisi da tutti i rilevatori.</summary>
public static class Sistema
{
    /// <summary>Risultato di un processo esterno.</summary>
    public sealed record Uscita(int Codice, string StdOut, string StdErr)
    {
        public bool Ok => Codice == 0;
        public string Tutto => (StdOut + (string.IsNullOrEmpty(StdErr) ? "" : "\n" + StdErr)).Trim();
    }

    /// <summary>
    /// Esegue un programma esterno e ne cattura l'uscita. Gli argomenti passano uno per uno,
    /// senza shell: un nome di rete con spazi o apici non può diventare un comando.
    /// </summary>
    public static async Task<Uscita> EseguiAsync(
        string file, IEnumerable<string> argomenti, int timeoutMs = 30_000, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var a in argomenti) psi.ArgumentList.Add(a);

        // Le uscite si leggono da programma: devono essere sempre in inglese, non nella lingua dell'utente.
        psi.Environment["LC_ALL"] = "C.UTF-8";

        try
        {
            using var p = Process.Start(psi);
            if (p is null) return new Uscita(-1, "", "processo non avviato");
            p.StandardInput.Close();

            var tOut = p.StandardOutput.ReadToEndAsync(CancellationToken.None);
            var tErr = p.StandardError.ReadToEndAsync(CancellationToken.None);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);
            try
            {
                await p.WaitForExitAsync(cts.Token);
            }
            catch (OperationCanceledException)
            {
                try { p.Kill(true); } catch { }
                ct.ThrowIfCancellationRequested();
                return new Uscita(-2, "", $"{file} non ha risposto in tempo");
            }

            return new Uscita(p.ExitCode, await tOut, await tErr);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return new Uscita(-3, "", $"il programma «{file}» non è installato");
        }
    }

    /// <summary>Il contenuto di un file di sistema senza spazi ai bordi; null se non c'è o non si può leggere.</summary>
    public static string? LeggiFile(string percorso)
    {
        // I file di /sys rispondono con un errore quando il valore non ha senso
        // (la velocità di una scheda scollegata): per chi legge equivale a «non c'è».
        try { return File.ReadAllText(percorso).Trim(); }
        catch { return null; }
    }

    public static long LeggiNumero(string percorso, long predefinito = 0) =>
        long.TryParse(LeggiFile(percorso), out long n) ? n : predefinito;

    /// <summary>Un parametro del kernel, con gli spazi multipli ridotti a uno; null se il kernel non lo ha.</summary>
    public static string? Sysctl(string chiave)
    {
        var v = LeggiFile("/proc/sys/" + chiave.Replace('.', '/'));
        return v is null ? null : string.Join(' ', v.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// I nomi dei processi in esecuzione, per riconoscere VPN e filtri di rete.
    /// Il kernel li tronca a 15 caratteri: vanno confrontati per prefisso.
    /// </summary>
    public static HashSet<string> Processi()
    {
        var nomi = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var cartella in Directory.EnumerateDirectories("/proc"))
                if (char.IsAsciiDigit(Path.GetFileName(cartella)[0]) && LeggiFile(cartella + "/comm") is { Length: > 0 } nome)
                    nomi.Add(nome);
        }
        catch { }
        return nomi;
    }

    /// <summary>
    /// Vero se il PC è un portatile. Serve per non proporre come scontate le modifiche
    /// che costano autonomia.
    /// </summary>
    public static bool EPortatile()
    {
        try
        {
            foreach (var d in Directory.EnumerateDirectories("/sys/class/power_supply"))
                // «Device» è la batteria di un mouse o di una cuffia, non del PC.
                if (LeggiFile(d + "/type") == "Battery" && LeggiFile(d + "/scope") != "Device") return true;
        }
        catch { }

        // 8=Portable 9=Laptop 10=Notebook 11=HandHeld 14=SubNotebook 30=Tablet 31=Convertible 32=Detachable
        return LeggiNumero("/sys/class/dmi/id/chassis_type") is 8 or 9 or 10 or 11 or 14 or 30 or 31 or 32;
    }

    /// <summary>Descrizione breve del PC, per il referto.</summary>
    public static string DescriviPc()
    {
        string os = "Linux";
        try
        {
            os = File.ReadLines("/etc/os-release")
                .FirstOrDefault(r => r.StartsWith("PRETTY_NAME=", StringComparison.Ordinal))?
                .Split('=', 2)[1].Trim('"') ?? os;
        }
        catch { }
        string kernel = LeggiFile("/proc/sys/kernel/osrelease") ?? "?";
        return $"{Environment.MachineName} · {os} · kernel {kernel} · {(EPortatile() ? "portatile" : "fisso")}";
    }
}
