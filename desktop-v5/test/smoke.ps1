# Test Windows : installe l'appli (installeur silencieux), la lance, capture chaque fenêtre (Windows PowerShell 5.1)
param([string]$Setup, [string]$Res)
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
function Shot($path) {
  $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
  $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
}
$log = @()
# 1) installation silencieuse
$p = Start-Process $Setup -ArgumentList '/S' -PassThru -Wait
$inst = "$env:LOCALAPPDATA\Programs\Chapter Search PDF"
$exe = "$inst\ChapterSearchPdfV5.exe"
$log += "installeur code=$($p.ExitCode) exe present=$(Test-Path $exe) desinstalleur=$(Test-Path "$inst\Desinstaller.exe")"
$log += "raccourci menu demarrer=$(Test-Path "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Chapter Search PDF\Chapter Search PDF.lnk") bureau=$(Test-Path "$env:USERPROFILE\Desktop\Chapter Search PDF.lnk")"
$reg = Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ChapterSearchPdfV5" -ErrorAction SilentlyContinue
$log += "programmes et fonctionnalites=$($reg.DisplayName) $($reg.DisplayVersion)"

# 2) données de démonstration
$data = "$env:LOCALAPPDATA\ChapterSearchPdfV5"
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $data -Force | Out-Null
$dl = "$env:USERPROFILE\Downloads\Chapter Search PDF"
foreach ($f in @("One Piece\One Piece - Chapitre 1100.pdf","One Piece\One Piece - Chapitre 1101.cbz","Solo Leveling\Solo Leveling - Chapitre 44.pdf","Solo Leveling\Solo Leveling - Chapitre 45.epub","Blue Lock\Blue Lock - Chapitre 250.pdf")) {
  New-Item -ItemType Directory (Split-Path "$dl\$f") -Force | Out-Null; Set-Content "$dl\$f" ("x" * 200000)
}
$lib = '{"Series":{"one piece":{"Name":"One Piece","SeriesUrl":"https://example.com/one-piece","Followed":true,"AutoDownload":false,"LastNumber":1101,"LastCheck":"2026-11-28T08:00:00","Pending":[{"Number":1102,"Title":"Chapitre 1102","Url":"https://example.com/one-piece/1102","Series":"One Piece"}]},' +
       '"solo leveling":{"Name":"Solo Leveling","SeriesUrl":"https://example.com/solo","Followed":true,"AutoDownload":true,"LastNumber":45,"LastCheck":"2026-11-28T08:05:00","Pending":[]}},"Read":["' + ("$dl\One Piece\One Piece - Chapitre 1100.pdf").Replace('\','\\').ToLower() + '"]}'
Set-Content "$data\library.json" $lib -Encoding UTF8
$q = '{"nextId":10,"jobs":[{"Id":1,"Series":"One Piece","Title":"Chapitre 1102","Number":1102,"Url":"https://example.com/one-piece/1102","State":"Paused","Page":12,"Pages":40,"Order":1},{"Id":2,"Series":"Blue Lock","Title":"Chapitre 251","Number":251,"Url":"https://example.com/bl/251","State":"Stopped","Page":5,"Pages":30,"Order":2}]}'
Set-Content "$data\download-queue.json" $q -Encoding UTF8

# 3) lancement + captures de chaque fenêtre
foreach ($view in @("main","library","follow","settings","sources","search")) {
  Get-Process ChapterSearchPdfV5 -ErrorAction SilentlyContinue | Stop-Process -Force
  Start-Sleep 2
  if ($view -eq "main") { $env:CSP_OPEN = "" } else { $env:CSP_OPEN = $view }
  $p = Start-Process $exe -WorkingDirectory $inst -PassThru
  Start-Sleep 35
  if ($view -eq "search") { Start-Sleep 15 }
  $alive = -not $p.HasExited
  Shot "$Res\$view.png"
  $log += "$view : vivant=$alive"
  Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
}
Copy-Item "$data\Logs\startup.log" "$Res\startup.log" -ErrorAction SilentlyContinue
$env:CSP_OPEN = ""

# 4) désinstallation silencieuse
Start-Process "$inst\Desinstaller.exe" -ArgumentList '/S' -Wait
Start-Sleep 5
$log += "apres desinstallation : exe present=$(Test-Path $exe) cle registre=$(Test-Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\ChapterSearchPdfV5') PDF gardes=$(Test-Path "$dl\Blue Lock\Blue Lock - Chapitre 250.pdf")"
$log | Set-Content "$Res\status.txt"
$log
