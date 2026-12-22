# Temporary: clicks things in menus and popovers the way a person does (press, wait, release).
param([string]$Exe)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @"
using System; using System.Runtime.InteropServices;
public static class Mouse {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, UIntPtr e);
}
"@
$bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$shots = New-Object System.Collections.ArrayList
$AE = [System.Windows.Automation.AutomationElement]
function Press($x, $y, [bool]$right = $false) {
  [Mouse]::SetCursorPos($x, $y) | Out-Null; [Mouse]::mouse_event(1, 1, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 400
  if ($right) { [Mouse]::mouse_event(8, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 90; [Mouse]::mouse_event(16, 0, 0, 0, [UIntPtr]::Zero) }
  else { [Mouse]::mouse_event(2, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 90; [Mouse]::mouse_event(4, 0, 0, 0, [UIntPtr]::Zero) }
  Start-Sleep -Milliseconds 1000
}
function Named($name) {
  $e = $AE::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.PropertyCondition ($AE::NameProperty), $name))
  if ($e -and -not $e.Current.BoundingRectangle.IsEmpty) { return $e.Current.BoundingRectangle }
}
function Tap($name) {
  $r = Named $name
  if (-not $r) { Write-Host "CLICK not found: $name"; return }
  Press ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2)); Write-Host "CLICK $name"
}
function Snap {
  $b = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
  $g = [System.Drawing.Graphics]::FromImage($b); $g.CopyFromScreen(0, 0, 0, 0, $bounds.Size); $g.Dispose(); $shots.Add($b) | Out-Null
}
function Sheet($name) {
  $w = [int]($bounds.Width / 2); $h = [int]($bounds.Height / 2)
  $sheet = New-Object System.Drawing.Bitmap ($w * 3), ($h * [math]::Ceiling($shots.Count / 3)); $g = [System.Drawing.Graphics]::FromImage($sheet)
  for ($i = 0; $i -lt $shots.Count; $i++) { $g.DrawImage($shots[$i], ($i % 3) * $w, [math]::Floor($i / 3) * $h, $w, $h) }
  $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq "image/jpeg" }
  $q = New-Object System.Drawing.Imaging.EncoderParameters 1; $q.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 55L
  $ms = New-Object System.IO.MemoryStream; $sheet.Save($ms, $codec, $q); Write-Host "FILM $name $([Convert]::ToBase64String($ms.ToArray()))"; $shots.Clear()
}
function Esc { [System.Windows.Forms.SendKeys]::SendWait("{ESC}"); Start-Sleep -Milliseconds 700 }
$comics = Join-Path $env:USERPROFILE "iCloudDrive\iCloud~com~example~Comics"
@{ DataRoot = (Join-Path $env:USERPROFILE "iCloudDrive\iCloud~com~zach~comicreader"); LibraryFolder = $comics; GridScale = 1; Theme = "light"; ShowTitles = $true } |
  ConvertTo-Json | Set-Content (Join-Path $env:LOCALAPPDATA "KomaReader\settings.json")

$app = Start-Process -FilePath $Exe -PassThru; Start-Sleep 10
Tap "Options"; Snap; Tap "Settings…"; Snap; Esc
Tap "Options"; Tap "Sort By"; Tap "Descending"; Snap
Press 340 400 $true; Snap; Tap "Book Info"; Snap; Esc
Tap "Filter"; Tap "Reading"; Snap; Tap "Downloaded"; Snap; Press 20 700; Snap
Tap "Filter"; Tap "Reading"; Esc; Snap
Sheet "library"
if ($app.HasExited) { throw "exited" }; Stop-Process -Id $app.Id -Force; Start-Sleep 1

$env:KOMAREADER_SHOW_CONTROLS = "1"
$app = Start-Process -FilePath $Exe -ArgumentList "`"$comics\Saga\Saga 002.cbz`"" -PassThru; Start-Sleep 12
Snap
if (-not (Named "Page Layout")) { Press 500 300 $true; Snap }
Tap "Page Layout"; Snap; Tap "Two Pages"; Snap; Esc
Tap "Image Adjustments"; Snap; Esc; Snap
Tap "Book Settings"; Snap; Esc
Tap "Book Info (I)"; Snap; Tap "Done"; Snap
Sheet "reader"
if ($app.HasExited) { throw "exited" }; Stop-Process -Id $app.Id -Force
