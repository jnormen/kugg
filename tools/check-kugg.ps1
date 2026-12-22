# Default to the full local suite. The release job can request just the browser project.
[CmdletBinding(DefaultParameterSetName='Solution')]
param(
    [switch]$NoBuild,
    [switch]$WebKit,
    [Parameter(ParameterSetName='Smoke')][switch]$BrowserSmoke,
    [Parameter(ParameterSetName='Browser')][switch]$BrowserOnly
)

$ErrorActionPreference = 'Stop'
$previous = @{}
foreach ($key in 'CHROME_BIN', 'PARITY_ONLY', 'PARITY_MOTION', 'PW_CHANNEL') {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $env:CHROME_BIN = $env:PARITY_ONLY = $env:PARITY_MOTION = $env:PW_CHANNEL = $null
    if ($WebKit) { $env:PW_CHANNEL = 'webkit' }
    if (!$NoBuild) {
        dotnet build Kugg.slnx -c Release
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
    }

    $target = @('--solution', 'Kugg.slnx')
    if ($BrowserSmoke -or $BrowserOnly) { $target = @('--project', 'tests/Kugg.Browser.Tests') }
    $selection = @()
    if ($BrowserSmoke) {
        $selection = @('--minimum-expected-tests', '27', '--filter-trait', 'Category=Smoke')
    }
    dotnet test @target -c Release --no-build --show-slowest-tests 10 @selection
    exit $LASTEXITCODE
}
finally {
    foreach ($key in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previous[$key])
    }
    Pop-Location
}
