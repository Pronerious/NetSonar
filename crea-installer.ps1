# Crea l'installatore di NetSonar in artefatti\NetSonar-Setup-<versione>.exe
# Uso:  powershell -ExecutionPolicy Bypass -File .\crea-installer.ps1
$ErrorActionPreference = 'Stop'
$radice   = $PSScriptRoot
$payload  = Join-Path $radice 'artefatti\payload'
$uscita   = Join-Path $radice 'artefatti'
New-Item -ItemType Directory -Force $payload | Out-Null

Write-Host '1/3  Pubblico NetSonar (un solo exe, runtime incluso)...'
dotnet publish "$radice\src\NetSonar.App\NetSonar.App.csproj" -c Release -o "$uscita\app" -nologo -v q
if ($LASTEXITCODE) { throw 'Pubblicazione di NetSonar non riuscita' }
Copy-Item "$uscita\app\NetSonar.exe" $payload -Force

Write-Host '2/3  Compilo il disinstallatore...'
dotnet build "$radice\src\NetSonar.Disinstalla\NetSonar.Disinstalla.csproj" -c Release -o "$uscita\disinstalla" -nologo -v q
if ($LASTEXITCODE) { throw 'Compilazione del disinstallatore non riuscita' }
Copy-Item "$uscita\disinstalla\Disinstalla.exe" $payload -Force

Write-Host '3/3  Compilo l''installatore...'
dotnet build "$radice\src\NetSonar.Setup\NetSonar.Setup.csproj" -c Release -o "$uscita\setup" -nologo -v q
if ($LASTEXITCODE) { throw 'Compilazione dell''installatore non riuscita' }

$versione = (Get-Item "$uscita\setup\NetSonar-Setup.exe").VersionInfo.ProductVersion
$finale = Join-Path $uscita "NetSonar-Setup-$versione.exe"
Copy-Item "$uscita\setup\NetSonar-Setup.exe" $finale -Force
Copy-Item "$uscita\app\NetSonar.exe" (Join-Path $uscita "NetSonar-$versione-portatile.exe") -Force
Remove-Item "$uscita\app", "$uscita\disinstalla", "$uscita\setup" -Recurse -Force

Write-Host ''
Write-Host "Installatore: $finale"
