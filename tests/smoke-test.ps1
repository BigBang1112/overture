<#
.SYNOPSIS
Checks that a published Overture works: the desktop, the native proxy and overture helper, and the trimmed rules
worker.

.DESCRIPTION
Starts the published desktop with its own data folder and settings that let agents see every request and turn a
rule on. Then:
- the overture helper reaches the desktop;
- a request through the proxy gets the header the rule adds, so the worker compiled and ran the script;
- the request is captured;
- killing the desktop ends the proxy and the worker too;
- the log has no errors.

Runs in PowerShell 7 and Windows PowerShell 5.1. On Linux without a display, run it under xvfb-run.

.PARAMETER PublishDirectory
The output of dotnet publish src/Overture.Desktop --runtime <rid>.

.EXAMPLE
dotnet publish src/Overture.Desktop -c Release -r win-x64 -o publish
./tests/smoke-test.ps1 -PublishDirectory publish
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $PublishDirectory
)

$ErrorActionPreference = 'Stop'
$onWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or $IsWindows
$suffix = if ($onWindows) { '.exe' } else { '' }
$curl = if ($onWindows) { 'curl.exe' } else { 'curl' }
$publish = (Resolve-Path $PublishDirectory).Path
$cli = Join-Path $publish "overture$suffix"
$timeout = [TimeSpan]::FromSeconds(90)

function Stop-Smoke([string] $problem) {
    throw "Smoke test failed: $problem"
}

$started = [Diagnostics.Stopwatch]::StartNew()

function Write-Step([string] $text) {
    Write-Host ('ok after {0,5:N1} s: {1}' -f $started.Elapsed.TotalSeconds, $text)
}

function Get-FreePort {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    $listener.Start()
    try {
        $listener.LocalEndpoint.Port
    }
    finally {
        $listener.Stop()
    }
}

# Runs the overture helper and returns its exit code and output, stderr included.
function Invoke-Overture([string[]] $Arguments) {
    $ErrorActionPreference = 'Continue'
    $output = & $cli @Arguments 2>&1 | ForEach-Object { "$_" }
    [pscustomobject]@{ ExitCode = $LASTEXITCODE; Text = ($output -join "`n") }
}

# Waits until the condition returns something, or fails with the problem.
function Wait-Until([scriptblock] $Condition, [string] $Problem) {
    $waited = [Diagnostics.Stopwatch]::StartNew()
    while ($waited.Elapsed -lt $timeout) {
        $result = & $Condition
        if ($result) {
            return $result
        }

        Start-Sleep -Milliseconds 500
    }

    Stop-Smoke $Problem
}

function Get-PublishedProcess {
    Get-Process | Where-Object { $_.Path -and $_.Path.StartsWith($publish, [StringComparison]::OrdinalIgnoreCase) }
}

$work = Join-Path ([IO.Path]::GetTempPath()) ('overture-smoke-' + [guid]::NewGuid().ToString('N'))
$data = Join-Path $work 'data'
$logs = Join-Path $work 'logs'
$previousEncoding = [Console]::OutputEncoding
$app = $null
$origin = $null
try {
    # The helper writes UTF-8.
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

    foreach ($file in "Overture.Desktop$suffix", "Overture.Proxy$suffix", "overture$suffix", "Overture.Scripting.Worker$suffix") {
        if (-not (Test-Path (Join-Path $publish $file))) {
            Stop-Smoke "$file is missing from $publish."
        }
    }

    Write-Step 'the desktop, proxy, helper, and rules worker are published'

    $proxyPort = Get-FreePort
    $originPort = Get-FreePort
    New-Item -ItemType Directory -Force $data, $logs | Out-Null
    @{ proxyPort = $proxyPort; agentAccess = 'All'; agentDetail = 'HeadersAndBodies'; rulesEnabled = $true } |
        ConvertTo-Json | Set-Content (Join-Path $data 'settings.json') -Encoding ascii
    @(
        'void OnResponse(Response response)'
        '{'
        '    response.Headers["X-Overture-Smoke"] = "rules ran";'
        '}'
    ) | Set-Content (Join-Path $data 'rules.csx') -Encoding ascii
    $env:OVERTURE_DATA_DIRECTORY = $data
    $env:OVERTURE_LOG_DIRECTORY = $logs
    Remove-Item env:NO_PROXY, env:no_proxy -ErrorAction SilentlyContinue

    # A minimal HTTP server for the requests to go to.
    $origin = Start-Job -ArgumentList $originPort -ScriptBlock {
        param($port)
        $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, $port)
        $listener.Start()
        $body = [Text.Encoding]::ASCII.GetBytes('{"smoke":true}')
        $head = [Text.Encoding]::ASCII.GetBytes(
            "HTTP/1.1 200 OK`r`nContent-Type: application/json`r`nContent-Length: $($body.Length)`r`nConnection: close`r`n`r`n")
        while ($true) {
            # Waiting in Start-Sleep rather than in AcceptTcpClient lets Stop-Job end the job at once.
            if (-not $listener.Pending()) {
                Start-Sleep -Milliseconds 50
                continue
            }

            $client = $listener.AcceptTcpClient()
            try {
                $stream = $client.GetStream()
                $reader = [IO.StreamReader]::new($stream, [Text.Encoding]::ASCII)
                while ($reader.ReadLine()) { }
                $stream.Write($head, 0, $head.Length)
                $stream.Write($body, 0, $body.Length)
                $stream.Flush()
            }
            finally {
                $client.Close()
            }
        }
    }

    $notRunning = Invoke-Overture @('captures', 'list')
    if ($notRunning.ExitCode -ne 1 -or $notRunning.Text -notmatch "isn't running") {
        Stop-Smoke "Without the desktop, the helper should say it isn't running. It said ($($notRunning.ExitCode)): $($notRunning.Text)"
    }

    Write-Step 'the helper runs and says when the desktop is not running'

    $app = Start-Process -FilePath (Join-Path $publish "Overture.Desktop$suffix") -PassThru
    Wait-Until -Problem 'The desktop did not answer the helper.' -Condition {
        if ($app.HasExited) {
            Stop-Smoke "The desktop exited with code $($app.ExitCode)."
        }

        (Invoke-Overture @('captures', 'list', '--json')).ExitCode -eq 0
    } | Out-Null
    Write-Step 'the desktop started and answers the helper'

    $null = Wait-Until -Problem 'No response through the proxy carried the header the rule adds.' -Condition {
        $ErrorActionPreference = 'Continue'
        $headers = & $curl --silent --max-time 10 --dump-header - --output ([IO.Path]::Combine($work, 'body.txt')) `
            --proxy "http://127.0.0.1:$proxyPort" "http://127.0.0.1:$originPort/smoke" 2>&1 | Out-String
        $headers -match '(?im)^X-Overture-Smoke: rules ran'
    }
    Write-Step 'a request went through the proxy, and the rules worker compiled and ran the rule'

    $list = Invoke-Overture @('captures', 'list', '--json', '--host', '127.0.0.1')
    $captured = @(($list.Text | ConvertFrom-Json).captures | Where-Object { $_.url -like '*/smoke' -and $_.statusCode -eq 200 })
    if ($list.ExitCode -ne 0 -or $captured.Count -eq 0) {
        Stop-Smoke "The desktop didn't capture the request. The helper said ($($list.ExitCode)): $($list.Text)"
    }

    Write-Step "the desktop captured it, as request $($captured[0].id)"

    Stop-Process -Id $app.Id -Force
    $app.WaitForExit()
    $app = $null
    $leftover = $null
    $waited = [Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 500
        $leftover = @(Get-PublishedProcess)
    } while ($leftover.Count -gt 0 -and $waited.Elapsed.TotalSeconds -lt 15)
    if ($leftover.Count -gt 0) {
        $names = ($leftover | ForEach-Object { $_.ProcessName }) -join ', '
        $leftover | Stop-Process -Force
        Stop-Smoke "These kept running after the desktop was killed: $names."
    }

    Write-Step 'killing the desktop ended the proxy and the rules worker'

    $errors = @(Get-ChildItem $logs -Filter '*.log' | Select-String -Pattern '"LogLevel":"(Error|Critical)"')
    if ($errors.Count -gt 0) {
        Stop-Smoke ("The log has errors:`n" + (($errors | ForEach-Object { $_.Line }) -join "`n"))
    }

    Write-Step 'the log has no errors'
}
catch {
    # The log holds no captured data, so it can be shown to explain a failure.
    if (Test-Path $logs) {
        Get-ChildItem $logs -Filter '*.log' | ForEach-Object { Write-Host "--- $($_.Name)"; Get-Content $_.FullName -Tail 40 }
    }

    throw
}
finally {
    if ($app -and -not $app.HasExited) {
        Stop-Process -Id $app.Id -Force
    }

    Get-PublishedProcess | Stop-Process -Force -ErrorAction SilentlyContinue
    if ($origin) {
        Stop-Job $origin
        Remove-Job $origin -Force
    }

    [Console]::OutputEncoding = $previousEncoding
    Remove-Item env:OVERTURE_DATA_DIRECTORY, env:OVERTURE_LOG_DIRECTORY -ErrorAction SilentlyContinue
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
