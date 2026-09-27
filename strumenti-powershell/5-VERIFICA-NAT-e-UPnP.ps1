# Verifica NAT / CGNAT / UPnP - determinante per il tipo di NAT nei giochi
$ErrorActionPreference='SilentlyContinue'

Write-Host "=== 1. SCOPERTA UPnP DEL ROUTER (SSDP) ==="
$loc = $null
try{
  $u = New-Object System.Net.Sockets.UdpClient
  $u.Client.ReceiveTimeout = 4000
  $u.Client.SetSocketOption([System.Net.Sockets.SocketOptionLevel]::Socket,[System.Net.Sockets.SocketOptionName]::ReuseAddress,$true)
  $msg = "M-SEARCH * HTTP/1.1`r`nHOST: 239.255.255.250:1900`r`nMAN: `"ssdp:discover`"`r`nMX: 2`r`nST: urn:schemas-upnp-org:device:InternetGatewayDevice:1`r`n`r`n"
  $b = [Text.Encoding]::ASCII.GetBytes($msg)
  $ep = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Parse("239.255.255.250"),1900)
  [void]$u.Send($b,$b.Length,$ep)
  $deadline = (Get-Date).AddSeconds(5)
  while((Get-Date) -lt $deadline -and -not $loc){
    try{
      $rep = New-Object System.Net.IPEndPoint([System.Net.IPAddress]::Any,0)
      $data = $u.Receive([ref]$rep)
      $txt = [Text.Encoding]::ASCII.GetString($data)
      if($txt -match '(?im)^LOCATION:\s*(\S+)'){ $loc = $matches[1]; Write-Host "  Router UPnP trovato: $($rep.Address)" ; Write-Host "  Descrittore: $loc" }
    }catch{ break }
  }
  $u.Close()
}catch{ Write-Host "  errore SSDP: $($_.Exception.Message)" }

if(-not $loc){
  Write-Host "  ==> UPnP NON RILEVATO sul router."
  Write-Host "      Significa: UPnP disattivato oppure il router non lo espone."
  Write-Host "      Per i giochi questo di solito porta a NAT Moderato/Strict."
}

$wan = $null
if($loc){
  Write-Host ""
  Write-Host "=== 2. INDIRIZZO WAN DEL ROUTER (via UPnP) ==="
  try{
    $xml = [xml](& curl.exe -s --max-time 6 $loc)
    $base = ([uri]$loc).Scheme + "://" + ([uri]$loc).Authority
    $ctrl = $null
    foreach($svc in $xml.GetElementsByTagName("service")){
      if($svc.serviceType -match 'WANIPConnection|WANPPPConnection'){ $ctrl = $svc.controlURL; $stype = $svc.serviceType; break }
    }
    if($ctrl){
      if($ctrl -notmatch '^https?://'){ if($ctrl -notmatch '^/'){ $ctrl = "/$ctrl" }; $ctrl = $base + $ctrl }
      Write-Host "  Servizio: $stype"
      $soap = '<?xml version="1.0"?><s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/" s:encodingStyle="http://schemas.xmlsoap.org/soap/encoding/"><s:Body><u:GetExternalIPAddress xmlns:u="' + $stype + '"></u:GetExternalIPAddress></s:Body></s:Envelope>'
      $resp = & curl.exe -s --max-time 8 -X POST -H "Content-Type: text/xml; charset=`"utf-8`"" -H "SOAPAction: `"$stype#GetExternalIPAddress`"" --data-raw $soap $ctrl
      if($resp -match '<NewExternalIPAddress>([^<]*)</NewExternalIPAddress>'){
        $wan = $matches[1]
        Write-Host "  IP WAN del router: $wan"
      } else { Write-Host "  risposta UPnP non interpretabile" }
    } else { Write-Host "  nessun servizio WANIPConnection esposto" }
  }catch{ Write-Host "  errore UPnP: $($_.Exception.Message)" }
}

Write-Host ""
Write-Host "=== 3. CONFRONTO WAN vs IP PUBBLICO ==="
$pub = (& curl.exe -s --max-time 8 https://api.ipify.org).Trim()
Write-Host ("  IP pubblico visto da Internet : {0}" -f $(if($pub -match '^(\d+)\.(\d+)\.'){"$($matches[1]).$($matches[2]).x.x"}else{'?'}))
if($wan){
  Write-Host ("  IP WAN del tuo router         : {0}" -f $(if($wan -match '^(\d+)\.(\d+)\.'){"$($matches[1]).$($matches[2]).x.x"}else{$wan}))
  $isCg = $wan -match '^100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.'
  $isPriv = $wan -match '^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)'
  if($isCg){ Write-Host "  ==> CGNAT CONFERMATO: il router ha un indirizzo 100.64/10." }
  elseif($isPriv){ Write-Host "  ==> DOPPIO NAT: il router ha un indirizzo privato." }
  elseif($wan -eq $pub){ Write-Host "  ==> NAT APERTO: il router ha direttamente l'IP pubblico. Ottimo per il gaming." }
  else { Write-Host "  ==> WAN e IP pubblico diversi: probabile NAT dell'operatore." }
} else {
  Write-Host "  IP WAN del router: non determinabile senza UPnP"
  Write-Host "  ==> Da verificare a mano nel pannello del router (voce 'WAN' o 'Stato connessione')."
}

Write-Host ""
Write-Host "=== 4. INDIZIO DAL PERCORSO ==="
Write-Host "  Il secondo hop del traceroute era 100.65.255.255, che appartiene"
Write-Host "  alla gamma 100.64.0.0/10 riservata al Carrier-Grade NAT."
Write-Host "  Se l'IP WAN del router e' anch'esso in quella gamma, il port forwarding"
Write-Host "  non funziona e alcuni giochi segnaleranno NAT Moderato o Strict."
