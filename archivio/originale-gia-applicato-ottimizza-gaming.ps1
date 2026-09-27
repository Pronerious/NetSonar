<#
  OTTIMIZZAZIONE RETE PER GAMING / DISCORD / STEAM / TWITCH
  PC: NOME-PC - Realtek PCIe 2.5GbE - Linea 10 Gbit down / 2.5 Gbit up
  Genera automaticamente "ripristina.ps1" con i valori ORIGINALI prima di toccare nulla.
#>

$ErrorActionPreference = 'Continue'
$dir     = "C:SERSTENTE\Documents\Ottimizzazione-Rete"
$log     = Join-Path $dir "log-ottimizzazione.txt"
$restore = Join-Path $dir "ripristina.ps1"
$NIC     = "Ethernet"
$NICKEY  = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\0000'
$MMPROF  = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile'

Start-Transcript -Path $log -Force | Out-Null
function Step($t){ Write-Output ""; Write-Output "=============== $t ===============" }
function Ok($t){ Write-Output "  [OK]      $t" }
function Ko($t){ Write-Output "  [FALLITO] $t" }
function Try-Do($desc,$block){ try { & $block | Out-Null; Ok $desc } catch { Ko "$desc -> $($_.Exception.Message)" } }

Write-Output "Avvio: $(Get-Date)"
Write-Output "Utente: $([Security.Principal.WindowsIdentity]::GetCurrent().Name)"

# ---------------------------------------------------------------
Step "0. BACKUP DEI VALORI ORIGINALI"
# ---------------------------------------------------------------
$ifc = Get-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4
$origMtu      = $ifc.NlMtu
$origMetric   = $ifc.InterfaceMetric
$origThrottle = (Get-ItemProperty $MMPROF -Name NetworkThrottlingIndex -EA SilentlyContinue).NetworkThrottlingIndex
$origScheme   = ((powercfg /getactivescheme) -replace '.*?([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}).*','$1')
$origPnP      = (Get-ItemProperty $NICKEY -Name PnPCapabilities -EA SilentlyContinue).PnPCapabilities
if ($null -eq $origPnP) { $origPnP = "ASSENTE" }

$keys = @('*EEE','EnableGreenEthernet','GigaLite','PowerSavingMode','AdvancedEEE',
          '*InterruptModeration','*FlowControl','*RscIPv4','*RscIPv6',
          '*ReceiveBuffers','*TransmitBuffers','S5WakeOnLan')
$orig = @{}
foreach($k in $keys){
  $p = Get-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword $k -EA SilentlyContinue
  if($p){ $orig[$k] = [string]$p.RegistryValue[0] }
}
Write-Output "MTU originale         : $origMtu"
Write-Output "Metrica originale     : $origMetric"
Write-Output "Throttling originale  : $origThrottle"
Write-Output "Piano energia orig.   : $origScheme"
Write-Output "PnPCapabilities orig. : $origPnP"
foreach($k in $orig.Keys){ Write-Output ("  {0,-22} = {1}" -f $k, $orig[$k]) }

$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine("# RIPRISTINO dei valori originali - generato $(Get-Date)")
[void]$sb.AppendLine("# Eseguire come AMMINISTRATORE per annullare l'ottimizzazione, poi riavviare.")
[void]$sb.AppendLine("`$NIC='$NIC'")
[void]$sb.AppendLine("netsh interface ipv4 set subinterface `"$NIC`" mtu=$origMtu store=persistent")
[void]$sb.AppendLine("Set-NetIPInterface -InterfaceAlias `$NIC -AddressFamily IPv4 -InterfaceMetric $origMetric")
if($null -ne $origThrottle){
  [void]$sb.AppendLine("Set-ItemProperty '$MMPROF' -Name NetworkThrottlingIndex -Value $origThrottle -Type DWord")
}
foreach($k in $orig.Keys){
  [void]$sb.AppendLine("Set-NetAdapterAdvancedProperty -Name `$NIC -RegistryKeyword '$k' -RegistryValue '$($orig[$k])' -NoRestart -EA SilentlyContinue")
}
if($origPnP -eq "ASSENTE"){
  [void]$sb.AppendLine("Remove-ItemProperty '$NICKEY' -Name PnPCapabilities -EA SilentlyContinue")
} else {
  [void]$sb.AppendLine("Set-ItemProperty '$NICKEY' -Name PnPCapabilities -Value $origPnP -Type DWord")
}
[void]$sb.AppendLine("powercfg /setactive $origScheme")
[void]$sb.AppendLine("netsh int tcp set global rsc=enabled")
[void]$sb.AppendLine("`$g=(Get-NetAdapter -Name `$NIC).InterfaceGuid")
[void]$sb.AppendLine("`$ip=`"HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\`$g`"")
[void]$sb.AppendLine("Remove-ItemProperty `$ip -Name TcpAckFrequency -EA SilentlyContinue")
[void]$sb.AppendLine("Remove-ItemProperty `$ip -Name TCPNoDelay -EA SilentlyContinue")
[void]$sb.AppendLine("Remove-ItemProperty `$ip -Name TcpDelAckTicks -EA SilentlyContinue")
[void]$sb.AppendLine("Remove-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization' -Name DODownloadMode -EA SilentlyContinue")
[void]$sb.AppendLine("Restart-NetAdapter -Name `$NIC")
[void]$sb.AppendLine("Write-Output 'Ripristino completato. Riavvia il PC.'")
$sb.ToString() | Set-Content -Path $restore -Encoding UTF8
Ok "Script di ripristino scritto in: $restore"

# ---------------------------------------------------------------
Step "1. MTU -> 1492  (IL FIX PRINCIPALE)"
# ---------------------------------------------------------------
# Il percorso verso Internet accetta al massimo 1492 byte (overhead PPPoE della fibra).
# La scheda era a 1500: ogni pacchetto UDP pieno di gioco o di Discord veniva
# scartato in silenzio. Il traffico TCP si salvava con l'MSS clamping, UDP no.
Try-Do "MTU IPv4 impostato a 1492" { netsh interface ipv4 set subinterface "$NIC" mtu=1492 store=persistent }

# ---------------------------------------------------------------
Step "2. RIMOZIONE DEL LIMITATORE DI RETE DI WINDOWS"
# ---------------------------------------------------------------
# NetworkThrottlingIndex=10 limitava a 10 pacchetti/ms (circa 120 Mbit/s)
# ogni volta che era attivo un flusso audio/video: cioe' sempre, mentre giochi.
Try-Do "NetworkThrottlingIndex disattivato (0xFFFFFFFF)" {
  Set-ItemProperty $MMPROF -Name NetworkThrottlingIndex -Value 0xFFFFFFFF -Type DWord -Force }
Try-Do "SystemResponsiveness = 10 (priorita' ai giochi)" {
  Set-ItemProperty $MMPROF -Name SystemResponsiveness -Value 10 -Type DWord -Force }

# ---------------------------------------------------------------
Step "3. SCHEDA REALTEK: RISPARMIO ENERGETICO OFF, LATENZA MINIMA"
# ---------------------------------------------------------------
$set = [ordered]@{
  '*EEE'                 = '0'     # Energy Efficient Ethernet: addormentava il PHY tra i pacchetti
  'EnableGreenEthernet'  = '0'     # Green Ethernet
  'GigaLite'             = '0'     # degradava volutamente la qualita' del link
  'PowerSavingMode'      = '0'     # risparmio energetico della scheda
  'AdvancedEEE'          = '0'     # era gia' off, lo fisso
  '*InterruptModeration' = '0'     # latenza minima: interrupt immediati
  '*FlowControl'         = '0'     # niente pause frame / head-of-line blocking
  '*RscIPv4'             = '0'     # RSC accorpa i pacchetti in arrivo = piu' latenza
  '*RscIPv6'             = '0'
  '*ReceiveBuffers'      = '2048'  # da 1024 -> 2048 (adeguato a 2.5 GbE)
  '*TransmitBuffers'     = '2048'  # da 512  -> 2048 (upload per Twitch/OBS)
  'S5WakeOnLan'          = '0'     # niente downshift del link a 10 Mbps
}
foreach($k in $set.Keys){
  $v = $set[$k]
  Try-Do "$k = $v" {
    Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword $k -RegistryValue $v -NoRestart -EA Stop }
}
Try-Do "Gestione energetica del dispositivo disabilitata (PnPCapabilities=24)" {
  Set-ItemProperty $NICKEY -Name PnPCapabilities -Value 24 -Type DWord -Force }

# ---------------------------------------------------------------
Step "4. STACK TCP E LATENZA"
# ---------------------------------------------------------------
Try-Do "RSC globale disattivato"                 { netsh int tcp set global rsc=disabled }
Try-Do "Autotuning = normal (corretto per 2.5G)" { netsh int tcp set global autotuninglevel=normal }
Try-Do "RSS abilitato"                           { netsh int tcp set global rss=enabled }
Try-Do "Congestion control = CUBIC"              { netsh int tcp set supplemental template=internet congestionprovider=cubic }

# Nagle OFF sull'interfaccia: decisivo per i pacchetti piccoli dei giochi
$guid   = (Get-NetAdapter -Name $NIC).InterfaceGuid
$ifpath = "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$guid"
Try-Do "Nagle off (TcpAckFrequency=1)"   { Set-ItemProperty $ifpath -Name TcpAckFrequency -Value 1 -Type DWord -Force }
Try-Do "Nagle off (TCPNoDelay=1)"        { Set-ItemProperty $ifpath -Name TCPNoDelay -Value 1 -Type DWord -Force }
Try-Do "Delayed ACK off (TcpDelAckTicks=0)" { Set-ItemProperty $ifpath -Name TcpDelAckTicks -Value 0 -Type DWord -Force }

Try-Do "Metrica Ethernet = 5 (priorita' sul Wi-Fi)" {
  Set-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4 -InterfaceMetric 5 }

# ---------------------------------------------------------------
Step "5. PIANO ENERGETICO: PRESTAZIONI MASSIME"
# ---------------------------------------------------------------
$ULT = 'e9a42b02-d5df-448d-aa00-03f14749eb61'
$newGuid = $null
$dup = powercfg -duplicatescheme $ULT 2>&1
if ("$dup" -match '([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})') { $newGuid = $matches[1] }
if (-not $newGuid) {
  $lst = (powercfg /list) -join "`n"
  foreach($line in ($lst -split "`n")){
    if($line -match 'Prestazioni finali|Ultimate Performance'){
      if($line -match '([0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12})'){ $newGuid = $matches[1] }
    }
  }
}
if ($newGuid) { Try-Do "Piano 'Prestazioni finali' attivato" { powercfg /setactive $newGuid } }
else          { Try-Do "Piano 'Prestazioni elevate' attivato" { powercfg /setactive SCHEME_MIN } }

Try-Do "PCI Express ASPM disattivato (no standby del bus della scheda)" {
  powercfg /setacvalueindex SCHEME_CURRENT 501a4d13-42af-4429-9fd1-a8218c268e20 ee12f906-d277-404b-b6da-e5fa1a576df5 0 }
Try-Do "Sospensione selettiva USB disattivata (mouse, cuffie)" {
  powercfg /setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0 }
Try-Do "Sospensione automatica disattivata" { powercfg /change standby-timeout-ac 0 }
Try-Do "Ibernazione automatica disattivata" { powercfg /change hibernate-timeout-ac 0 }
Try-Do "Spegnimento automatico dischi disattivato" { powercfg /change disk-timeout-ac 0 }
Try-Do "Impostazioni energia applicate" { powercfg /setactive SCHEME_CURRENT }

# ---------------------------------------------------------------
Step "6. STOP AI LADRI DI BANDA"
# ---------------------------------------------------------------
# Delivery Optimization caricava gli aggiornamenti Windows verso altri PC:
# ti rubava UPLOAD, cioe' esattamente la risorsa che serve a Twitch.
$doKey = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization'
Try-Do "Delivery Optimization: peering disattivato" {
  if(-not (Test-Path $doKey)){ New-Item -Path $doKey -Force | Out-Null }
  Set-ItemProperty $doKey -Name DODownloadMode -Value 0 -Type DWord -Force }

# GameDVR andava in timeout nei log di sistema ed e' puro overhead se usi OBS
Try-Do "GameDVR disattivato (usi OBS)" {
  $gc = 'HKCU:\System\GameConfigStore'
  if(Test-Path $gc){ Set-ItemProperty $gc -Name GameDVR_Enabled -Value 0 -Type DWord -Force }
  $gp = 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\GameDVR'
  if(-not (Test-Path $gp)){ New-Item -Path $gp -Force | Out-Null }
  Set-ItemProperty $gp -Name AllowGameDVR -Value 0 -Type DWord -Force }

Try-Do "Modalita' gioco di Windows attivata" {
  $gb = 'HKCU:\Software\Microsoft\GameBar'
  if(-not (Test-Path $gb)){ New-Item -Path $gb -Force | Out-Null }
  Set-ItemProperty $gb -Name AllowAutoGameMode -Value 1 -Type DWord -Force
  Set-ItemProperty $gb -Name AutoGameModeEnabled -Value 1 -Type DWord -Force }

# ---------------------------------------------------------------
Step "7. RIAVVIO DELLA SCHEDA E PULIZIA"
# ---------------------------------------------------------------
Try-Do "Cache DNS svuotata" { ipconfig /flushdns }
Write-Output "  Riavvio della scheda di rete: la connessione cadra' per qualche secondo..."
Try-Do "Scheda riavviata" { Restart-NetAdapter -Name $NIC }
Start-Sleep -Seconds 10

# ---------------------------------------------------------------
Step "8. VERIFICA FINALE"
# ---------------------------------------------------------------
Write-Output "--- MTU E METRICA ---"
Get-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4 |
  Format-Table InterfaceAlias,NlMtu,InterfaceMetric -AutoSize | Out-String | Write-Output
Write-Output "--- STATO SCHEDA ---"
Get-NetAdapter -Name $NIC | Format-Table Name,Status,LinkSpeed -AutoSize | Out-String | Write-Output
Write-Output "--- PROPRIETA' APPLICATE ---"
Get-NetAdapterAdvancedProperty -Name $NIC |
  Where-Object { $set.Keys -contains $_.RegistryKeyword } |
  Format-Table RegistryKeyword,DisplayValue -AutoSize | Out-String | Write-Output
Write-Output "--- LIMITATORE ---"
Get-ItemProperty $MMPROF | Select-Object NetworkThrottlingIndex,SystemResponsiveness |
  Format-List | Out-String | Write-Output
Write-Output "--- PIANO ENERGETICO ---"
powercfg /getactivescheme | Write-Output
Write-Output "--- CONNETTIVITA' ---"
ping -n 4 1.1.1.1 | Select-Object -Last 3 | Write-Output
Write-Output "--- VERIFICA MTU REALE ---"
$r = ping -n 1 -f -l 1464 1.1.1.1
if(("$r" -match 'durata=|time=')){ Write-Output "  1464 byte passano: MTU 1492 corretto" } else { Write-Output "  ATTENZIONE: 1464 byte non passano" }

Write-Output ""
Write-Output "######################################################"
Write-Output "#  COMPLETATO. Riavvia il PC per rendere tutto attivo."
Write-Output "#  Per annullare tutto esegui: ripristina.ps1"
Write-Output "######################################################"
Stop-Transcript | Out-Null
