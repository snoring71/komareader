# Starts the published app on a small made-up library, checks it is still running after a
# while, and saves screenshots of the library window (and a book) for review.
param([string]$Exe, [string]$Out = "screenshots")
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path

# A library folder with a few comics, and an empty shared data folder, as iCloud for Windows lays them out.
$drive = Join-Path $env:USERPROFILE "iCloudDrive"
$comics = Join-Path $drive "iCloud~com~example~Comics"
$data = Join-Path $drive "iCloud~com~zach~comicreader"
New-Item -ItemType Directory -Force (Join-Path $data "Libraries") | Out-Null
Set-Content (Join-Path $data "SCHEMA.md") "# Comic Reader data format (schema 1)"
foreach ($series in "Saga", "ARIA") {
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
@{ DataRoot = $data; LibraryFolder = $comics; GridScale = 1 } | ConvertTo-Json | Set-Content (Join-Path $settingsDir "settings.json")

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
  # A small JPEG of it in the log too, for reviewers who cannot download artifacts.
  $small = New-Object System.Drawing.Bitmap $bmp, ([int]($bounds.Width / 2)), ([int]($bounds.Height / 2))
  $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object { $_.MimeType -eq "image/jpeg" }
  $params = New-Object System.Drawing.Imaging.EncoderParameters 1
  $params.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 60L
  $ms = New-Object System.IO.MemoryStream
  $small.Save($ms, $codec, $params)
  Write-Host "SCREENSHOT $name $([Convert]::ToBase64String($ms.ToArray()))"
  $small.Dispose(); $g.Dispose(); $bmp.Dispose()
}

$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 15
Shot "01-library.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force

# The library again in dark mode.
Set-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize" -Name AppsUseLightTheme -Value 0 -Type DWord -Force
$app = Start-Process -FilePath $Exe -PassThru
Start-Sleep -Seconds 12
Shot "06-library-dark.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Start-Sleep -Seconds 2

# Open a book (as double-clicking it in File Explorer would) and turn a page.
$env:KOMAREADER_SHOW_CONTROLS = "1"
$app = Start-Process -FilePath $Exe -ArgumentList "`"$comics\Saga\Saga 002.cbz`"" -PassThru
Start-Sleep -Seconds 15
# Move the mouse over the page so the reader's controls show.
[System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point(600, 500)
Start-Sleep -Milliseconds 300
[System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point(640, 520)
Start-Sleep -Seconds 1
Shot "02-reader.png"
[System.Windows.Forms.SendKeys]::SendWait("{RIGHT}")
Start-Sleep -Seconds 3
Shot "03-reader-page.png"
[System.Windows.Forms.SendKeys]::SendWait("b")
[System.Windows.Forms.SendKeys]::SendWait("t")
Start-Sleep -Seconds 4
Shot "04-page-table.png"
[System.Windows.Forms.SendKeys]::SendWait("{ESC}")
Start-Sleep -Seconds 1
[System.Windows.Forms.SendKeys]::SendWait("{END}")
Start-Sleep -Seconds 1
[System.Windows.Forms.SendKeys]::SendWait("{RIGHT}")
Start-Sleep -Seconds 2
Shot "05-end-of-book.png"
if ($app.HasExited) { Report; throw "The app exited with code $($app.ExitCode)" }
Stop-Process -Id $app.Id -Force
Get-ChildItem (Join-Path $data "Libraries") -Recurse | Select-Object FullName | Format-Table -AutoSize | Out-String -Width 300 | Write-Host
Report
