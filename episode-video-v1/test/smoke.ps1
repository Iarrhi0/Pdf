param([string]$Setup, [string]$Res)
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
function Shot($p) { $b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp=New-Object System.Drawing.Bitmap $b.Width,$b.Height; $g=[System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($b.Location,[System.Drawing.Point]::Empty,$b.Size); $bmp.Save($p,[System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose() }
$log=@()
$here = Split-Path $MyInvocation.MyCommand.Path
python "$here\make_site.py" "$env:TEMP\site" | Out-Null
$srv = Start-Process python -ArgumentList "`"$here\server.py`"","`"$env:TEMP\site`"" -PassThru -WindowStyle Hidden
Start-Sleep 2
$p = Start-Process $Setup -ArgumentList '/S' -PassThru -Wait
$inst="$env:LOCALAPPDATA\Programs\Episode Search Video"; $exe="$inst\EpisodeSearchVideo.exe"
$log += "installeur code=$($p.ExitCode)"
$data="$env:LOCALAPPDATA\EpisodeSearchVideo"; $vids="$env:USERPROFILE\Videos\Episode Search Video"
Remove-Item $data,$vids -Recurse -Force -ErrorAction SilentlyContinue
function Run($name, $url, $series, $capture, $wait) {
  $env:ESV_URL=$url; $env:ESV_AUTOSERIES=$series; $env:ESV_AUTOCAPTURE=$capture
  $p = Start-Process $exe -WorkingDirectory $inst -PassThru
  Start-Sleep 20; Shot "$Res\$name-1.png"
  Start-Sleep $wait; Shot "$Res\$name-2.png"
  $script:log += "$name vivant=$(-not $p.HasExited)"
  Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Start-Sleep 2
  Copy-Item "$data\download-queue.json" "$Res\$name-queue.json" -ErrorAction SilentlyContinue
}
# 1) page de série : épisodes en boutons, VF + VOSTFR, pub courte → « Toute la série »
Run "serie" "http://127.0.0.1:8765/index.html" "1" "" 150
# 2) page d'un épisode : capture directe (doit prendre la vraie vidéo et pas la pub de 2 s)
Run "capture" "http://127.0.0.1:8765/player.html?ep=2" "" "1" 50
Get-ChildItem $vids -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { $log += "fichier : $($_.Directory.Name)\$($_.Name) = $($_.Length) octets" }
Copy-Item "$data\Logs\startup.log" "$Res\startup.log" -ErrorAction SilentlyContinue
Stop-Process -Id $srv.Id -Force -ErrorAction SilentlyContinue
$log | Set-Content "$Res\status.txt" -Encoding UTF8; $log
