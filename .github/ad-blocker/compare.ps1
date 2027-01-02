Add-Type -AssemblyName System.Windows.Forms, System.Drawing, UIAutomationClient, UIAutomationTypes
Add-Type -Namespace W -Name U -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int hgt, uint f);
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
'@
function Shot($name) {
  $b = [Windows.Forms.Screen]::PrimaryScreen.Bounds
  $bmp = [Drawing.Bitmap]::new($b.Width, $b.Height)
  [Drawing.Graphics]::FromImage($bmp).CopyFromScreen($b.Location, [Drawing.Point]::Empty, $b.Size)
  $ms = [IO.MemoryStream]::new(); $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Jpeg)
  $b64 = [Convert]::ToBase64String($ms.ToArray())
  for ($i = 0; $i -lt $b64.Length; $i += 4000) { Write-Output "SHOT $name $($b64.Substring($i, [Math]::Min(4000, $b64.Length - $i)))" }
}
$env:LOCALAPPDATA = "$env:RUNNER_TEMP\local"
New-Item -ItemType Directory $env:LOCALAPPDATA | Out-Null
$exe = (Resolve-Path payload\orion\Orion.exe).Path
$sites = 'https://www.cnn.com/', 'https://www.theguardian.com/international', 'https://www.dailymail.co.uk/ushome/index.html',
  'https://www.speedtest.net/', 'https://www.bbc.com/news', 'https://en.wikipedia.org/wiki/Finland', 'https://github.com/brave/adblock-rust'

function Start-Orion {
  $script:p = Start-Process $exe -ArgumentList '--remote-debugging-port=9222', 'https://example.com/' -PassThru
  Start-Sleep 20
  $p.Refresh()
  Write-Output "started: exited=$($p.HasExited) title='$($p.MainWindowTitle)'"
  [W.U]::SetWindowPos($p.MainWindowHandle, [IntPtr](-1), 0, 0, 1024, 740, 0x40) | Out-Null
  [W.U]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
}
function Stop-Orion {
  $kids = (Get-CimInstance Win32_Process -Filter "Name='Orion.exe'" | Measure-Object WorkingSetSize -Sum)
  Write-Output "memory: $([int]($kids.Sum / 1MB)) MB in $($kids.Count) processes"
  Stop-Process -Id $p.Id
  for ($i = 0; $i -lt 20 -and (Get-Process Orion -ErrorAction SilentlyContinue); $i++) { Start-Sleep 1 }
}
function Find($property, $value, $seconds = 10) {
  $condition = [Windows.Automation.PropertyCondition]::new($property, $value)
  for ($i = 0; $i -lt $seconds * 2; $i++) {
    $root = [Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
    $hit = $root.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
    if ($hit) { return $hit }
    Start-Sleep -Milliseconds 500
  }
}
$id = [Windows.Automation.AutomationElement]::AutomationIdProperty
$name = [Windows.Automation.AutomationElement]::NameProperty

# 1: a new profile, blocking off. Then the real switch in Settings.
Start-Orion
node .github\ad-blocker\measure.mjs off1 @sites
$skip = Find $name 'Skip (use DuckDuckGo)'
if ($skip) { $skip.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke(); Start-Sleep 1 }
[W.U]::SetForegroundWindow($p.MainWindowHandle) | Out-Null
[Windows.Forms.SendKeys]::SendWait('{ESC}'); Start-Sleep 1
[Windows.Forms.SendKeys]::SendWait('^,'); Start-Sleep 4
$privacy = Find $name 'Privacy'
Write-Output "privacy item: $($privacy.Current.ControlType.ProgrammaticName)"
if ($privacy) {
  $pattern = $null
  if ($privacy.TryGetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) { $pattern.Select() }
}
$switch = Find $id 'BlockAdsCheckBox'
Write-Output "switch: '$($switch.Current.Name)'"
Shot 'settings-off'
if ($switch) {
  $toggle = $switch.GetCurrentPattern([Windows.Automation.TogglePattern]::Pattern)
  Write-Output "state before: $($toggle.Current.ToggleState)"
  $toggle.Toggle()
  Start-Sleep 8; Shot 'settings-on'
  Write-Output "state after: $($toggle.Current.ToggleState)"
  # Without a restart: on, off again, on again.
  node .github\ad-blocker\measure.mjs live-on https://www.bbc.com/news
  $toggle.Toggle(); Start-Sleep 2
  node .github\ad-blocker\measure.mjs live-off https://www.bbc.com/news
  $toggle.Toggle(); Start-Sleep 2
}
Get-ChildItem "$env:LOCALAPPDATA\com.kagi.orion\data\filter-lists" -ErrorAction SilentlyContinue | ForEach-Object { Write-Output "list: $($_.Name) $($_.Length) bytes" }
Stop-Orion
$saved = python .github\ad-blocker\setting.py show
Write-Output "::notice title=switch::setting after the switch: $saved"
if ($saved -ne '1') { python .github\ad-blocker\setting.py 1 }

# Then in turns, each in a fresh start.
foreach ($round in 'on1', 'off2', 'on2', 'off3', 'on3') {
  python .github\ad-blocker\setting.py $(if ($round -like 'off*') { 0 } else { 1 })
  Start-Orion
  node .github\ad-blocker\measure.mjs $round @sites
  $p.Refresh(); Write-Output "still running after ${round}: $(-not $p.HasExited)"
  Stop-Orion
}
$ev = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'Application Error', '.NET Runtime'; StartTime = (Get-Date).AddMinutes(-20) } -ErrorAction SilentlyContinue
Write-Output "::notice title=crashes::events=$(@($ev).Count) $(($ev | Select-Object -First 2 | ForEach-Object { $_.Message -replace "`r?`n", ' | ' }) -join ' ## ')"
exit 0
