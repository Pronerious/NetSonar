# RIPRISTINO dei valori originali - generato 09/12/2026 02:58:54
# Eseguire come AMMINISTRATORE per annullare l'ottimizzazione, poi riavviare.
$NIC='Ethernet'
netsh interface ipv4 set subinterface "Ethernet" mtu=1500 store=persistent
Set-NetIPInterface -InterfaceAlias $NIC -AddressFamily IPv4 -InterfaceMetric 20
Set-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Multimedia\SystemProfile' -Name NetworkThrottlingIndex -Value 10 -Type DWord
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword 'GigaLite' -RegistryValue '1' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword 'AdvancedEEE' -RegistryValue '0' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword '*ReceiveBuffers' -RegistryValue '1024' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword '*RscIPv6' -RegistryValue '1' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword '*TransmitBuffers' -RegistryValue '512' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword '*FlowControl' -RegistryValue '3' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword 'EnableGreenEthernet' -RegistryValue '1' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword '*InterruptModeration' -RegistryValue '1' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword '*RscIPv4' -RegistryValue '1' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword 'PowerSavingMode' -RegistryValue '1' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword 'S5WakeOnLan' -RegistryValue '1' -NoRestart -EA SilentlyContinue
Set-NetAdapterAdvancedProperty -Name $NIC -RegistryKeyword '*EEE' -RegistryValue '1' -NoRestart -EA SilentlyContinue
Remove-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Class\{4d36e972-e325-11ce-bfc1-08002be10318}\0000' -Name PnPCapabilities -EA SilentlyContinue
powercfg /setactive 381b4222-f694-41f0-9685-ff5bb260df2e
netsh int tcp set global rsc=enabled
$g=(Get-NetAdapter -Name $NIC).InterfaceGuid
$ip="HKLM:\SYSTEM\CurrentControlSet\Services\Tcpip\Parameters\Interfaces\$g"
Remove-ItemProperty $ip -Name TcpAckFrequency -EA SilentlyContinue
Remove-ItemProperty $ip -Name TCPNoDelay -EA SilentlyContinue
Remove-ItemProperty $ip -Name TcpDelAckTicks -EA SilentlyContinue
Remove-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization' -Name DODownloadMode -EA SilentlyContinue

# ===== AGGIUNTE A MANO il 12/09: voci che la generazione automatica =====
# ===== non aveva coperto. Senza queste il ripristino era incompleto. =====

# GameDVR: riportato al valore predefinito di Windows (1).
# ATTENZIONE: il valore che avevi PRIMA non era stato registrato dal backup,
# quindi qui si ripristina il default, non necessariamente il tuo valore.
Set-ItemProperty 'HKCU:\System\GameConfigStore' -Name GameDVR_Enabled -Value 1 -Type DWord -EA SilentlyContinue
Remove-ItemProperty 'HKLM:\SOFTWARE\Policies\Microsoft\Windows\GameDVR' -Name AllowGameDVR -EA SilentlyContinue

# Elimina il piano energetico "Prestazioni eccellenti" creato durante
# l'ottimizzazione. DEVE stare dopo la riga "powercfg /setactive" qui sopra:
# un piano attivo non puo' essere eliminato.
powercfg /delete 8dfce950-17e3-4fe3-a3d2-5f130601ffca

Restart-NetAdapter -Name $NIC
Write-Output 'Ripristino completato. Riavvia il PC.'

