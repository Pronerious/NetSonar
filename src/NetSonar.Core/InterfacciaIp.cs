using System.Management;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace NetSonar.Core;

/// <summary>
/// I parametri IP di un'interfaccia letti famiglia per famiglia (IPv4 e IPv6 separati),
/// cioè come li vedono netsh e Get-NetIPInterface.
///
/// Esiste per un motivo preciso. L'API gestita di .NET, IPv4InterfaceProperties.Mtu,
/// NON restituisce l'MTU IPv4: restituisce il campo Mtu di GetAdaptersAddresses, che è
/// uno solo per scheda e non segue il valore impostato con
/// «netsh interface ipv4 set subinterface». Abbassato l'MTU IPv4 a 1492, .NET continua
/// a riportare 1500. Fino alla versione 0.2 il programma leggeva da lì: scriveva 1492,
/// rileggeva 1500, concludeva di non esserci riuscito e alla rianalisi riproponeva la
/// stessa correzione all'infinito. Qui si chiede a Windows il valore vero.
/// </summary>
public static class InterfacciaIp
{
    private const int NessunErrore = 0;

    /// <summary>
    /// MTU configurato per una famiglia di indirizzi, in byte. -1 se non leggibile.
    /// Prova l'API nativa e, se fallisce, la stessa informazione via WMI.
    /// </summary>
    public static int LeggiMtu(string guidInterfaccia, int indice, AddressFamily famiglia)
    {
        int mtu = LeggiMtuNativo(guidInterfaccia, famiglia);
        if (mtu > 0) return mtu;
        return indice > 0 ? LeggiMtuWmi(indice, famiglia) : -1;
    }

    /// <summary>Indice dell'interfaccia (quello che netsh accetta al posto del nome). 0 se sconosciuto.</summary>
    public static int Indice(string guidInterfaccia)
    {
        try
        {
            if (!Guid.TryParse(guidInterfaccia, out var guid)) return 0;
            if (ConvertInterfaceGuidToLuid(ref guid, out ulong luid) != NessunErrore) return 0;
            return ConvertInterfaceLuidToIndex(ref luid, out uint indice) == NessunErrore ? (int)indice : 0;
        }
        catch { return 0; }
    }

    /// <summary>Dimensione della struttura nativa: 168 byte attesi. Serve al banco di prova.</summary>
    public static int DimensioneStruttura => Marshal.SizeOf<RigaInterfacciaIp>();

    // ------------------------------------------------------------------

    private static int LeggiMtuNativo(string guidInterfaccia, AddressFamily famiglia)
    {
        try
        {
            if (!Guid.TryParse(guidInterfaccia, out var guid)) return -1;
            if (ConvertInterfaceGuidToLuid(ref guid, out ulong luid) != NessunErrore) return -1;

            // In ingresso bastano famiglia e LUID: Windows riempie il resto.
            var riga = new RigaInterfacciaIp { Famiglia = (ushort)famiglia, Luid = luid };
            if (GetIpInterfaceEntry(ref riga) != NessunErrore) return -1;

            return Plausibile(riga.NlMtu);
        }
        catch { return -1; }
    }

    private static int LeggiMtuWmi(int indice, AddressFamily famiglia)
    {
        try
        {
            int af = famiglia == AddressFamily.InterNetworkV6 ? 23 : 2;
            using var cercatore = new ManagementObjectSearcher(@"root\StandardCimv2",
                $"SELECT NlMtu FROM MSFT_NetIPInterface WHERE InterfaceIndex = {indice} AND AddressFamily = {af}");

            foreach (ManagementObject mo in cercatore.Get())
            {
                using (mo)
                    return Plausibile(Convert.ToUInt32(mo["NlMtu"] ?? 0u));
            }
        }
        catch { }
        return -1;
    }

    /// <summary>Scarta i valori che non possono essere un MTU reale: il loopback dichiara 4294967295.</summary>
    private static int Plausibile(uint mtu) => mtu is >= 68 and <= 65535 ? (int)mtu : -1;

    // ------------------------------------------------------------------
    // Interoperabilità con iphlpapi.dll
    // ------------------------------------------------------------------

    [DllImport("iphlpapi.dll")]
    private static extern int ConvertInterfaceGuidToLuid(ref Guid guid, out ulong luid);

    [DllImport("iphlpapi.dll")]
    private static extern int ConvertInterfaceLuidToIndex(ref ulong luid, out uint indice);

    [DllImport("iphlpapi.dll")]
    private static extern int GetIpInterfaceEntry(ref RigaInterfacciaIp riga);

    /// <summary>
    /// MIB_IPINTERFACE_ROW di netioapi.h, campo per campo. Tutti i campi sono blittabili
    /// (BOOLEAN di Windows è un byte), così la struttura passa per indirizzo senza copie.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RigaInterfacciaIp
    {
        public ushort Famiglia;                         // ADDRESS_FAMILY
        public ulong Luid;                              // NET_LUID
        public uint Indice;                             // NET_IFINDEX
        public uint MaxReassemblySize;
        public ulong InterfaceIdentifier;
        public uint MinRouterAdvertisementInterval;
        public uint MaxRouterAdvertisementInterval;
        public byte AdvertisingEnabled;
        public byte ForwardingEnabled;
        public byte WeakHostSend;
        public byte WeakHostReceive;
        public byte UseAutomaticMetric;
        public byte UseNeighborUnreachabilityDetection;
        public byte ManagedAddressConfigurationSupported;
        public byte OtherStatefulConfigurationSupported;
        public byte AdvertiseDefaultRoute;
        public int RouterDiscoveryBehavior;             // NL_ROUTER_DISCOVERY_BEHAVIOR
        public uint DadTransmits;
        public uint BaseReachableTime;
        public uint RetransmitTime;
        public uint PathMtuDiscoveryTimeout;
        public int LinkLocalAddressBehavior;            // NL_LINK_LOCAL_ADDRESS_BEHAVIOR
        public uint LinkLocalAddressTimeout;
        public IndiciZona ZoneIndices;                  // ULONG[ScopeLevelCount = 16]
        public uint SitePrefixLength;
        public uint Metric;
        public uint NlMtu;
        public byte Connected;
        public byte SupportsWakeUpPatterns;
        public byte SupportsNeighborDiscovery;
        public byte SupportsRouterDiscovery;
        public uint ReachableTime;
        public byte TransmitOffload;                    // NL_INTERFACE_OFFLOAD_ROD: 8 bit in un byte
        public byte ReceiveOffload;
        public byte DisableDefaultRoutes;
    }

    [InlineArray(16)]
    private struct IndiciZona
    {
        private uint _elemento;
    }
}
