# TEST DEFINITIVO - tutto cio che conta per una macchina da gaming
$ErrorActionPreference='Continue'
$NIC='Ethernet'
$fail = @()   # elenco dei problemi trovati

function Hdr($t){ Write-Host ""; Write-Host ("=" * 70); Write-Host "  $t"; Write-Host ("=" * 70) }

function Measure-Ping {
    param([string]$Target,[int]$Count,[string]$Label)
    $out = ping -n $Count $Target 2>$null
    $v=@(); $sub=0
    foreach($l in $out){
        if($l -match '^\s*(Risposta da|Reply from)'){
            if($l -match '(?:durata|time)\s*<\s*\d+\s*ms'){ $v += 0; $sub++ }
            elseif($l -match '(?:durata|time)\s*=\s*(\d+)\s*ms'){ $v += [int]$matches[1] }
        }
    }
    if($v.Count -eq 0){ Write-Host ("  {0,-22} ICMP bloccato" -f $Label); return $null }
    $lost=$Count-$v.Count
    $pct=[math]::Round(($lost/$Count)*100,2)
    Write-Host ("  {0,-22} min={1,3}  medio={2,6}  max={3,3}  persi={4}/{5} ({6}%)" -f `
        $Label,($v|Measure-Object -Minimum).Minimum,[math]::Round(($v|Measure-Object -Average).Average,2),
        ($v|Measure-Object -Maximum).Maximum,$lost,$Count,$pct)
    return ,$v
}

# ---------------------------------------------------------------
Hdr "1. PERDITA PACCHETTI SUL LUNGO PERIODO (200 invii)"
# ---------------------------------------------------------------
$r = Measure-Ping -Target '1.1.1.1' -Count 200 -Label 'Cloudflare (200x)'
if($r){
  $lost = 200 - $r.Count
  if($lost -eq 0){ Write-Host "  ==> ZERO perdita su 200 pacchetti" }
  else { Write-Host "  ==> ATTENZIONE: $lost pacchetti persi"; $script:fail += "Perdita pacchetti: $lost/200" }
}

# ---------------------------------------------------------------
Hdr "2. UDP - IL PROTOCOLLO DEI GIOCHI E DELLA VOCE DISCORD"
# ---------------------------------------------------------------
# Query DNS reali via UDP: se l'MTU o un filtro rompessero UDP, si vedrebbe qui.
$udpOk=0; $udpFail=0; $times=@()
foreach($srv in @('1.1.1.1','8.8.8.8','9.9.9.9')){
  for($i=0;$i -lt 4;$i++){
    try{
      $u = New-Object System.Net.Sockets.UdpClient
      $u.Client.ReceiveTimeout = 3000
      $u.Connect($srv,53)
      # query DNS minimale per "discord.com" tipo A
      $q = [byte[]]@(0x12,0x34, 0x01,0x00, 0x00,0x01, 0x00,0x00, 0x00,0x00, 0x00,0x00,
                     7,100,105,115,99,111,114,100, 3,99,111,109, 0, 0x00,0x01, 0x00,0x01)
      $sw=[Diagnostics.Stopwatch]::StartNew()
      [void]$u.Send($q,$q.Length)
      $ep = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any,0)
      $resp = $u.Receive([ref]$ep)
      $sw.Stop()
      if($resp.Length -gt 12){ $udpOk++; $times += $sw.Elapsed.TotalMilliseconds }
      else { $udpFail++ }
      $u.Close()
    } catch { $udpFail++; try{$u.Close()}catch{} }
  }
}
Write-Host ("  Query UDP riuscite : {0}" -f $udpOk)
Write-Host ("  Query UDP fallite  : {0}" -f $udpFail)
if($times.Count){ Write-Host ("  Tempo medio        : {0} ms" -f [math]::Round(($times|Measure-Object -Average).Average,2)) }
if($udpFail -gt 0){ $fail += "UDP: $udpFail query fallite" } else { Write-Host "  ==> UDP PIENAMENTE FUNZIONANTE" }

# ---------------------------------------------------------------
Hdr "3. RISOLUZIONE DNS (velocita, a cache vuota)"
# ---------------------------------------------------------------
ipconfig /flushdns | Out-Null
$dom = @('discord.com','steamcommunity.com','live.twitch.tv','epicgames.com','riotgames.com','api.epicgames.dev')
$dtot=@()
foreach($d in $dom){
  $sw=[Diagnostics.Stopwatch]::StartNew()
  try{ $null = Resolve-DnsName $d -Type A -DnsOnly -EA Stop; $sw.Stop()
       $ms=[math]::Round($sw.Elapsed.TotalMilliseconds,0); $dtot+=$ms
       Write-Host ("  {0,-24} {1,5} ms" -f $d,$ms) }
  catch{ $sw.Stop(); Write-Host ("  {0,-24} FALLITA" -f $d); $fail += "DNS fallito: $d" }
}
if($dtot.Count){ Write-Host ("  ==> Media: {0} ms" -f [math]::Round(($dtot|Measure-Object -Average).Average,0)) }

# ---------------------------------------------------------------
Hdr "4. PORTE DEI SERVIZI DI GIOCO (raggiungibilita TCP)"
# ---------------------------------------------------------------
$ports = @(
 @('Discord API','discord.com',443), @('Discord Gateway','gateway.discord.gg',443),
 @('Steam Web','steamcommunity.com',443), @('Steam CM','cm2-mil1.cm.steampowered.com',27017),
 @('Twitch Ingest','live.twitch.tv',443), @('Epic','epicgames.com',443), @('Riot','riotgames.com',443)
)
foreach($p in $ports){
  $sw=[Diagnostics.Stopwatch]::StartNew()
  try{
    $c = New-Object Net.Sockets.TcpClient
    $ok = $c.ConnectAsync($p[1],$p[2]).Wait(4000)
    $sw.Stop()
    if($ok -and $c.Connected){ Write-Host ("  {0,-18} {1,-34} APERTA  ({2} ms)" -f $p[0],"$($p[1]):$($p[2])",[math]::Round($sw.Elapsed.TotalMilliseconds,0)) }
    else { Write-Host ("  {0,-18} {1,-34} CHIUSA/TIMEOUT" -f $p[0],"$($p[1]):$($p[2])") }
    $c.Close()
  } catch { $sw.Stop(); Write-Host ("  {0,-18} {1,-34} ERRORE" -f $p[0],"$($p[1]):$($p[2])") }
}

# ---------------------------------------------------------------
Hdr "5. TIPO DI NAT / CGNAT  (conta per il matchmaking)"
# ---------------------------------------------------------------
$pub=$null
foreach($svc in @('https://api.ipify.org','https://ifconfig.me/ip','https://icanhazip.com')){
  try{ $pub = (& curl.exe -s --max-time 8 $svc).Trim(); if($pub -match '^\d+\.\d+\.\d+\.\d+$'){ break } }catch{}
}
if($pub -match '^(\d+)\.(\d+)\.'){
  $o1=[int]$matches[1]; $o2=[int]$matches[2]
  $masked = "$o1.$o2.x.x"
  Write-Host ("  IP pubblico          : {0}  (mascherato)" -f $masked)
  $cg = ($o1 -eq 100 -and $o2 -ge 64 -and $o2 -le 127)
  $priv = ($o1 -eq 10) -or ($o1 -eq 192 -and $o2 -eq 168) -or ($o1 -eq 172 -and $o2 -ge 16 -and $o2 -le 31)
  if($cg){ Write-Host "  ==> CGNAT RILEVATO: puo' causare NAT strict e problemi di matchmaking"; $fail += "CGNAT attivo" }
  elseif($priv){ Write-Host "  ==> IP privato: sei dietro un doppio NAT"; $fail += "Doppio NAT" }
  else { Write-Host "  ==> IP PUBBLICO VERO: nessun CGNAT, NAT aperto lato ISP" }
} else { Write-Host "  Impossibile determinare l'IP pubblico" }

Write-Host ""
Write-Host "  --- primi hop del percorso ---"
$tr = tracert -d -h 6 -w 1000 1.1.1.1 2>$null
$hop=0
foreach($l in $tr){
  if($l -match '^\s*(\d+)\s'){
    $hop++
    if($l -match '(\d+\.\d+\.\d+\.\d+)'){
      $ip=$matches[1]
      $isPriv = $ip -match '^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.)'
      Write-Host ("   hop {0}: {1} {2}" -f $hop,$ip,$(if($isPriv){'(privato)'}else{''}))
    } else { Write-Host ("   hop {0}: nessuna risposta" -f $hop) }
  }
}

# ---------------------------------------------------------------
Hdr "6. STATO FINALE DELLA CONFIGURAZIONE"
# ---------------------------------------------------------------
$ifc=Get-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4
$ad=Get-NetAdapter -Name $NIC
$mm=Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile'
$ifp="HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$($ad.InterfaceGuid)"
$nag=Get-ItemProperty $ifp -EA SilentlyContinue
$pnp=(Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\0000' -EA SilentlyContinue).PnPCapabilities
$os=Get-CimInstance Win32_OperatingSystem
$up=(Get-Date)-$os.LastBootUpTime
$s=Get-NetAdapterStatistics -Name $NIC

$chk = @()
$chk += [PSCustomObject]@{Voce='Link';Valore="$($ad.LinkSpeed)";Atteso='2.5 Gbps';Esito=$(if($ad.LinkSpeed -match '2.5'){'OK'}else{'X'})}
$chk += [PSCustomObject]@{Voce='MTU';Valore=$ifc.NlMtu;Atteso='1492';Esito=$(if($ifc.NlMtu -eq 1492){'OK'}else{'X'})}
$chk += [PSCustomObject]@{Voce='Metrica';Valore=$ifc.InterfaceMetric;Atteso='5';Esito=$(if($ifc.InterfaceMetric -eq 5){'OK'}else{'X'})}
$chk += [PSCustomObject]@{Voce='Throttling';Valore=$mm.NetworkThrottlingIndex;Atteso='4294967295';Esito=$(if($mm.NetworkThrottlingIndex -eq 4294967295){'OK'}else{'X'})}
$chk += [PSCustomObject]@{Voce='TcpAckFrequency';Valore=$nag.TcpAckFrequency;Atteso='1';Esito=$(if($nag.TcpAckFrequency -eq 1){'OK'}else{'X'})}
$chk += [PSCustomObject]@{Voce='TCPNoDelay';Valore=$nag.TCPNoDelay;Atteso='1';Esito=$(if($nag.TCPNoDelay -eq 1){'OK'}else{'X'})}
$chk += [PSCustomObject]@{Voce='PnPCapabilities';Valore=$pnp;Atteso='24';Esito=$(if($pnp -eq 24){'OK'}else{'X'})}
$chk += [PSCustomObject]@{Voce='Errori scheda';Valore="RX $($s.ReceivedPacketErrors) / TX $($s.OutboundPacketErrors)";Atteso='0 / 0';Esito=$(if($s.ReceivedPacketErrors -eq 0 -and $s.OutboundPacketErrors -eq 0){'OK'}else{'X'})}
$chk += [PSCustomObject]@{Voce='Scartati scheda';Valore="RX $($s.ReceivedDiscardedPackets) / TX $($s.OutboundDiscardedPackets)";Atteso='0 / 0';Esito=$(if($s.ReceivedDiscardedPackets -eq 0 -and $s.OutboundDiscardedPackets -eq 0){'OK'}else{'X'})}
$chk | Format-Table -AutoSize | Out-String | Write-Host

foreach($c in $chk){ if($c.Esito -eq 'X'){ $fail += "Config: $($c.Voce) = $($c.Valore), atteso $($c.Atteso)" } }

Write-Host ("  Uptime: {0}g {1}h {2}m" -f $up.Days,$up.Hours,$up.Minutes)
if($up.TotalMinutes -gt 60){ Write-Host "  ==> RIAVVIO NON ANCORA EFFETTUATO"; $fail += "Riavvio mancante: Nagle e PnPCapabilities scritti ma non operativi" }
else { Write-Host "  ==> Riavvio effettuato: tutte le modifiche operative" }

$d=Get-Content (Join-Path $env:APPDATA "discord\settings.json") -Raw | ConvertFrom-Json
Write-Host ("  Discord audioSubsystem: {0}" -f $d.audioSubsystem)
if($d.audioSubsystem -ne 'standard'){ $fail += "Discord ancora su audio 'experimental' (va cambiato nell'app)" }

$v6 = Get-NetAdapterBinding -Name $NIC -ComponentID ms_tcpip6 -EA SilentlyContinue
Write-Host ("  IPv6 sulla scheda     : {0}" -f $(if($v6.Enabled){'attivo'}else{'disattivato'}))

# ---------------------------------------------------------------
Hdr "7. RIEPILOGO: COSA NON VA ANCORA"
# ---------------------------------------------------------------
if($fail.Count -eq 0){ Write-Host "  NESSUN PROBLEMA RILEVATO." }
else { $i=1; foreach($f in $fail){ Write-Host ("  {0}. {1}" -f $i,$f); $i++ } }
Write-Host ""

