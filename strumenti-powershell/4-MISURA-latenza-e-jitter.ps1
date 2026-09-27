# MISURE PULITE - parser rigoroso: legge SOLO le righe di risposta reale,
# mai le righe di riepilogo (che falsavano i conteggi precedenti).
$ErrorActionPreference='Continue'
$NIC='Ethernet'

function Measure-Ping {
    param([string]$Target,[int]$Count,[string]$Label)
    $out = ping -n $Count $Target 2>$null
    $v = @()
    $sub = 0   # quante risposte erano "<1ms" (sotto il millisecondo)
    foreach($l in $out){
        # SOLO righe di risposta effettiva, mai i riepiloghi
        if($l -match '^\s*(Risposta da|Reply from)'){
            if($l -match '(?:durata|time)\s*<\s*(\d+)\s*ms'){ $v += 0; $sub++ }
            elseif($l -match '(?:durata|time)\s*=\s*(\d+)\s*ms'){ $v += [int]$matches[1] }
        }
    }
    $lost = $Count - $v.Count
    if($v.Count -eq 0){
        Write-Host ("  {0,-20} nessuna risposta ICMP (host che blocca il ping)" -f $Label)
        return
    }
    $mn=($v|Measure-Object -Minimum).Minimum
    $mx=($v|Measure-Object -Maximum).Maximum
    $av=[math]::Round(($v|Measure-Object -Average).Average,2)
    $note = if($sub -gt 0){" ($sub risposte sotto 1ms)"}else{""}
    Write-Host ("  {0,-20} min={1,3}ms  medio={2,6}ms  max={3,3}ms  persi={4}/{5}{6}" -f $Label,$mn,$av,$mx,$lost,$Count,$note)
    return ,$v
}

Write-Host "=================== 1. LATENZA VERSO I SERVIZI ==================="
$targets = [ordered]@{
  'Router locale'='192.168.0.1'; 'Cloudflare DNS'='1.1.1.1'; 'Google DNS'='8.8.8.8'
  'Discord'='discord.com'; 'Steam'='steamcommunity.com'; 'Riot Games'='riotgames.com'; 'Xbox Live'='xboxlive.com'
}
foreach($k in $targets.Keys){ Measure-Ping -Target $targets[$k] -Count 10 -Label $k | Out-Null }

Write-Host ""
Write-Host "=================== 2. JITTER (60 campioni, parser pulito) ==================="
$out = ping -n 60 1.1.1.1 2>$null
$v=@()
foreach($l in $out){
    if($l -match '^\s*(Risposta da|Reply from)'){
        if($l -match '(?:durata|time)\s*<\s*\d+\s*ms'){ $v += 0 }
        elseif($l -match '(?:durata|time)\s*=\s*(\d+)\s*ms'){ $v += [int]$matches[1] }
    }
}
$lost = 60 - $v.Count
if($v.Count -gt 2){
    $avg=($v|Measure-Object -Average).Average
    $sd=[math]::Sqrt((($v|ForEach-Object{[math]::Pow($_-$avg,2)})|Measure-Object -Sum).Sum/$v.Count)
    $j=0; for($i=1;$i -lt $v.Count;$i++){ $j += [math]::Abs($v[$i]-$v[$i-1]) }
    $j = $j/($v.Count-1)
    Write-Host ("  Campioni validi : {0}/60   persi: {1}" -f $v.Count,$lost)
    Write-Host ("  Media           : {0} ms" -f [math]::Round($avg,3))
    Write-Host ("  Deviazione std  : {0} ms" -f [math]::Round($sd,3))
    Write-Host ("  JITTER medio    : {0} ms" -f [math]::Round($j,3))
    Write-Host ("  Valori distinti : {0}" -f (($v | Sort-Object -Unique) -join ', '))
}

Write-Host ""
Write-Host "=================== 3. LATENZA CON LINEA SATURA (bufferbloat) ==================="
Write-Host "  Avvio 16 flussi di download..."
$urls=@('https://proof.ovh.net/files/1Gb.dat','https://fsn1-speed.hetzner.com/1GB.bin','http://cachefly.cachefly.net/200mb.test')
$procs=@()
for($i=0;$i -lt 16;$i++){ $procs += Start-Process curl.exe -ArgumentList @('-s','-o','NUL','--max-time','60',$urls[$i % $urls.Count]) -NoNewWindow -PassThru }
Start-Sleep -Seconds 6

# throughput e latenza misurati NELLA STESSA finestra
$b=(Get-NetAdapterStatistics -Name $NIC).ReceivedBytes
$sw=[Diagnostics.Stopwatch]::StartNew()
Measure-Ping -Target '1.1.1.1' -Count 20 -Label 'SOTTO CARICO' | Out-Null
$sw.Stop()
$a=(Get-NetAdapterStatistics -Name $NIC).ReceivedBytes
$mb=[math]::Round((($a-$b)*8)/($sw.Elapsed.TotalSeconds*1MB),0)
Write-Host ("  Throughput nella stessa finestra: {0} Mbit/s" -f $mb)
$procs | ForEach-Object { try{ if(!$_.HasExited){$_.Kill()} }catch{} }
Start-Sleep -Seconds 3

Write-Host ""
Write-Host "=================== 4. LATENZA A RIPOSO (confronto) ==================="
Measure-Ping -Target '1.1.1.1' -Count 15 -Label 'A RIPOSO' | Out-Null
