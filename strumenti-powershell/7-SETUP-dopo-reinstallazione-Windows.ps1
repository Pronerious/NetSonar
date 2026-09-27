<#
================================================================
  SETUP RETE GAMING - PER INSTALLAZIONE PULITA DI WINDOWS
================================================================
  Versione autonoma: NON assume nulla di questa macchina.
  Rileva da solo:
    - quale scheda Ethernet e' attiva (non presume "Ethernet")
    - la sua chiave di registro (non presume "0000")
    - l'MTU reale del collegamento (lo misura, non lo presume)

  Applica poi la configurazione completa e genera lo script di
  ripristino con i valori trovati PRIMA di ogni modifica.

  USO (tasto destro su PowerShell -> Esegui come amministratore):
     .\7-SETUP-dopo-reinstallazione-Windows.ps1

  Opzioni:
     -SoloDiagnosi            misura e basta, non modifica niente
     -DisattivaFastStartup    spegne anche ibernazione e avvio rapido
================================================================
#>
param(
  [switch]$SoloDiagnosi,
  [switch]$DisattivaFastStartup
)

$ErrorActionPreference = 'Continue'
$cartella = if($PSScriptRoot){$PSScriptRoot}else{(Get-Location).Path}
if(-not (Test-Path $cartella)){ New-Item -ItemType Directory -Path $cartella -Force | Out-Null }
$log      = Join-Path $cartella 'log-setup.txt'
$ripristino = Join-Path $cartella '2-ANNULLA-tutto-e-torna-indietro.ps1'

function Titolo($t){ Write-Host ""; Write-Host ("=" * 64); Write-Host "  $t"; Write-Host ("=" * 64) }
function Ok($t){ Write-Host "  [OK]      $t" }
function Ko($t){ Write-Host "  [FALLITO] $t" }
function Esegui($desc,$blocco){ try{ & $blocco | Out-Null; Ok $desc }catch{ Ko "$desc -> $($_.Exception.Message)" } }

Start-Transcript -Path $log -Force | Out-Null
Write-Host "SETUP RETE GAMING - $(Get-Date -Format 'dd/MM/yyyy HH:mm')"

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if(-not $admin -and -not $SoloDiagnosi){
  Write-Host ""
  Write-Host "  SERVE L'AMMINISTRATORE. Passo in sola diagnosi."
  $SoloDiagnosi = $true
}

# ================================================================
Titolo "1. RILEVAMENTO DELLA SCHEDA DI RETE"
# ================================================================
# Sceglie la scheda cablata attiva con l'indirizzo IP: niente nomi fissi.
$candidate = Get-NetAdapter -Physical | Where-Object {
  $_.Status -eq 'Up' -and $_.MediaType -eq '802.3'
} | Sort-Object -Property @{e={[int64]($_.Speed)}} -Descending

if(-not $candidate){
  Write-Host "  Nessuna scheda Ethernet attiva trovata. Interrompo."
  Stop-Transcript | Out-Null; return
}
$NIC = $candidate[0].Name
$ad  = Get-NetAdapter -Name $NIC
Write-Host ("  Scheda scelta : {0}" -f $NIC)
Write-Host ("  Descrizione   : {0}" -f $ad.InterfaceDescription)
Write-Host ("  Velocita link : {0}" -f $ad.LinkSpeed)
Write-Host ("  Driver        : {0}  ({1})" -f $ad.DriverVersion,$ad.DriverDate)
if($candidate.Count -gt 1){
  Write-Host "  Altre schede attive ignorate:"
  $candidate | Select-Object -Skip 1 | ForEach-Object { Write-Host ("    - {0}" -f $_.Name) }
}

# --- trova la chiave di registro della scheda confrontando il nome del driver ---
$NICKEY = $null
$base = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}'
Get-ChildItem $base -EA SilentlyContinue | ForEach-Object {
  $p = Get-ItemProperty $_.PSPath -EA SilentlyContinue
  if($p.DriverDesc -eq $ad.InterfaceDescription){ $script:NICKEY = $_.PSPath }
}
if($NICKEY){ Write-Host ("  Chiave registro: {0}" -f ($NICKEY -replace '.*\\','')) }
else { Write-Host "  Chiave di registro NON trovata: salto PnPCapabilities" }

# ================================================================
Titolo "2. MISURAZIONE DELL'MTU REALE"
# ================================================================
# Cerca con ricerca binaria il pacchetto piu' grande che passa senza
# frammentazione. 28 byte sono l'intestazione IP+ICMP.
$bersaglio = '1.1.1.1'
function Passa($payload){
  $r = ping -n 1 -f -l $payload -w 1500 $bersaglio 2>$null
  return ( ("$r" -match '(?:durata|time)\s*(?:=|<)\s*\d+\s*ms') )
}
Write-Host "  Ricerca in corso (puo' richiedere un minuto)..."
$basso = 1200; $alto = 1472; $migliore = 0
if(Passa 1472){ $migliore = 1472 }
else {
  while($basso -le $alto){
    $medio = [int](($basso + $alto) / 2)
    if(Passa $medio){ $migliore = $medio; $basso = $medio + 1 }
    else { $alto = $medio - 1 }
  }
}
if($migliore -eq 0){
  Write-Host "  Impossibile misurare l'MTU (ICMP bloccato?). Uso 1500 e non lo tocco."
  $MTU = 1500
} else {
  $MTU = $migliore + 28
  Write-Host ("  Payload massimo che passa : {0} byte" -f $migliore)
  Write-Host ("  ==> MTU REALE DEL LINK    : {0}" -f $MTU)
  if($MTU -eq 1500){ Write-Host "      (collegamento pulito, nessun overhead)" }
  elseif($MTU -eq 1492){ Write-Host "      (tipico di fibra/DSL con PPPoE: 8 byte di overhead)" }
  else { Write-Host "      (valore non standard: incapsulamento particolare)" }
}
$mtuAttuale = (Get-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4).NlMtu
Write-Host ("  MTU configurato adesso    : {0}" -f $mtuAttuale)
if($mtuAttuale -ne $MTU){
  Write-Host "  ==> DISALLINEAMENTO: i pacchetti UDP pieni vengono scartati in silenzio."
  Write-Host "      E' la causa classica di crash intermittenti in gioco e in vocale."
}

if($SoloDiagnosi){
  Write-Host ""
  Write-Host "  (sola diagnosi: non ho modificato niente)"
  Stop-Transcript | Out-Null
  return
}

# ================================================================
Titolo "3. BACKUP DEI VALORI ATTUALI"
# ================================================================
$MMPROF = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile'
$ifc = Get-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4
$origMtu = $ifc.NlMtu; $origMetrica = $ifc.InterfaceMetric
$origThr = (Get-ItemProperty $MMPROF -Name NetworkThrottlingIndex -EA SilentlyContinue).NetworkThrottlingIndex
$origPiano = ((powercfg /getactivescheme) -replace '.*?([0-9a-f-]{36}).*','$1')
$origPnP = if($NICKEY){ (Get-ItemProperty $NICKEY -EA SilentlyContinue).PnPCapabilities } else { $null }

$chiavi = @('*EEE','EnableGreenEthernet','GigaLite','PowerSavingMode','AdvancedEEE',
            '*InterruptModeration','*FlowControl','*RscIPv4','*RscIPv6',
            '*ReceiveBuffers','*TransmitBuffers','S5WakeOnLan')
$orig = @{}
foreach($k in $chiavi){
  $p = Get-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword $k -EA SilentlyContinue
  if($p){ $orig[$k] = [string]$p.RegistryValue[0]; Write-Host ("  {0,-24} = {1}" -f $k,$orig[$k]) }
}

$sb = New-Object System.Text.StringBuilder
[void]$sb.AppendLine("# RIPRISTINO - generato $(Get-Date). Eseguire come amministratore.")
[void]$sb.AppendLine("`$NIC='$NIC'")
[void]$sb.AppendLine("netsh interface ipv4 set subinterface `"$NIC`" mtu=$origMtu store=persistent")
[void]$sb.AppendLine("Set-NetIPInterface -InterfaceAlias `$NIC -AddressFamily IPv4 -InterfaceMetric $origMetrica")
if($null -ne $origThr){ [void]$sb.AppendLine("Set-ItemProperty '$MMPROF' -Name NetworkThrottlingIndex -Value $origThr -Type DWord") }
else { [void]$sb.AppendLine("Remove-ItemProperty '$MMPROF' -Name NetworkThrottlingIndex -EA SilentlyContinue") }
foreach($k in $orig.Keys){
  [void]$sb.AppendLine("Set-NetAdapterAdvancedProperty -Name `$NIC -RegistryKeyword '$k' -RegistryValue '$($orig[$k])' -NoRestart -EA SilentlyContinue")
}
if($NICKEY){
  if($null -eq $origPnP){ [void]$sb.AppendLine("Remove-ItemProperty '$NICKEY' -Name PnPCapabilities -EA SilentlyContinue") }
  else { [void]$sb.AppendLine("Set-ItemProperty '$NICKEY' -Name PnPCapabilities -Value $origPnP -Type DWord") }
}
[void]$sb.AppendLine("powercfg /setactive $origPiano")
[void]$sb.AppendLine("netsh int tcp set global rsc=enabled")
[void]$sb.AppendLine("`$g=(Get-NetAdapter -Name `$NIC).InterfaceGuid")
[void]$sb.AppendLine("`$ip=`"HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\`$g`"")
[void]$sb.AppendLine("'TcpAckFrequency','TCPNoDelay','TcpDelAckTicks' | ForEach-Object { Remove-ItemProperty `$ip -Name `$_ -EA SilentlyContinue }")
[void]$sb.AppendLine("Restart-NetAdapter -Name `$NIC")
[void]$sb.AppendLine("Write-Output 'Ripristino completato. Riavvia il PC.'")
$sb.ToString() | Set-Content -Path $ripristino -Encoding UTF8
Ok "Script di ripristino: $ripristino"

# ================================================================
Titolo "4. APPLICAZIONE"
# ================================================================
if($MTU -ne $origMtu){
  Esegui "MTU impostato a $MTU" { netsh interface ipv4 set subinterface "$NIC" mtu=$MTU store=persistent }
} else { Ok "MTU gia' corretto ($MTU)" }

Esegui "Limitatore di rete disattivato" { Set-ItemProperty $MMPROF -Name NetworkThrottlingIndex -Value 0xFFFFFFFF -Type DWord -Force }
Esegui "SystemResponsiveness = 10"      { Set-ItemProperty $MMPROF -Name SystemResponsiveness -Value 10 -Type DWord -Force }

$impostazioni = [ordered]@{
  '*EEE'='0'; 'EnableGreenEthernet'='0'; 'GigaLite'='0'; 'PowerSavingMode'='0'; 'AdvancedEEE'='0'
  '*InterruptModeration'='0'; '*FlowControl'='0'; '*RscIPv4'='0'; '*RscIPv6'='0'
  '*ReceiveBuffers'='2048'; '*TransmitBuffers'='2048'; 'S5WakeOnLan'='0'
}
foreach($k in $impostazioni.Keys){
  $v = $impostazioni[$k]
  if($orig.ContainsKey($k)){
    Esegui "$k = $v" { Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword $k -RegistryValue $v -NoRestart -EA Stop }
  }
}
if($NICKEY){ Esegui "PnPCapabilities = 24" { Set-ItemProperty $NICKEY -Name PnPCapabilities -Value 24 -Type DWord -Force } }

$guid = $ad.InterfaceGuid
$ifp  = "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$guid"
Esegui "Nagle off (TcpAckFrequency)"   { Set-ItemProperty $ifp -Name TcpAckFrequency -Value 1 -Type DWord -Force }
Esegui "Nagle off (TCPNoDelay)"        { Set-ItemProperty $ifp -Name TCPNoDelay -Value 1 -Type DWord -Force }
Esegui "Delayed ACK off"               { Set-ItemProperty $ifp -Name TcpDelAckTicks -Value 0 -Type DWord -Force }
Esegui "Metrica interfaccia = 5"       { Set-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4 -InterfaceMetric 5 }
Esegui "RSC globale disattivato"       { netsh int tcp set global rsc=disabled }
Esegui "Autotuning = normal"           { netsh int tcp set global autotuninglevel=normal }
Esegui "RSS abilitato"                 { netsh int tcp set global rss=enabled }
Esegui "Congestion control = CUBIC"    { netsh int tcp set supplemental template=internet congestionprovider=cubic }

# --- energia ---
$ULT='e9a42b02-d5df-448d-aa00-03f14749eb61'; $nuovo=$null
$d = powercfg -duplicatescheme $ULT 2>&1
if("$d" -match '([0-9a-f-]{36})'){ $nuovo = $matches[1] }
if($nuovo){ Esegui "Piano 'Prestazioni finali' attivato" { powercfg /setactive $nuovo } }
else { Esegui "Piano 'Prestazioni elevate' attivato" { powercfg /setactive SCHEME_MIN } }
Esegui "PCI Express ASPM disattivato" { powercfg /setacvalueindex SCHEME_CURRENT 501a4d13-42af-4429-9fd1-a8218c268e20 ee12f906-d277-404b-b6da-e5fa1a576df5 0 }
Esegui "Sospensione selettiva USB off" { powercfg /setacvalueindex SCHEME_CURRENT 2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 0 }
Esegui "Sospensione automatica off"   { powercfg /change standby-timeout-ac 0 }
Esegui "Spegnimento dischi off"       { powercfg /change disk-timeout-ac 0 }
Esegui "Impostazioni energia applicate" { powercfg /setactive SCHEME_CURRENT }

# --- ladri di banda ---
$doKey='HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization'
Esegui "Delivery Optimization: peering off" {
  if(-not (Test-Path $doKey)){ New-Item -Path $doKey -Force | Out-Null }
  Set-ItemProperty $doKey -Name DODownloadMode -Value 0 -Type DWord -Force }

if($DisattivaFastStartup){ Esegui "Ibernazione e Fast Startup disattivati" { powercfg /h off } }

Esegui "Cache DNS svuotata" { ipconfig /flushdns }
Write-Host "  Riavvio della scheda..."
Esegui "Scheda riavviata" { Restart-NetAdapter -Name $NIC }
Start-Sleep -Seconds 10

# ================================================================
Titolo "5. VERIFICA"
# ================================================================
$ifc = Get-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4
Write-Host ("  MTU        : {0}" -f $ifc.NlMtu)
Write-Host ("  Metrica    : {0}" -f $ifc.InterfaceMetric)
Write-Host ("  Link       : {0}" -f (Get-NetAdapter -Name $NIC).LinkSpeed)
Write-Host ("  Throttling : {0}" -f (Get-ItemProperty $MMPROF).NetworkThrottlingIndex)
powercfg /getactivescheme | Write-Host
Get-NetAdapterAdvancedProperty -Name $NIC |
  Where-Object { $impostazioni.Keys -contains $_.RegistryKeyword } |
  Format-Table RegistryKeyword,DisplayValue -AutoSize | Out-String | Write-Host

Write-Host ""
Write-Host "  ############################################################"
Write-Host "  #  COMPLETATO.  RIAVVIA IL PC (Riavvia, non Arresta).       "
Write-Host "  #  Per annullare: $ripristino"
Write-Host "  ############################################################"
Stop-Transcript | Out-Null



