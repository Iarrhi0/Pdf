param([string]$Setup, [string]$Res)
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
function Shot($p) { $b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp=New-Object System.Drawing.Bitmap $b.Width,$b.Height; $g=[System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($b.Location,[System.Drawing.Point]::Empty,$b.Size); $bmp.Save($p,[System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose() }
$log=@()
$here = Split-Path $MyInvocation.MyCommand.Path
$p = Start-Process $Setup -ArgumentList '/S' -PassThru -Wait
$inst="$env:LOCALAPPDATA\Programs\Episode Search Video"; $exe="$inst\EpisodeSearchVideo.exe"
$log += "installeur code=$($p.ExitCode)"
$data="$env:LOCALAPPDATA\EpisodeSearchVideo"; $vids="$env:USERPROFILE\Videos\Episode Search Video"
$log += "outils inclus : " + ((Get-ChildItem "$data\Tools" -ErrorAction SilentlyContinue | ForEach-Object { "$($_.Name)=$([math]::Round($_.Length/1MB))Mo" }) -join ", ")
$log += "aria2 : " + ((& "$data\Tools\aria2c.exe" --version 2>&1 | Select-Object -First 1))
Remove-Item $data,$vids -Recurse -Force -ErrorAction SilentlyContinue
# ffmpeg (comme le bouton « Installer ffmpeg » de l'appli)
New-Item -ItemType Directory "$data\Tools" -Force | Out-Null
Invoke-WebRequest "https://github.com/yt-dlp/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip" -OutFile "$env:TEMP\ff.zip"
Expand-Archive "$env:TEMP\ff.zip" "$env:TEMP\ff" -Force
$ff = (Get-ChildItem "$env:TEMP\ff" -Recurse -Filter ffmpeg.exe | Select-Object -First 1).FullName
Copy-Item $ff "$data\Tools\ffmpeg.exe"
$log += "ffmpeg pret=$(Test-Path "$data\Tools\ffmpeg.exe")"
python "$here\make_site.py" "$env:TEMP\site" "$ff" | Out-Null
$s1 = Start-Process python -ArgumentList "`"$here\server.py`"","`"$env:TEMP\site`"","8765" -PassThru -WindowStyle Hidden
$s2 = Start-Process python -ArgumentList "`"$here\server.py`"","`"$env:TEMP\site`"","8766" -PassThru -WindowStyle Hidden
Start-Sleep 2
$env:ESV_URL="http://127.0.0.1:8765/index.html"; $env:ESV_AUTOSERIES="1"; $env:ESV_SEARCH="testons"; $env:ESV_SEARCH_YT="les simpson"; $env:ESV_COMPACT="1"; $env:ESV_REDIRTEST="1"
$p = Start-Process $exe -WorkingDirectory $inst -PassThru
Start-Sleep 30; Shot "$Res\1.png"
Start-Sleep 240; Shot "$Res\2.png"
$log += "vivant=$(-not $p.HasExited)"
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Start-Sleep 2
$log += "réglages : " + ((Get-Content "$data\settings.json" -Raw) -replace "\s+"," " | Select-String -Pattern "\"(Connections|ConnectionsPerHost|MaxParallel|Compact)\":\s*\w+" -AllMatches | ForEach-Object { $_.Matches.Value -join ", " })
Copy-Item "$data\download-queue.json" "$Res\queue.json" -ErrorAction SilentlyContinue
Get-ChildItem $vids -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object {
  $info = & $ff -hide_banner -i $_.FullName 2>&1 | Select-String "Duration|Stream" | ForEach-Object { $_.ToString().Trim() }
  $log += "fichier : $($_.Name) = $($_.Length) octets | $($info -join ' | ')"
}
$log += "sources-ok : " + (Get-Content "$data\sources-ok.json" -ErrorAction SilentlyContinue)
Copy-Item "$data\Logs\startup.log" "$Res\startup.log" -ErrorAction SilentlyContinue
Stop-Process -Id $s1.Id,$s2.Id -Force -ErrorAction SilentlyContinue
$log | Set-Content "$Res\status.txt" -Encoding UTF8; $log
