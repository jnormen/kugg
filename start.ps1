# Start the local server by default. Forward other commands to the Kugg CLI.
$ErrorActionPreference = 'Stop'
if ($args.Count -eq 0) { $args = @('start') }
if ($args.Count -eq 1 -and $args[0] -eq 'stop') { $args = @('down') }
Push-Location $PSScriptRoot
try { dotnet run --project src/Kugg.Cli -c Release -- @args; exit $LASTEXITCODE }
finally { Pop-Location }
