# Genera NetSonar.ico (16-256 px, PNG) con il simbolo sonar. Da eseguire con Windows PowerShell 5.1.
Add-Type -AssemblyName System.Drawing
$uscita = Join-Path $PSScriptRoot 'NetSonar.ico'
$misure = 16, 24, 32, 48, 64, 256
$png = @()
foreach ($m in $misure) {
  $b = New-Object System.Drawing.Bitmap $m, $m
  $g = [System.Drawing.Graphics]::FromImage($b)
  $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
  $r = [single]($m * 0.2)
  $p = New-Object System.Drawing.Drawing2D.GraphicsPath
  $d = [single]($m - 1)
  $p.AddArc(0, 0, $r, $r, 180, 90); $p.AddArc($d - $r, 0, $r, $r, 270, 90)
  $p.AddArc($d - $r, $d - $r, $r, $r, 0, 90); $p.AddArc(0, $d - $r, $r, $r, 90, 90); $p.CloseFigure()
  $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 18, 26, 36))), $p)
  $c = $m / 2.0
  $w = [single][Math]::Max(1, $m / 22)
  foreach ($k in @(@(0.78, '#15805C'), @(0.50, '#35D399'))) {
    $rr = [single]($m * $k[0] / 2)
    $pen = New-Object System.Drawing.Pen ([System.Drawing.ColorTranslator]::FromHtml($k[1])), $w
    $g.DrawEllipse($pen, [single]($c - $rr), [single]($c - $rr), [single](2 * $rr), [single](2 * $rr))
  }
  $rp = [single]($m * 0.11)
  $g.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml('#35D399'))), [single]($c - $rp), [single]($c - $rp), [single](2 * $rp), [single](2 * $rp))
  $g.Dispose()
  $ms = New-Object System.IO.MemoryStream; $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $png += ,$ms.ToArray(); $b.Dispose()
}
$f = New-Object System.IO.BinaryWriter ([System.IO.File]::Create($uscita))
$f.Write([UInt16]0); $f.Write([UInt16]1); $f.Write([UInt16]$misure.Count)
$off = 6 + 16 * $misure.Count
for ($i = 0; $i -lt $misure.Count; $i++) {
  $m = $misure[$i]; $v = if ($m -ge 256) { 0 } else { $m }
  $f.Write([byte]$v); $f.Write([byte]$v); $f.Write([byte]0); $f.Write([byte]0)
  $f.Write([UInt16]1); $f.Write([UInt16]32); $f.Write([UInt32]$png[$i].Length); $f.Write([UInt32]$off)
  $off += $png[$i].Length
}
foreach ($x in $png) { $f.Write($x) }
$f.Close()
"Icona scritta: $uscita"
