using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace NetSonar.Core;

public enum EsitoEco
{
    Risposta,
    /// <summary>La scheda o un router hanno detto che il pacchetto non entra.</summary>
    TroppoGrande,
    Silenzio,
    /// <summary>Il firewall di questo PC ha rifiutato l'invio: tipico del kill switch di una VPN.</summary>
    Bloccato,
}

public readonly record struct Eco(EsitoEco Esito, double Millisecondi = 0);

/// <summary>
/// Un ping senza privilegi e senza chiamare programmi esterni.
///
/// Il Ping di .NET su Linux, da utente normale, non sa mandare pacchetti di dimensione a
/// scelta: si usa quindi il socket ICMP che il kernel concede a tutti (ping_group_range).
/// Permette anche due cose che servono qui: vietare la frammentazione e scegliere
/// da quale scheda uscire, per misurare la linea anche quando c'è una VPN.
/// </summary>
public static class Icmp
{
    // Da linux/in.h e asm-generic/socket.h
    private const int LivelloIp = 0, IpMtuDiscover = 10, PmtuProbe = 3;
    private const int LivelloSocket = 1, SoBindToDevice = 25;

    private static int _sequenza;

    /// <summary>Fa uscire il traffico del socket solo da questa scheda.</summary>
    internal static void Lega(Socket s, string scheda) =>
        s.SetRawSocketOption(LivelloSocket, SoBindToDevice, Encoding.ASCII.GetBytes(scheda + "\0"));

    /// <param name="payload">Byte di dati oltre alle intestazioni IP e ICMP (28 byte).</param>
    /// <param name="scheda">Scheda da cui uscire; null per la strada scelta dal sistema.</param>
    public static async Task<Eco> InviaAsync(
        string bersaglio, int payload, int timeoutMs, string? scheda = null,
        bool nonFrammentare = false, CancellationToken ct = default)
    {
        ushort sequenza = (ushort)Interlocked.Increment(ref _sequenza);
        var pacchetto = new byte[8 + payload];
        pacchetto[0] = 8; // richiesta di eco; identificativo e somma di controllo li mette il kernel
        BinaryPrimitives.WriteUInt16BigEndian(pacchetto.AsSpan(6), sequenza);

        try
        {
            using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Icmp);
            if (scheda is not null) Lega(s, scheda);
            if (nonFrammentare)
                // PROBE e non DO: vieta la frammentazione ignorando il limite che il kernel
                // ricorda da misure precedenti, che falserebbe la ricerca.
                s.SetRawSocketOption(LivelloIp, IpMtuDiscover, BitConverter.GetBytes(PmtuProbe));

            // Collegato: così un «troppo grande» spedito da un router torna come errore su questo socket.
            await s.ConnectAsync(new IPEndPoint(IPAddress.Parse(bersaglio), 0), ct);

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeoutMs);

            long partenza = Stopwatch.GetTimestamp();
            await s.SendAsync(pacchetto, SocketFlags.None, cts.Token);

            var risposta = new byte[pacchetto.Length + 64];
            while (true)
            {
                int n = await s.ReceiveAsync(risposta, SocketFlags.None, cts.Token);
                double ms = Stopwatch.GetElapsedTime(partenza).TotalMilliseconds;
                if (n >= 8 && risposta[0] == 0
                    && BinaryPrimitives.ReadUInt16BigEndian(risposta.AsSpan(6)) == sequenza)
                    return new Eco(EsitoEco.Risposta, ms);
            }
        }
        catch (OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return new Eco(EsitoEco.Silenzio);
        }
        catch (SocketException ex)
        {
            return new Eco(ex.SocketErrorCode switch
            {
                SocketError.MessageSize => EsitoEco.TroppoGrande,
                SocketError.AccessDenied => EsitoEco.Bloccato,
                _ => EsitoEco.Silenzio,
            });
        }
    }
}
