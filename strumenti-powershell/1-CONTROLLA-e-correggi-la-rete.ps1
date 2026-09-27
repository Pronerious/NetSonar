<#
  RIAPPLICA LO STRATO DI RETE
  --------------------------------------------------------------
  Da lanciare DOPO ogni sessione con Winhance, o ogni volta che si
  sospetta che qualcosa abbia toccato la configurazione di rete.

  Riapplica SOLO le impostazioni di rete e latenza. NON tocca il
  backup: '2-ANNULLA-tutto-e-torna-indietro.ps1' e 'COPIA-DI-SICUREZZA-annulla-tutto.ps1'
  restano intatti. E' idempotente: rilanciarlo non fa danni.

  USO (come amministratore):
    .\1-CONTROLLA-e-correggi-la-rete.ps1                 applica e verifica
    .\1-CONTROLLA-e-correggi-la-rete.ps1 -SoloVerifica   controlla senza modificare
    .\1-CONTROLLA-e-correggi-la-rete.ps1 -DisattivaFastStartup   applica e spegne
                                          anche il Fast Startup
#>
param(
  [switch]$SoloVerifica,
  [switch]$DisattivaFastStartup
)

$ErrorActionPreference = 'Continue'
$NIC     = 'Ethernet'
$NICKEY  = 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\0000'
$MMPROF  = 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile'

# --- valori attesi: la configurazione corretta per questa macchina ---
$ATTESI_SCHEDA = [ordered]@{
  '*EEE'                 = '0'      # Energy Efficient Ethernet
  'EnableGreenEthernet'  = '0'      # Green Ethernet
  'GigaLite'             = '0'      # degradava il link
  'PowerSavingMode'      = '0'      # risparmio energetico scheda
  'AdvancedEEE'          = '0'
  '*InterruptModeration' = '0'      # latenza minima
  '*FlowControl'         = '0'      # niente pause frame
  '*RscIPv4'             = '0'      # RSC aggiunge latenza
  '*RscIPv6'             = '0'
  '*ReceiveBuffers'      = '2048'
  '*TransmitBuffers'     = '2048'
  'S5WakeOnLan'          = '0'
}
$MTU_ATTESO     = 1492
$METRICA_ATTESA = 5
$THROTTLE_ATTESO = 4294967295
$PNP_ATTESO      = 24

$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

Write-Host ""
Write-Host "==========================================================="
Write-Host "  RIAPPLICA STRATO DI RETE   -   $(Get-Date -Format 'dd/MM/yyyy HH:mm')"
Write-Host "==========================================================="
if(-not $admin -and -not $SoloVerifica){
  Write-Host "  ATTENZIONE: non sei amministratore. Passo in sola verifica."
  $SoloVerifica = $true
}
Write-Host ("  Modalita: {0}" -f $(if($SoloVerifica){'SOLA VERIFICA (nessuna modifica)'}else{'APPLICA'}))
Write-Host ""

$da_correggere = @()

function Controlla($etichetta,$attuale,$atteso){
  $ok = ("$attuale" -eq "$atteso")
  $simbolo = if($ok){'OK '}else{'DIVERSO'}
  Write-Host ("  [{0,-7}] {1,-28} attuale={2,-12} atteso={3}" -f $simbolo,$etichetta,$attuale,$atteso)
  if(-not $ok){ $script:da_correggere += $etichetta }
  return $ok
}

# ---------------- lettura stato ----------------
Write-Host "--- STATO ATTUALE ---"
$ifc = Get-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4
$ad  = Get-NetAdapter -Name $NIC
$mm  = Get-ItemProperty $MMPROF -EA SilentlyContinue
$ifp = "HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$($ad.InterfaceGuid)"
$nag = Get-ItemProperty $ifp -EA SilentlyContinue
$pnp = (Get-ItemProperty $NICKEY -EA SilentlyContinue).PnPCapabilities

Controlla 'MTU'                    $ifc.NlMtu                  $MTU_ATTESO      | Out-Null
Controlla 'Metrica'                $ifc.InterfaceMetric        $METRICA_ATTESA  | Out-Null
Controlla 'NetworkThrottlingIndex' $mm.NetworkThrottlingIndex  $THROTTLE_ATTESO | Out-Null
Controlla 'TcpAckFrequency'        $(if($null -ne $nag.TcpAckFrequency){$nag.TcpAckFrequency}else{'ASSENTE'}) 1 | Out-Null
Controlla 'TCPNoDelay'             $(if($null -ne $nag.TCPNoDelay){$nag.TCPNoDelay}else{'ASSENTE'})           1 | Out-Null
Controlla 'PnPCapabilities'        $(if($null -ne $pnp){$pnp}else{'ASSENTE'})  $PNP_ATTESO      | Out-Null

foreach($k in $ATTESI_SCHEDA.Keys){
  $p = Get-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword $k -EA SilentlyContinue
  $val = if($p){ [string]$p.RegistryValue[0] } else { 'ASSENTE' }
  Controlla "scheda $k" $val $ATTESI_SCHEDA[$k] | Out-Null
}

Write-Host ""
if($da_correggere.Count -eq 0){
  Write-Host "  ===> TUTTO A POSTO. Nessuna voce da correggere."
} else {
  Write-Host ("  ===> {0} VOCI DA CORREGGERE:" -f $da_correggere.Count)
  $da_correggere | ForEach-Object { Write-Host "        - $_" }
}

if($SoloVerifica){
  Write-Host ""
  Write-Host "  (sola verifica: non ho modificato niente)"
  Write-Host ""
  return
}

# ---------------- applicazione ----------------
Write-Host ""
Write-Host "--- APPLICAZIONE ---"
function Esegui($desc,$blocco){
  try { & $blocco | Out-Null; Write-Host "  [OK]      $desc" }
  catch { Write-Host "  [FALLITO] $desc -> $($_.Exception.Message)" }
}

Esegui "MTU = $MTU_ATTESO"        { netsh interface ipv4 set subinterface "$NIC" mtu=$MTU_ATTESO store=persistent }
Esegui "Metrica = $METRICA_ATTESA" { Set-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4 -InterfaceMetric $METRICA_ATTESA }
Esegui "NetworkThrottlingIndex disattivato" { Set-ItemProperty $MMPROF -Name NetworkThrottlingIndex -Value 0xFFFFFFFF -Type DWord -Force }
Esegui "SystemResponsiveness = 10" { Set-ItemProperty $MMPROF -Name SystemResponsiveness -Value 10 -Type DWord -Force }
Esegui "Nagle off (TcpAckFrequency)" { Set-ItemProperty $ifp -Name TcpAckFrequency -Value 1 -Type DWord -Force }
Esegui "Nagle off (TCPNoDelay)"      { Set-ItemProperty $ifp -Name TCPNoDelay -Value 1 -Type DWord -Force }
Esegui "Delayed ACK off"             { Set-ItemProperty $ifp -Name TcpDelAckTicks -Value 0 -Type DWord -Force }
Esegui "PnPCapabilities = $PNP_ATTESO" { Set-ItemProperty $NICKEY -Name PnPCapabilities -Value $PNP_ATTESO -Type DWord -Force }
Esegui "RSC globale disattivato"     { netsh int tcp set global rsc=disabled }

$serve_restart = $false
foreach($k in $ATTESI_SCHEDA.Keys){
  $p = Get-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword $k -EA SilentlyContinue
  $val = if($p){ [string]$p.RegistryValue[0] } else { $null }
  if($val -ne $ATTESI_SCHEDA[$k]){
    $serve_restart = $true
    $v = $ATTESI_SCHEDA[$k]
    Esegui "scheda $k = $v" { Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword $k -RegistryValue $v -NoRestart -EA Stop }
  }
}

if($DisattivaFastStartup){
  Write-Host ""
  Write-Host "--- FAST STARTUP ---"
  Esegui "Ibernazione e Fast Startup disattivati (libera ~13 GB)" { powercfg /h off }
}

if($serve_restart){
  Write-Host ""
  Write-Host "  Riavvio della scheda (la rete cadra' per qualche secondo)..."
  Esegui "Scheda riavviata" { Restart-NetAdapter -Name $NIC }
  Start-Sleep -Seconds 8
}

# ---------------- verifica finale ----------------
Write-Host ""
Write-Host "--- VERIFICA FINALE ---"
$da_correggere = @()
$ifc = Get-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4
$nag = Get-ItemProperty $ifp -EA SilentlyContinue
$mm  = Get-ItemProperty $MMPROF -EA SilentlyContinue
$pnp = (Get-ItemProperty $NICKEY -EA SilentlyContinue).PnPCapabilities
Controlla 'MTU'                    $ifc.NlMtu                 $MTU_ATTESO      | Out-Null
Controlla 'Metrica'                $ifc.InterfaceMetric       $METRICA_ATTESA  | Out-Null
Controlla 'NetworkThrottlingIndex' $mm.NetworkThrottlingIndex $THROTTLE_ATTESO | Out-Null
Controlla 'TcpAckFrequency'        $nag.TcpAckFrequency       1 | Out-Null
Controlla 'TCPNoDelay'             $nag.TCPNoDelay            1 | Out-Null
Controlla 'PnPCapabilities'        $pnp                       $PNP_ATTESO | Out-Null
foreach($k in $ATTESI_SCHEDA.Keys){
  $p = Get-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword $k -EA SilentlyContinue
  Controlla "scheda $k" $(if($p){[string]$p.RegistryValue[0]}else{'ASSENTE'}) $ATTESI_SCHEDA[$k] | Out-Null
}

Write-Host ""
if($da_correggere.Count -eq 0){ Write-Host "  ===> CONFIGURAZIONE DI RETE RIPRISTINATA AL 100%." }
else { Write-Host ("  ===> ATTENZIONE: {0} voci ancora diverse: {1}" -f $da_correggere.Count,($da_correggere -join ', ')) }
Write-Host ""
Write-Host "  Nota: alcune voci (Nagle, PnPCapabilities) diventano pienamente"
Write-Host "  operative solo dopo un RIAVVIO del PC (non uno spegnimento)."
Write-Host ""

