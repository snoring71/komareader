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

$data = Join-Path $env:USERPROFILE "iCloudDrive\iCloud~com~zach~comicreader"
$dir = Join-Path $data "History\ipad-smoke"; New-Item -ItemType Directory -Force $dir | Out-Null
$sessions = foreach ($d in 0..89) {
  $start = (Get-Date).ToUniversalTime().AddDays(-$d).AddHours(-1); $length = 300 + 120 * ($d % 7)
  @{ id = "ipad-smoke-$d"; libraryId = "x"; bookId = "b$($d % 9)"; title = "Book $($d % 9)"; series = "Smoke"; start = $start.ToString("yyyy-MM-ddTHH:mm:ssZ"); end = $start.AddSeconds($length).ToString("yyyy-MM-ddTHH:mm:ssZ")
     seconds = $length; pages = 10 + $d; fromPage = 0; toPage = 9 + $d; pageCount = 60; finished = ($d % 9 -eq 0) }
}
@{ schema = 1; device = "ipad-smoke"; deviceName = "iPad"; sessions = @($sessions) } | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir "2000-01.json")
foreach ($slow in "1", "5") {
  $env:KOMAREADER_FADE_SLOWDOWN = $slow
  $film = $slow -eq "5"; $ms = if ($film) { 2000 } else { 700 }; $every = if ($film) { 100 } else { 15 }
  $app = Start-Process -FilePath $Exe -PassThru
  Start-Sleep -Seconds 10
  $filter = Find $button "Filter"; $stats = Find $button "Reading Stats"
  [Film]::Move($stats.X, $stats.Y); Start-Sleep 1
  foreach ($n in 1, 2) {
    Take "stats-open$n-x$slow" { [Film]::Click($false) } $ms $every $film
    Take "stats-close$n-x$slow" { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } $ms $every $film
  }
  [Film]::Move($filter.X, $filter.Y); Start-Sleep 1
  Take "filter-open-x$slow" { [Film]::Click($false) } $ms $every $film
  Take "filter-close-x$slow" { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } $ms $every $film
  Take "settings-open-x$slow" { [System.Windows.Forms.SendKeys]::SendWait("^,") } $ms $every $film
  Take "settings-close-x$slow" { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") } $ms $every $film
  if ($app.HasExited) { throw "exited" }
  Stop-Process -Id $app.Id -Force; Start-Sleep 1
}
$env:KOMAREADER_FADE_SLOWDOWN = $null
Get-Content (Join-Path $env:LOCALAPPDATA "KomaReader\log.txt") | Select-String ERROR | Write-Host
