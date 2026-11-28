param([string]$Setup, [string]$Res)
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
function Shot($p) { $b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $bmp=New-Object System.Drawing.Bitmap $b.Width,$b.Height; $g=[System.Drawing.Graphics]::FromImage($bmp); $g.CopyFromScreen($b.Location,[System.Drawing.Point]::Empty,$b.Size); $bmp.Save($p,[System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose() }
$log=@()
$p = Start-Process $Setup -ArgumentList '/S' -PassThru -Wait
$inst="$env:LOCALAPPDATA\Programs\Episode Search Video"; $exe="$inst\EpisodeSearchVideo.exe"
$log += "installeur code=$($p.ExitCode) exe=$(Test-Path $exe)"
$data="$env:LOCALAPPDATA\EpisodeSearchVideo"
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
# 1) téléchargements réels : flux HLS Apple (test public) + MP4 libre (Big Buck Bunny)
$env:ESV_ADD = "https://devstreaming-cdn.apple.com/videos/streaming/examples/bipbop_4x3/bipbop_4x3_variant.m3u8|https://test-videos.co.uk/vids/bigbuckbunny/mp4/h264/360/Big_Buck_Bunny_360_10s_30MB.mp4"
$p = Start-Process $exe -WorkingDirectory $inst -PassThru
Start-Sleep 25; Shot "$Res\1-main-downloading.png"
Start-Sleep 70; Shot "$Res\2-main-after.png"
$log += "main vivant=$(-not $p.HasExited)"
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Start-Sleep 2
$env:ESV_ADD = ""
Copy-Item "$data\download-queue.json" "$Res\queue.json" -ErrorAction SilentlyContinue
Get-ChildItem "$env:USERPROFILE\Videos\Episode Search Video" -Recurse -File -ErrorAction SilentlyContinue | ForEach-Object { $log += "fichier : $($_.Name) $([math]::Round($_.Length/1MB,1)) Mo" }
foreach ($v in @("settings","catalog")) {
  $env:ESV_OPEN = $v
  $p = Start-Process $exe -WorkingDirectory $inst -PassThru
  Start-Sleep 30; Shot "$Res\3-$v.png"; $log += "$v vivant=$(-not $p.HasExited)"
  Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue; Start-Sleep 2
}
$env:ESV_OPEN = ""
Copy-Item "$data\Logs\startup.log" "$Res\startup.log" -ErrorAction SilentlyContinue
Start-Process "$inst\Desinstaller.exe" -ArgumentList '/S' -Wait; Start-Sleep 4
$log += "desinstalle=$(-not (Test-Path $exe))"
$log | Set-Content "$Res\status.txt"; $log
