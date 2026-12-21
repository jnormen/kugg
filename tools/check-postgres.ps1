# Exercise the same recovery and storage contract against files and a disposable database.
param([ValidateSet("podman", "docker", "service")] [string]$Runtime = "podman", [switch]$NoBuild)

$ErrorActionPreference = 'Stop'
$previousConnection = $env:KUGG_TEST_POSTGRES
$previousPassword = $env:POSTGRES_PASSWORD
$name = "kugg-storage-$([guid]::NewGuid().ToString('N'))"
$container = $null
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $env:KUGG_TEST_POSTGRES = $null
    $env:POSTGRES_PASSWORD = $null
    if (!$NoBuild) {
        dotnet build Kugg.slnx -c Release
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
    }
    $selection = @('run', '--project', 'tests/Kugg.Tests', '-c', 'Release', '--no-build',
        '--', '--show-slowest-tests', '5', '--filter-trait', 'Storage=Regression', '--minimum-expected-tests', '27')
    dotnet @selection
    if ($LASTEXITCODE) { exit $LASTEXITCODE }

    if ($Runtime -eq 'service') {
        # Actions starts a healthy database on the job's private Docker network.
        if (!$previousPassword) { throw 'The PostgreSQL service needs POSTGRES_PASSWORD.' }
        $server = 'postgres'
        $port = 5432
        $password = $previousPassword
    } else {
        $server = '127.0.0.1'
        $env:POSTGRES_PASSWORD = [guid]::NewGuid().ToString('N')
        $container = & $Runtime run --rm --name $name -d -e POSTGRES_PASSWORD -p 127.0.0.1::5432 docker.io/library/postgres:17-alpine
        if ($LASTEXITCODE -or !$container) { throw 'Could not start the disposable PostgreSQL server.' }
        $endpoint = & $Runtime port $name 5432
        if ($LASTEXITCODE -or $endpoint -notmatch '^127\.0\.0\.1:(\d+)$') { throw 'Expected a loopback port.' }
        $port = $Matches[1]
        $timer = [Diagnostics.Stopwatch]::StartNew()
        do {
            & $Runtime exec $name pg_isready -q -h 127.0.0.1 -U postgres
            if (!$LASTEXITCODE) { break }
            if ($timer.Elapsed.TotalSeconds -ge 60) { throw 'PostgreSQL did not become ready.' }
            Start-Sleep -Milliseconds 250
        } while ($true)
        $password = $env:POSTGRES_PASSWORD
        $env:POSTGRES_PASSWORD = $null
    }

    $env:KUGG_TEST_POSTGRES = "Host=$server;Port=$port;Database=postgres;Username=postgres;Password=$password"
    dotnet @selection
    $result = $LASTEXITCODE
}
finally {
    $env:KUGG_TEST_POSTGRES = $previousConnection
    $env:POSTGRES_PASSWORD = $previousPassword
    Pop-Location
    if ($container) {
        & $Runtime stop $name
        if ($LASTEXITCODE) { throw "Could not stop the disposable test container $name." }
    }
}
exit $result
