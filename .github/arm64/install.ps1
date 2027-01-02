# Installs the packed ARM64 version like a person would, starts it, and removes it again.
Add-Type -AssemblyName System.Windows.Forms, System.Drawing
function Shot($name) {
  $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = [Drawing.Bitmap]::new($b.Width, $b.Height)
  [Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size)
  $ms = [IO.MemoryStream]::new(); $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Jpeg)
  $b64 = [Convert]::ToBase64String($ms.ToArray())
  for ($i = 0; $i -lt $b64.Length; $i += 4000) { Write-Output "SHOT $name $($b64.Substring($i, [Math]::Min(4000, $b64.Length - $i)))" }
}
function Machine($path) {
  $b = [IO.File]::ReadAllBytes($path); $pe = [BitConverter]::ToInt32($b, 0x3c)
  '{0:x}' -f [BitConverter]::ToUInt16($b, $pe + 4)
}
$failed = $false
Get-Process WWAHost, UserOOBEBroker, CloudExperienceHost*, WebExperienceHost* -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.Id -Force }
$setup = Get-Item payload\velopack\OrionBrowser-ARM64-Setup.exe
Write-Output "setup: $([int]($setup.Length / 1MB)) MB, machine $(Machine $setup.FullName)"
$p = Start-Process $setup.FullName -ArgumentList '--silent' -PassThru
$done = $p.WaitForExit(300000)
Write-Output "::notice title=setup::finished=$done code=$($p.ExitCode)"
$root = Join-Path $env:LOCALAPPDATA 'one.doubl.orionbrowser'
Get-ChildItem $root | ForEach-Object { Write-Output "installed: $($_.Name)" }
$exe = "$root\current\Orion.exe"
if (-not (Test-Path $exe)) { Write-Output '::error::not installed'; exit 1 }
Write-Output "machine: Orion.exe $(Machine $exe), Update.exe $(Machine "$root\Update.exe")"
Get-Content "$root\current\sq.version" | ForEach-Object { Write-Output "manifest: $_" }
$links = Get-ChildItem "$env:APPDATA\Microsoft\Windows\Start Menu\Programs", ([Environment]::GetFolderPath('Desktop')) -Recurse -Filter '*Orion*.lnk'
Write-Output "shortcuts: $($links.FullName -join ', ')"
# --silent may already have started it.
$app = Get-Process Orion -ErrorAction SilentlyContinue | Where-Object MainWindowHandle -ne 0 | Select-Object -First 1
if (-not $app) { $app = Start-Process $exe -ArgumentList 'https://example.com/' -PassThru }
Start-Sleep 45
$app.Refresh()
Write-Output "::notice title=app::exited=$($app.HasExited) title='$($app.MainWindowTitle)'"
if ($app.HasExited) { $failed = $true }
Shot 'installed'
Get-ChildItem "$env:LOCALAPPDATA\com.kagi.orion" -Recurse -Filter *.log -ErrorAction SilentlyContinue | Select-String -Pattern 'AppUpdater' | Select-Object -First 5 | ForEach-Object { Write-Output "log: $($_.Line)" }
if (-not $app.HasExited) { Stop-Process -Id $app.Id }
Start-Sleep 5
$u = Start-Process "$root\Update.exe" -ArgumentList '--silent', 'uninstall' -PassThru
$gone = $u.WaitForExit(120000)
Start-Sleep 5
Write-Output "::notice title=uninstall::finished=$gone code=$($u.ExitCode) program left=$(Test-Path $exe) browser data kept=$(Test-Path "$env:LOCALAPPDATA\com.kagi.orion\data")"
if ($failed) { exit 1 }
