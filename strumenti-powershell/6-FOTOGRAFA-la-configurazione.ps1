# SNAPSHOT - fotografa lo stato del sistema in formato confrontabile.
# Uso:  .\6-FOTOGRAFA-la-configurazione.ps1 prima     (poi lanci Winhance)
#       .\6-FOTOGRAFA-la-configurazione.ps1 dopo      (e si confrontano)
param([string]$Etichetta = 'snap')

$ErrorActionPreference='SilentlyContinue'
$NIC='Ethernet'
$base = if($PSScriptRoot){$PSScriptRoot}else{(Get-Location).Path}
$out = Join-Path $base "snapshot-$Etichetta.txt"
$L = New-Object System.Collections.Generic.List[string]
function Add-Riga($k,$v){ $L.Add(("{0} = {1}" -f $k,$v)) }

# --- rete: valori chiave ---
$ifc = Get-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4
$ad  = Get-NetAdapter -Name $NIC
Add-Riga 'rete.MTU'              $ifc.NlMtu
Add-Riga 'rete.Metrica'          $ifc.InterfaceMetric
Add-Riga 'rete.LinkSpeed'        $ad.LinkSpeed
Add-Riga 'rete.DNS'              ((Get-DnsClientServerAddress -InterfaceAlias $NIC -AddressFamily IPv4).ServerAddresses -join ',')

# --- multimedia / limitatore ---
$mm = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile'
Add-Riga 'limit.NetworkThrottlingIndex' $mm.NetworkThrottlingIndex
Add-Riga 'limit.SystemResponsiveness'   $mm.SystemResponsiveness

# --- Nagle sull'interfaccia ---
$ifp = "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$($ad.InterfaceGuid)"
$nag = Get-ItemProperty $ifp
Add-Riga 'nagle.TcpAckFrequency' $(if($null -ne $nag.TcpAckFrequency){$nag.TcpAckFrequency}else{'ASSENTE'})
Add-Riga 'nagle.TCPNoDelay'      $(if($null -ne $nag.TCPNoDelay){$nag.TCPNoDelay}else{'ASSENTE'})
Add-Riga 'nagle.TcpDelAckTicks'  $(if($null -ne $nag.TcpDelAckTicks){$nag.TcpDelAckTicks}else{'ASSENTE'})

# --- proprieta' avanzate della scheda (tutte) ---
Get-NetAdapterAdvancedProperty -Name $NIC | Sort-Object RegistryKeyword | ForEach-Object {
  Add-Riga ("scheda.{0}" -f $_.RegistryKeyword) ($_.RegistryValue -join ',')
}
$pnp = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\0000').PnPCapabilities
Add-Riga 'scheda.PnPCapabilities' $(if($null -ne $pnp){$pnp}else{'ASSENTE'})

# --- TCP globale ---
$tcp = netsh int tcp show global
foreach($r in $tcp){
  if($r -match '^\s*(.+?)\s*:\s*(\S+)\s*$'){
    $k = ($matches[1] -replace '\s+','_')
    Add-Riga ("tcp.{0}" -f $k) $matches[2]
  }
}

# --- energia ---
$sch = (powercfg /getactivescheme) -replace '.*?([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}).*','$1'
Add-Riga 'energia.PianoAttivo' $sch

# --- gaming / policy ---
Add-Riga 'gaming.GameDVR_Enabled'   $(if($null -ne (Get-ItemProperty 'HKCU:\System\GameConfigStore').GameDVR_Enabled){(Get-ItemProperty 'HKCU:\System\GameConfigStore').GameDVR_Enabled}else{'ASSENTE'})
Add-Riga 'gaming.AllowGameDVR'      $(if($null -ne (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\GameDVR').AllowGameDVR){(Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\GameDVR').AllowGameDVR}else{'ASSENTE'})
Add-Riga 'gaming.AutoGameModeEnabled' $(if($null -ne (Get-ItemProperty 'HKCU:\Software\Microsoft\GameBar').AutoGameModeEnabled){(Get-ItemProperty 'HKCU:\Software\Microsoft\GameBar').AutoGameModeEnabled}else{'ASSENTE'})
Add-Riga 'gaming.DODownloadMode'    $(if($null -ne (Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization').DODownloadMode){(Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization').DODownloadMode}else{'ASSENTE'})

# --- servizi rilevanti ---
foreach($s in @('XboxNetApiSvc','XblAuthManager','XblGameSave','GamingServices','GamingServicesNet',
                'SysMain','WSearch','Dnscache','nsi','Dhcp','BFE','mpssvc','DoSvc','NlaSvc','netprofm',
                'WlanSvc','LanmanWorkstation','LanmanServer','Themes','AudioSrv','Audiosrv')){
  $o = Get-Service -Name $s
  Add-Riga ("servizio.{0}" -f $s) $(if($o){"$($o.StartType)/$($o.Status)"}else{'ASSENTE'})
}

# --- binding della scheda ---
Get-NetAdapterBinding -Name $NIC | Sort-Object ComponentID | ForEach-Object {
  Add-Riga ("binding.{0}" -f $_.ComponentID) $_.Enabled
}

$L | Sort-Object | Set-Content -Path $out -Encoding UTF8
Write-Host ("Fotografia '{0}' salvata: {1} voci" -f $Etichetta, $L.Count)
Write-Host ("File: {0}" -f $out)


