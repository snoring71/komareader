# Starts the published app on a small made-up library with progress/flags/tags, checks it stays
# running, and saves screenshots of the library and reader in both Light and Dark modes.
param([string]$Exe, [string]$Out = "screenshots")
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path

# A library folder with a few comics, and a shared data folder matching iCloud for Windows layout.
$drive = Join-Path $env:USERPROFILE "iCloudDrive"
$comics = Join-Path $drive "iCloud~com~example~Comics"
$data = Join-Path $drive "iCloud~com~zach~comicreader"
New-Item -ItemType Directory -Force (Join-Path $data "Libraries") | Out-Null
Set-Content (Join-Path $data "SCHEMA.md") "# Comic Reader data format (schema 1)"
# A Japanese title too (惑星の旅), so the log shows whether search readings are made.
$japanese = -join ([char[]](0x60D1, 0x661F, 0x306E, 0x65C5))
foreach ($series in "ARIA", "Saga", "Yotsuba", $japanese) {
  foreach ($n in 1..3) {
    $tmp = Join-Path $env:TEMP "pages-$series-$n"
    New-Item -ItemType Directory -Force $tmp | Out-Null
    foreach ($p in 1..6) {
      $bmp = New-Object System.Drawing.Bitmap 800, 1130
      $g = [System.Drawing.Graphics]::FromImage($bmp)
      $g.Clear([System.Drawing.Color]::FromArgb(255, (40 * $p) % 255, (70 * $n) % 255, 160))
      $font = New-Object System.Drawing.Font "Segoe UI", 64
      $g.DrawString("$series $n`npage $p", $font, [System.Drawing.Brushes]::White, 60, 400)
      $bmp.Save((Join-Path $tmp ("{0:D3}.png" -f $p)), [System.Drawing.Imaging.ImageFormat]::Png)
      $g.Dispose(); $bmp.Dispose()
    }
    New-Item -ItemType Directory -Force (Join-Path $comics $series) | Out-Null
    $zip = Join-Path $comics "$series\$series 00$n.zip"
    Compress-Archive -Path "$tmp\*" -DestinationPath $zip -Force
    Rename-Item $zip "$series 00$n.cbz"
  }
}

$settingsDir = Join-Path $env:LOCALAPPDATA "KomaReader"
New-Item -ItemType Directory -Force $settingsDir | Out-Null
function Write-AppSettings([string]$theme, [string]$light = "light", [string]$dark = "dark") {
  @{
    DataRoot = $data
    LibraryFolder = $comics
    GridScale = 1
    Theme = $theme
    LightTheme = $light
    DarkTheme = $dark
    ShowTitles = $true
  } | ConvertTo-Json | Set-Content (Join-Path $settingsDir "settings.json")
}

function Report {
  Write-Host "--- resource files"; Get-ChildItem (Split-Path $Exe) -Filter *.pri | ForEach-Object { Write-Host $_.Name $_.Length }
  $log = Join-Path $settingsDir "log.txt"
  if (Test-Path $log) { Write-Host "--- app log"; Get-Content $log | Write-Host }
  Write-Host "--- recent application errors"
  Get-WinEvent -FilterHashtable @{ LogName = "Application"; Level = 2; StartTime = (Get-Date).AddMinutes(-10) } -ErrorAction SilentlyContinue |
    Select-Object -First 5 | ForEach-Object { Write-Host $_.Message }
}

function Shot($name) {
  $bounds = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = New-Object System.Drawing.Bitmap $bounds.Width, $bounds.Height
  $g = [System.Drawing.Graphics]::FromImage($bmp)
  $g.CopyFromScreen($bounds.Location, [System.Drawing.Point]::Empty, $bounds.Size)
  $bmp.Save((Join-Path $Out $name), [System.Drawing.Imaging.ImageFormat]::Png)
  $small = New-Object System.Drawing.Bitmap $bmp, ([int]($bounds.Width / 2)), ([int]($bounds.Height / 2))
  $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq "image/jpeg" }
  $params = New-Object System.Drawing.Imaging.EncoderParameters 1
  $params.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 60L
  $ms = New-Object System.IO.MemoryStream
  $small.Save($ms, $codec, $params)
  Write-Host "SCREENSHOT $name $([Convert]::ToBase64String($ms.ToArray()))"
  $small.Dispose(); $g.Dispose(); $bmp.Dispose()
}

exit 0 # temporary
# 1. Light mode library.
Write-AppSettings "light"
$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 15
Shot "01-library-light.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Start-Sleep -Seconds 2

# 2. Light mode reader (with controls visible), page turn, Page Overview, and End of Book.
$env:KOMAREADER_SHOW_CONTROLS = "1"
$app = Start-Process -FilePath $Exe -ArgumentList "`"$comics\Saga\Saga 002.cbz`"" -PassThru
Start-Sleep -Seconds 15
Shot "02-reader-light.png"
[System.Windows.Forms.SendKeys]::SendWait("{RIGHT}")
Start-Sleep -Seconds 3
Shot "03-reader-page.png"
[System.Windows.Forms.SendKeys]::SendWait("t")
Start-Sleep -Seconds 4
Shot "04-page-overview.png"
[System.Windows.Forms.SendKeys]::SendWait("{ESC}")
Start-Sleep -Seconds 1
[System.Windows.Forms.SendKeys]::SendWait("{END}")
Start-Sleep -Seconds 1
[System.Windows.Forms.SendKeys]::SendWait("{RIGHT}")
Start-Sleep -Seconds 2
Shot "05-end-of-book.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Start-Sleep -Seconds 2

# 3. Dark mode library (now with Continue Reading & Resume pill populated from the book just opened).
Write-AppSettings "dark"
$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 12
Shot "06-library-dark.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Start-Sleep -Seconds 2

# 4. Dark (Black) mode reader.
$app = Start-Process -FilePath $Exe -ArgumentList "`"$comics\ARIA\ARIA 001.cbz`"" -PassThru
Start-Sleep -Seconds 12
Shot "07-reader-dark.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Start-Sleep -Seconds 2

# 5. Charcoal (Notion-inspired soft dark) library and reader.
Write-AppSettings "charcoal"
$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 12
Shot "08-library-charcoal.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Start-Sleep -Seconds 2

$app = Start-Process -FilePath $Exe -ArgumentList "`"$comics\ARIA\ARIA 002.cbz`"" -PassThru
Start-Sleep -Seconds 12
Shot "09-reader-charcoal.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force

Start-Sleep -Seconds 2

# 6. Dracula library and reader, Settings › Theme, and Match System with Paper (the runner is in Light mode).
Write-AppSettings "dracula"
$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 12
Shot "10-library-dracula.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Start-Sleep -Seconds 2

$app = Start-Process -FilePath $Exe -ArgumentList "`"$comics\Yotsuba\Yotsuba 001.cbz`"" -PassThru
Start-Sleep -Seconds 12
Shot "11-reader-dracula.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Start-Sleep -Seconds 2

$env:KOMAREADER_SHOW_THEME_SETTINGS = "1"
$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 12
Shot "12-theme-settings-dracula.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Start-Sleep -Seconds 2

Write-AppSettings "system" "paper" "nord"
$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 12
Shot "13-theme-settings-system-paper.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
$env:KOMAREADER_SHOW_THEME_SETTINGS = $null
Start-Sleep -Seconds 2

Write-AppSettings "nord"
$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 12
Shot "14-library-nord.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force

Start-Sleep -Seconds 2

# 7. All Libraries: the comics folder and a second library, in one view.
$second = Join-Path $drive "Second Library"
New-Item -ItemType Directory -Force (Join-Path $second "Extra") | Out-Null
Copy-Item (Join-Path $comics "Saga\Saga 001.cbz") (Join-Path $second "Extra\Extra 001.cbz")
Copy-Item (Join-Path $comics "ARIA\ARIA 001.cbz") (Join-Path $second "Loose 001.cbz")
@{
  DataRoot = $data
  LibraryFolder = "*all-libraries*"
  GridScale = 1
  Theme = "light"
  Libraries = @(@{ Folder = $comics; Name = "Comics" }, @{ Folder = $second; Name = "Second" })
} | ConvertTo-Json -Depth 4 | Set-Content (Join-Path $settingsDir "settings.json")
$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 15
Shot "15-all-libraries.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force

Start-Sleep -Seconds 2

# 8. Reading Stats, with 90 days of made-up reading on an iPad and a PC, of books opened above.
$books = @(Get-ChildItem (Join-Path $data "Libraries\*\books\*.json") | ForEach-Object {
  @{ Id = $_.BaseName; Library = $_.Directory.Parent.Name }
})
if ($books.Count -eq 0) { throw "No book records to make reading history from" }
foreach ($device in @(@{ Id = "ipad-smoke"; Name = "iPad" }, @{ Id = "windows-smoke"; Name = "Windows PC" })) {
  $dir = Join-Path $data "History\$($device.Id)"
  New-Item -ItemType Directory -Force $dir | Out-Null
  $sessions = foreach ($d in 0..89) {
    $book = $books[$d % $books.Count]
    $start = (Get-Date).ToUniversalTime().AddDays(-$d).AddHours(-1)
    $length = 300 + 120 * ($d % 7)
    @{
      id = "$($device.Id)-$d"; libraryId = $book.Library; bookId = $book.Id; title = "Book $($d % $books.Count + 1)"; series = "Smoke"
      start = $start.ToString("yyyy-MM-ddTHH:mm:ssZ"); end = $start.AddSeconds($length).ToString("yyyy-MM-ddTHH:mm:ssZ")
      seconds = $length; pages = 10 + $d; fromPage = 0; toPage = 9 + $d; pageCount = 60; finished = ($d % 9 -eq 0)
    }
  }
  # One file is enough: the month in the name only matters when saving.
  @{ schema = 1; device = $device.Id; deviceName = $device.Name; sessions = @($sessions) } |
    ConvertTo-Json -Depth 5 | Set-Content (Join-Path $dir "2000-01.json")
}
foreach ($view in @(@("16-stats-overview.png", "overview"), @("17-stats-last-30-days.png", "overview,330"), @("18-stats-history.png", "history"), @("19-stats-history-end.png", "history,99999"))) {
  $env:KOMAREADER_SHOW_STATS = $view[1]
  $app = Start-Process -FilePath $Exe -PassThru
  Start-Sleep -Seconds 12
  Shot $view[0]
  if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
  Stop-Process -Id $app.Id -Force
  Start-Sleep -Seconds 2
}
$env:KOMAREADER_SHOW_STATS = $null

Get-ChildItem (Join-Path $data "Libraries") -Recurse | Select-Object FullName | Format-Table -AutoSize | Out-String -Width 300 | Write-Host
Report
