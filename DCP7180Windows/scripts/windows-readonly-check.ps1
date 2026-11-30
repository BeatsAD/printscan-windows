param([string]$OutputFile = "$env:USERPROFILE\Desktop\PrintScan-Windows-Diagnostics.txt")
$ErrorActionPreference = 'Stop'
$report = [System.Collections.Generic.List[string]]::new()
$report.Add('PrintScan read-only diagnostics')
$report.Add((Get-Date).ToString('o'))
$report.Add((Get-CimInstance Win32_OperatingSystem | Select-Object Caption, Version, BuildNumber, OSArchitecture | Format-List | Out-String))
$report.Add((Get-Service stisvc, Spooler | Format-Table Name, Status | Out-String))
$report.Add((Get-CimInstance Win32_Printer | Select-Object Name, DriverName, PortName, Default | Format-Table -AutoSize | Out-String))
try {
    $wia = New-Object -ComObject WIA.DeviceManager
    foreach ($info in $wia.DeviceInfos) {
        if ($info.Type -ne 1) { continue }
        $report.Add('Scanner ID: ' + $info.DeviceID)
        foreach ($property in $info.Properties) { $report.Add(('  {0} ({1}): {2}' -f $property.Name, $property.PropertyID, $property.Value)) }
    }
} catch { $report.Add('WIA enumeration failed: ' + $_.Exception.Message) }
try { $report.Add((Get-NetUDPEndpoint -LocalPort 54925 -ErrorAction Stop | Format-Table LocalAddress, LocalPort, OwningProcess | Out-String)) }
catch { $report.Add('No readable UDP 54925 listener information: ' + $_.Exception.Message) }
$report | Out-File -LiteralPath $OutputFile -Encoding utf8
Write-Output ('Saved: ' + $OutputFile)
