param([switch]$Dashboard)

$ErrorActionPreference = 'Stop'
$previousChannel = $env:PW_CHANNEL
$previousExecutable = $env:CHROME_BIN
Push-Location (Join-Path $PSScriptRoot '..')
try {
    # Playwright's executable override takes precedence over its browser channel.
    $env:CHROME_BIN = $null
    $env:PW_CHANNEL = 'chrome'
    dotnet build Kugg.slnx -c Release
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    dotnet test --solution Kugg.slnx -c Release --no-build
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

    if ($Dashboard) {
        $env:PW_CHANNEL = 'msedge'
        dotnet run --project tests/Kugg.Browser.Tests -c Release --no-build
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}
finally {
    $env:PW_CHANNEL = $previousChannel
    $env:CHROME_BIN = $previousExecutable
    Pop-Location
}
