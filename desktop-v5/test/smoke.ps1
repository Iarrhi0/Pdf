# Test de fumée Windows : lance l'appli, vérifie qu'elle tient, prend des captures (Windows PowerShell 5.1)
param([string]$Dir, [string]$Name, [string]$Res)
$ErrorActionPreference = 'Continue'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type @"
using System; using System.Runtime.InteropServices;
public static class U32 {
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(int f, int x, int y, int d, int e);
  public static void Click(int x, int y) { SetCursorPos(x, y); mouse_event(2,0,0,0,0); mouse_event(4,0,0,0,0); }
  public static void RightClick(int x, int y) { SetCursorPos(x, y); mouse_event(8,0,0,0,0); mouse_event(16,0,0,0,0); }
}
"@
$AE = [System.Windows.Automation.AutomationElement]
function Shot($path) {
  $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = New-Object System.Drawing.Bitmap $b.Width, $b.Height
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
  $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png); $g.Dispose(); $bmp.Dispose()
}
function MainWin($procId) {
  $c = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $procId)
  return $AE::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $c)
}
function Find($el, $name) {
  $c = New-Object System.Windows.Automation.PropertyCondition($AE::NameProperty, $name)
  return $el.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
}
function ClickEl($el) {
  $r = $el.Current.BoundingRectangle
  [U32]::Click([int]($r.X + $r.Width / 2), [int]($r.Y + $r.Height / 2))
}
function WinExists($procId, $prefix) {
  $c = New-Object System.Windows.Automation.PropertyCondition($AE::ProcessIdProperty, $procId)
  $all = $AE::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $c)
  foreach ($w in $all) { if ($w.Current.Name -like "$prefix*") { return $true } }
  $m = MainWin $procId
  if ($m) { $d = $m.FindAll([System.Windows.Automation.TreeScope]::Children, [System.Windows.Automation.Condition]::TrueCondition); foreach ($w in $d) { if ($w.Current.Name -like "$prefix*") { return $true } } }
  return $false
}

Get-Process ChapterSearchPdfV5 -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep 2
$data = "$env:LOCALAPPDATA\ChapterSearchPdfV5"
Remove-Item $data -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $data -Force | Out-Null
$pdfDir = "$env:USERPROFILE\Downloads\Chapter Search PDF\Kaiju"; New-Item -ItemType Directory $pdfDir -Force | Out-Null
Set-Content "$pdfDir\Kaiju - Chapitre 1.pdf" "%PDF-1.4 test"
$target = ("$pdfDir\Kaiju - Chapitre 1.pdf").Replace('\', '\\')
$json = '{"nextId":10,"jobs":[' +
 '{"Id":1,"Series":"One Piece","Title":"Chapitre 1100","Number":1100,"Url":"https://example.com/one-piece/chapitre-1100","State":"Paused","Page":12,"Pages":40,"ValidPages":12,"Order":1},' +
 '{"Id":2,"Series":"Solo Leveling","Title":"Chapitre 45","Number":45,"Url":"https://example.com/solo-leveling/chapter-45","State":"Error","Error":"HTTP 403","Order":2},' +
 '{"Id":3,"Series":"Blue Lock","Title":"Chapitre 250","Number":250,"Url":"https://example.com/blue-lock/chapitre-250","State":"Stopped","Page":5,"Pages":30,"Order":3},' +
 '{"Id":4,"Series":"Kaiju","Title":"Chapitre 1","Number":1,"Url":"https://example.com/kaiju/chapitre-1","State":"Saved","Page":20,"Pages":20,"ValidPages":20,"Target":"' + $target + '","Order":4},' +
 '{"Id":5,"Series":"Example","Title":"Chapitre 2","Number":2,"Url":"https://example.com/","State":"Queued","Order":5}]}'
Set-Content "$data\download-queue.json" $json -Encoding UTF8

$p = Start-Process "$Dir\ChapterSearchPdfV5.exe" -WorkingDirectory $Dir -PassThru
Start-Sleep 45
$log = @()
$alive = -not $p.HasExited
$log += "vivant apres 45 s : $alive"
Shot "$Res\$Name-1-main.png"
if ($alive) {
  $win = MainWin $p.Id
  [U32]::SetForegroundWindow([IntPtr]$win.Current.NativeWindowHandle) | Out-Null
  Start-Sleep 1
  # clic sur la 1re tâche puis clic droit (menu contextuel)
  $r = $win.Current.BoundingRectangle
  $lc = New-Object System.Windows.Automation.PropertyCondition($AE::ControlTypeProperty, [System.Windows.Automation.ControlType]::List)
  $list = $win.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $lc)
  if ($list) { $lr = $list.Current.BoundingRectangle; [U32]::Click([int]($lr.X + 120), [int]($lr.Y + 45)); Start-Sleep 1; [U32]::RightClick([int]($lr.X + 120), [int]($lr.Y + 45)); Start-Sleep 2; Shot "$Res\$Name-2-menu.png"; [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 1; $log += "tache trouvee : oui" } else { $log += "tache trouvee : non (UIA)" ; Shot "$Res\$Name-2-menu.png" }
  # bouton Paramètres
  $b = Find $win "Paramètres"
  if ($b) { ClickEl $b; Start-Sleep 3; Shot "$Res\$Name-3-settings.png"; $log += "fenetre parametres : $(WinExists $p.Id 'Paramètres')"; [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 2 } else { $log += "bouton parametres introuvable" }
  # bouton Rechercher
  $b = Find $win "Rechercher"
  if ($b) { ClickEl $b; Start-Sleep 3; Shot "$Res\$Name-4-search.png"; $log += "fenetre recherche : $(WinExists $p.Id 'Recherche')"; [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 2 }
  # raccourci clavier depuis le navigateur (WebView2 a le focus)
  [U32]::Click([int]($r.X + $r.Width * 0.3), [int]($r.Y + $r.Height * 0.6)); Start-Sleep 1
  [System.Windows.Forms.SendKeys]::SendWait('^,'); Start-Sleep 3
  $log += "Ctrl+, depuis le navigateur ouvre les parametres : $(WinExists $p.Id 'Paramètres')"
  [System.Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 1
  Start-Sleep 20
  Shot "$Res\$Name-5-after.png"
  $alive = -not $p.HasExited
  $log += "vivant a la fin : $alive"
}
$log | ForEach-Object { "$Name : $_" } | Add-Content "$Res\status.txt"
Copy-Item "$data\Logs\startup.log" "$Res\$Name-startup.log" -ErrorAction SilentlyContinue
Copy-Item "$data\download-queue.json" "$Res\$Name-queue-after.json" -ErrorAction SilentlyContinue
Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue
Start-Sleep 2
