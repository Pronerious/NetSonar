using System.Globalization;
using Avalonia;
using NetSonar.Core;

namespace NetSonar.App;

internal static class Program
{
    /// <summary>Uguale al nome del file .desktop: è così che KDE abbina la finestra alla sua icona.</summary>
    private const string IdApplicazione = "io.github.pronerious.netsonar";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.FirstOrDefault() is "--version" or "-V")
        {
            Console.WriteLine($"{Identita.Nome} {Identita.Versione}");
            return 0;
        }

        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("it-IT");
        return Costruisci().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Wayland nativo quando la sessione lo offre, altrimenti X11.</summary>
    private static AppBuilder Costruisci() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .UseWaylandWithFallback()
        .With(new WaylandPlatformOptions { AppId = IdApplicazione })
        .WithInterFont();
}
