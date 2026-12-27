using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace NetSonar.App;

/// <summary>Una finestra di messaggio nello stile del programma, con uno o due pulsanti.</summary>
public sealed class Dialogo : Window
{
    private Dialogo(string titolo, string testo, string conferma, string? annulla)
    {
        Title = titolo;
        Width = 560;
        SizeToContent = SizeToContent.Height;
        MaxHeight = 640;
        CanResize = false;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var pulsanti = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 22, 0, 0),
        };
        if (annulla is not null) pulsanti.Children.Add(Pulsante(annulla, false));
        var principale = Pulsante(conferma, true);
        principale.Classes.Add("primario");
        pulsanti.Children.Add(principale);

        var contenuto = new DockPanel { Margin = new Thickness(26, 22) };
        var intestazione = new TextBlock { Text = titolo, FontSize = 18, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
        DockPanel.SetDock(intestazione, Dock.Top);
        DockPanel.SetDock(pulsanti, Dock.Bottom);
        contenuto.Children.Add(intestazione);
        contenuto.Children.Add(pulsanti);
        contenuto.Children.Add(new ScrollViewer
        {
            // Selezionabile: un messaggio d'errore serve anche per poterlo copiare.
            Content = new SelectableTextBlock { Text = testo, TextWrapping = TextWrapping.Wrap, LineHeight = 21, Foreground = App.Tinta("bTestoTenue") },
        });
        Content = contenuto;

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(false); };
        // Se si può rinunciare, Invio non deve bastare a confermare.
        Opened += (_, _) => (annulla is null ? principale : (Button)pulsanti.Children[0]).Focus();
    }

    private Button Pulsante(string testo, bool esito)
    {
        var b = new Button { Content = testo, Classes = { "piccolo" } };
        b.Click += (_, _) => Close(esito);
        return b;
    }

    public static Task AvvisaAsync(Window sopra, string titolo, string testo) =>
        new Dialogo(titolo, testo, "Va bene", null).ShowDialog<bool>(sopra);

    public static Task<bool> ChiediAsync(Window sopra, string titolo, string testo, string conferma, string annulla = "Annulla") =>
        new Dialogo(titolo, testo, conferma, annulla).ShowDialog<bool>(sopra);
}
