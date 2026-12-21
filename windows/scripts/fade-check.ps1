# Temporary: films menus opening and closing. Run after smoke.ps1, which makes the library.
param([string]$Exe)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing, System.Windows.Forms, UIAutomationClient, UIAutomationTypes
Add-Type -ReferencedAssemblies System.Drawing, System.Drawing.Common, System.Drawing.Primitives, System.Windows.Forms, System.Private.Windows.GdiPlus, System.Collections, System.Console, System.Threading, System.Threading.Thread, System.Runtime, System.Linq, System.Memory, System.Runtime.InteropServices, System.Private.Windows.Core -TypeDefinition @"
using System; using System.Drawing; using System.Collections.Generic; using System.Diagnostics; using System.Runtime.InteropServices;
public static class Film {
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] public static extern void mouse_event(uint f, int x, int y, uint d, UIntPtr e);
  [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint a, uint b, IntPtr p, uint f);
  [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint a, uint b, out int p, uint f);
  public static void Move(int x, int y) { SetCursorPos(x, y); mouse_event(1, 1, 0, 0, UIntPtr.Zero); }
  public static void Click(bool right) { mouse_event(right ? 8u : 2u, 0, 0, 0, UIntPtr.Zero); mouse_event(right ? 16u : 4u, 0, 0, 0, UIntPtr.Zero); }
  public static List<Bitmap> Frames = new List<Bitmap>(); public static List<long> Times = new List<long>();
  public static void Shoot(int ms, int every, int w, int h) {
    foreach (var f in Frames) f.Dispose(); Frames.Clear(); Times.Clear();
    var t = Stopwatch.StartNew();
    while (t.ElapsedMilliseconds < ms) {
      var at = t.ElapsedMilliseconds; var b = new Bitmap(w, h);
      using (var g = Graphics.FromImage(b)) g.CopyFromScreen(0, 0, 0, 0, new Size(w, h));
      Frames.Add(b); Times.Add(at);
      while (t.ElapsedMilliseconds < at + every) System.Threading.Thread.Sleep(1);
    }
  }
  // Mean difference from the last frame, in the area where the first and last frames differ.
  public static string Curve() {
    var a = Frames[0]; var z = Frames[Frames.Count - 1]; var pts = new List<Point>();
    for (int y = 0; y < a.Height; y += 6) for (int x = 0; x < a.Width; x += 6) if (D(a.GetPixel(x, y), z.GetPixel(x, y)) > 12) pts.Add(new Point(x, y));
    if (pts.Count == 0) return "no change";
    double full = 0; foreach (var p in pts) full += D(a.GetPixel(p.X, p.Y), z.GetPixel(p.X, p.Y));
    var s = pts.Count + " pts:"; 
    for (int i = 0; i < Frames.Count; i++) { double d = 0; foreach (var p in pts) d += D(Frames[i].GetPixel(p.X, p.Y), a.GetPixel(p.X, p.Y)); s += " " + Times[i] + "=" + (100 * d / full).ToString("0"); }
    return s;
  }
  static int D(Color a, Color b) { return Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B); }
}
"@
$bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
$anim = 0; [Film]::SystemParametersInfo(0x1042, 0, [ref]$anim, 0) | Out-Null
Write-Host "Animation effects on: $anim"

function Sheet($name) {
  $n = [Film]::Frames.Count; $pick = 0..5 | ForEach-Object { [int]($_ * ($n - 1) / 5) }
  $w = [int]($bounds.Width / 2); $h = [int]($bounds.Height / 2)
  $sheet = New-Object System.Drawing.Bitmap ($w * 3), ($h * 2)
  $g = [System.Drawing.Graphics]::FromImage($sheet)
  for ($i = 0; $i -lt 6; $i++) { $g.DrawImage([Film]::Frames[$pick[$i]], ($i % 3) * $w, [math]::Floor($i / 3) * $h, $w, $h) }
  $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq "image/jpeg" }
  $params = New-Object System.Drawing.Imaging.EncoderParameters 1
  $params.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 55L
  $ms = New-Object System.IO.MemoryStream; $sheet.Save($ms, $codec, $params)
  Write-Host "FILM $name $([Convert]::ToBase64String($ms.ToArray()))"
  $g.Dispose(); $sheet.Dispose()
}
function Take($name, [scriptblock]$do, $ms, $every, [bool]$film) {
  & $do
  [Film]::Shoot($ms, $every, $bounds.Width, $bounds.Height)
  Write-Host "CURVE $name $([Film]::Curve())"
  if ($film) { Sheet $name }
  Start-Sleep -Milliseconds 900
}
function Find($type, $name) {
  $root = [System.Windows.Automation.AutomationElement]::RootElement
  $c = New-Object System.Windows.Automation.AndCondition (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), $type), (New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $name)
  $e = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $c)
  if ($null -eq $e) { Write-Host "Not found: $name"; return $null }
  $r = $e.Current.BoundingRectangle
  return [pscustomobject]@{ X = [int]($r.X + $r.Width / 2); Y = [int]($r.Y + $r.Height / 2) }
}
$button = [System.Windows.Automation.ControlType]::Button
$menuItem = [System.Windows.Automation.ControlType]::MenuItem
@{ DataRoot = (Join-Path $env:USERPROFILE "iCloudDrive\iCloud~com~zach~comicreader"); LibraryFolder = (Join-Path $env:USERPROFILE "iCloudDrive\iCloud~com~example~Comics"); GridScale = 1; Theme = "light"; ShowTitles = $true } |
  ConvertTo-Json | Set-Content (Join-Path $env:LOCALAPPDATA "KomaReader\settings.json")

foreach ($run in "10,0", "10,1", "1,0") {
  $slow, $effects = $run.Split(",")
  [Film]::SystemParametersInfo(0x1043, 0, [IntPtr][int]$effects, 3) | Out-Null
  [Film]::SystemParametersInfo(0x1042, 0, [ref]$anim, 0) | Out-Null
  Write-Host "CURVE == slowdown $slow, animation effects $anim"
  $env:KOMAREADER_FADE_SLOWDOWN = $slow
  $film = $slow -eq "10"; $ms = if ($film) { 2000 } else { 400 }; $every = if ($film) { 100 } else { 15 }
  $app = Start-Process -FilePath $Exe -PassThru
  Start-Sleep -Seconds 10
  $options = Find $button "Options"; $filter = Find $button "Filter"
  $empty = [pscustomobject]@{ X = 500; Y = $bounds.Height - 60 }
  [Film]::Move($options.X, $options.Y); Start-Sleep 1
  Take "menu-open-x$slow-e$effects" { [Film]::Click($false) } $ms $every $film
  $sort = Find $menuItem "Sort By"
  if ($sort) {
    [Film]::Move($sort.X, $sort.Y)
    Take "submenu-open-x$slow-e$effects" { [Film]::Click($false) } $ms $every $film
  }
  if ($film) { Start-Sleep 1 }
  Take "menu-close-x$slow-e$effects" { [Film]::Move(30, 740); [Film]::Click($false) } $ms $every $film
  [Film]::Move($filter.X, $filter.Y); Start-Sleep 1
  Take "filter-open-x$slow-e$effects" { [Film]::Click($false) } $ms $every $film
  Take "filter-close-x$slow-e$effects" { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } $ms $every $film
  Take "settings-open-x$slow-e$effects" { [System.Windows.Forms.SendKeys]::SendWait("^,") } $ms $every $film
  Take "settings-close-x$slow-e$effects" { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } $ms $every $film
  [Film]::Move(300, 450); Start-Sleep 1
  Take "context-open-x$slow-e$effects" { [Film]::Click($true) } $ms $every $film
  [Film]::Move(560, 460)
  Take "context-again-x$slow-e$effects" { [Film]::Click($true) } $ms $every $film
  [Film]::Move(30, 740)
  Take "context-dismiss-x$slow-e$effects" { [Film]::Click($false) } $ms $every $film
  if ($app.HasExited) { Write-Host "EXITED $($app.ExitCode)"; Get-Content (Join-Path $env:LOCALAPPDATA "KomaReader\log.txt") | Select-Object -Last 40 | Write-Host; throw "exited" }
  Stop-Process -Id $app.Id -Force
  Start-Sleep 2
}
Get-Content (Join-Path $env:LOCALAPPDATA "KomaReader\log.txt") | Select-String ERROR | Write-Host
