param(
    [Parameter(Mandatory = $true)]
    [string]$WifiSsid,

    [Parameter(Mandatory = $true)]
    [string]$WifiPassword,

    [string]$ServerHost = "YOUR_RELAY_SERVER_IP",

    [string]$Port = "COM5",
    [string]$BoardId = "S3-0001",
    [string]$BoardKey = "CHANGE_THIS_DEVICE_SECRET",
    [int]$AssignedPublicPort = 6500,
    [string]$TerminalHost = "192.168.77.2",
    [int]$TerminalPort = 3389,
    [ValidateRange(4, 32)]
    [int]$MaxTunnels = 16,
    [ValidateRange(300, 5000)]
    [int]$TerminalConnectTimeoutMs = 2500,
    [ValidateRange(1024, 16384)]
    [int]$PendingTxBuffer = 8192,
    [int]$ControlPort = 6555,
    [string]$IdfRoot = "C:\Espressif\frameworks\esp-idf-v5.3.1-2",
    [string]$IdfToolsPath = "C:\Espressif",
    [string]$IdfPython = "C:\Espressif\python_env\idf5.3_py3.11_env\Scripts\python.exe",
    [string]$TempProjectPath = "C:\tmp\Esp32RemoteAgentBuild",
    [switch]$BuildOnly,
    [switch]$Monitor,
    [switch]$EraseFlash
)

$ErrorActionPreference = "Stop"

function Assert-PathExists {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [Parameter(Mandatory = $true)]
        [string]$Description
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "$Description not found: $Path"
    }
}

function Set-KconfigValue {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Content,

        [Parameter(Mandatory = $true)]
        [string]$Name,

        [Parameter(Mandatory = $true)]
        [string]$Value
    )

    $escapedValue = $Value.Replace('\', '\\').Replace('"', '\"')
    $line = "$Name=`"$escapedValue`""
    if ($Content -match "(?m)^$([regex]::Escape($Name))=") {
        return [regex]::Replace($Content, "(?m)^$([regex]::Escape($Name))=.*$", $line.Replace('$', '$$'))
    }

    return $Content.TrimEnd() + [Environment]::NewLine + $line + [Environment]::NewLine
}

function Set-KconfigInt {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Content,

        [Parameter(Mandatory = $true)]
        [string]$Name,

        [Parameter(Mandatory = $true)]
        [int]$Value
    )

    $line = "$Name=$Value"
    if ($Content -match "(?m)^$([regex]::Escape($Name))=") {
        return [regex]::Replace($Content, "(?m)^$([regex]::Escape($Name))=.*$", $line)
    }

    return $Content.TrimEnd() + [Environment]::NewLine + $line + [Environment]::NewLine
}

$sourceProject = $PSScriptRoot
if ($BoardId -notmatch '\A[A-Za-z0-9_-]{1,31}\z') {
    throw 'Invalid BoardId. Use 1-31 letters, digits, underscores or hyphens.'
}
if (-not $BuildOnly) {
    $history = Join-Path $env:LOCALAPPDATA 'Esp32RemoteAgent\Boards'
    $record = Join-Path $history ("id-" + $BoardId.ToUpperInvariant() + ".txt")
    if (Test-Path -LiteralPath $record) { throw "BoardId already reserved: $BoardId" }
}
$idfPy = Join-Path $IdfRoot "tools\idf.py"
$idfExport = Join-Path $IdfRoot "export.ps1"

Assert-PathExists -Path $sourceProject -Description "Firmware source project"
Assert-PathExists -Path $idfExport -Description "ESP-IDF export script"
Assert-PathExists -Path $idfPy -Description "ESP-IDF idf.py"
Assert-PathExists -Path $IdfPython -Description "ESP-IDF Python environment"

if ([string]::IsNullOrWhiteSpace($ServerHost) -or $ServerHost -eq "YOUR_RELAY_SERVER_IP") {
    throw "ServerHost must be configured before flashing. Edit flash-firmware.ps1 or pass -ServerHost `"your-relay-server-ip`"."
}

if ([string]::IsNullOrWhiteSpace($BoardKey) -or $BoardKey -eq "CHANGE_THIS_DEVICE_SECRET") {
    throw "BoardKey must be configured before flashing. Edit flash-firmware.ps1 or pass -BoardKey `"your-device-secret`"."
}

if (-not $TempProjectPath.StartsWith("C:\tmp\", [StringComparison]::OrdinalIgnoreCase)) {
    throw "TempProjectPath must be under C:\tmp to keep cleanup safe. Current value: $TempProjectPath"
}

if (Test-Path -LiteralPath $TempProjectPath) {
    $resolvedTemp = (Resolve-Path -LiteralPath $TempProjectPath).Path
    if (-not $resolvedTemp.StartsWith("C:\tmp\", [StringComparison]::OrdinalIgnoreCase)) {
        throw "Refusing to remove unexpected path: $resolvedTemp"
    }
    Remove-Item -LiteralPath $TempProjectPath -Recurse -Force
}

New-Item -ItemType Directory -Path $TempProjectPath | Out-Null
Copy-Item -LiteralPath (Join-Path $sourceProject "CMakeLists.txt") -Destination $TempProjectPath
Copy-Item -LiteralPath (Join-Path $sourceProject "sdkconfig.defaults") -Destination $TempProjectPath
Copy-Item -LiteralPath (Join-Path $sourceProject "main") -Destination $TempProjectPath -Recurse

$defaultsPath = Join-Path $TempProjectPath "sdkconfig.defaults"
$defaults = Get-Content -LiteralPath $defaultsPath -Raw
$defaults = Set-KconfigValue -Content $defaults -Name "CONFIG_REMOTE_AGENT_WIFI_SSID" -Value $WifiSsid
$defaults = Set-KconfigValue -Content $defaults -Name "CONFIG_REMOTE_AGENT_WIFI_PASSWORD" -Value $WifiPassword
$defaults = Set-KconfigValue -Content $defaults -Name "CONFIG_REMOTE_AGENT_SERVER_HOST" -Value $ServerHost
$defaults = Set-KconfigInt -Content $defaults -Name "CONFIG_REMOTE_AGENT_SERVER_CONTROL_PORT" -Value $ControlPort
$defaults = Set-KconfigValue -Content $defaults -Name "CONFIG_REMOTE_AGENT_BOARD_ID" -Value $BoardId
$defaults = Set-KconfigValue -Content $defaults -Name "CONFIG_REMOTE_AGENT_BOARD_KEY" -Value $BoardKey
$defaults = Set-KconfigInt -Content $defaults -Name "CONFIG_REMOTE_AGENT_ASSIGNED_PUBLIC_PORT" -Value $AssignedPublicPort
$defaults = Set-KconfigValue -Content $defaults -Name "CONFIG_REMOTE_AGENT_TERMINAL_RDP_HOST" -Value $TerminalHost
$defaults = Set-KconfigInt -Content $defaults -Name "CONFIG_REMOTE_AGENT_TERMINAL_RDP_PORT" -Value $TerminalPort
$defaults = Set-KconfigInt -Content $defaults -Name "CONFIG_REMOTE_AGENT_MAX_TUNNELS" -Value $MaxTunnels
$defaults = Set-KconfigInt -Content $defaults -Name "CONFIG_REMOTE_AGENT_TERMINAL_CONNECT_TIMEOUT_MS" -Value $TerminalConnectTimeoutMs
$defaults = Set-KconfigInt -Content $defaults -Name "CONFIG_REMOTE_AGENT_PENDING_TX_BUFFER" -Value $PendingTxBuffer

$utf8NoBom = New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText($defaultsPath, $defaults, $utf8NoBom)

$env:PROCESSOR_ARCHITECTURE = if ($env:PROCESSOR_ARCHITECTURE) { $env:PROCESSOR_ARCHITECTURE } else { "AMD64" }
$env:IDF_TOOLS_PATH = $IdfToolsPath
$env:IDF_PYTHON_ENV_PATH = Split-Path -Parent (Split-Path -Parent $IdfPython)
$env:PATH = (Split-Path -Parent $IdfPython) + ";" + $env:PATH

. $idfExport

Write-Host "[firmware] Source project: $sourceProject"
Write-Host "[firmware] Temp build path: $TempProjectPath"
Write-Host "[firmware] Port: $Port"
Write-Host "[firmware] Server: $ServerHost`:$ControlPort"
Write-Host "[firmware] Board: $BoardId public port $AssignedPublicPort"
Write-Host "[firmware] Max tunnels: $MaxTunnels"
Write-Host "[firmware] Terminal connect timeout: $TerminalConnectTimeoutMs ms"
Write-Host "[firmware] Pending TX buffer: $PendingTxBuffer bytes"
Write-Host "[firmware] WiFi SSID: $WifiSsid"
Write-Host "[firmware] Mode: $(if ($BuildOnly) { 'build only' } else { 'build and flash' })"
Write-Host "[firmware] WiFi password is not printed."

Push-Location -LiteralPath $TempProjectPath
try {
    & $IdfPython $idfPy build
    if ($LASTEXITCODE -ne 0) {
        throw "idf.py failed with exit code $LASTEXITCODE"
    }
    if (-not $BuildOnly) {
        if ($Port -notin [System.IO.Ports.SerialPort]::GetPortNames()) {
            throw "Serial port unavailable: $Port"
        }
        $null = [IO.Directory]::CreateDirectory($history)
        # CreateNew also rejects a competing process that finished building first.
        $stream = [IO.File]::Open($record, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try {
            $bytes = $utf8NoBom.GetBytes("$BoardId $Port $(Get-Date -Format o) RESERVED")
            $stream.Write($bytes, 0, $bytes.Length)
            $stream.Flush($true)
        } finally { $stream.Dispose() }
        $idfArgs = @("-p", $Port)
        if ($EraseFlash) { $idfArgs += "erase-flash" }
        $idfArgs += "flash"
        & $IdfPython $idfPy @idfArgs
        if ($LASTEXITCODE -ne 0) { throw "Flash failed. BoardId remains reserved: $BoardId" }
        [IO.File]::AppendAllText($record, " SUCCESS", $utf8NoBom)
        Write-Host "[firmware] FLASH_OK $BoardId"
        if ($Monitor) { & $IdfPython $idfPy -p $Port monitor }
    }
}
finally {
    Pop-Location
}
