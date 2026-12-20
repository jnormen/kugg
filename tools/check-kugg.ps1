# Default to the full local suite. The release job can request just the browser project.
[CmdletBinding(DefaultParameterSetName='Solution')]
param(
    [switch]$NoBuild,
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
    # Use the same platform default as the fixture and the clean pre-push check.
    $env:CHROME_BIN = $env:PARITY_ONLY = $env:PARITY_MOTION = $env:PW_CHANNEL = $null
    if (!$NoBuild) {
        dotnet build Kugg.slnx -c Release
        if ($LASTEXITCODE) { exit $LASTEXITCODE }
        if ($IsMacOS -and $env:GITHUB_ACTIONS -eq 'true') {
            pwsh -NoProfile -File tests/Kugg.Browser.Tests/bin/Release/net11.0/playwright.ps1 install webkit
            if ($LASTEXITCODE) { exit $LASTEXITCODE }
        }
    }

    $target = @('--solution', 'Kugg.slnx')
    if ($BrowserSmoke -or $BrowserOnly) { $target = @('--project', 'tests/Kugg.Browser.Tests') }
    $selection = @()
    if ($BrowserSmoke) {
        $selection = @(
            '--minimum-expected-tests', '5', '--filter-query'
            '/Kugg.Browser.Tests/*/LiveBoardTests/ExpiredSessionOffersSignInAndReloadsTheSameWorkspace'
            '/Kugg.Browser.Tests/*/LiveBoardTests/TwoDashboardsStayIdleAndCatchUpAfterADisconnect'
            '/Kugg.Browser.Tests/*/WorkspaceNavigationTests/EditorCanRemoveAnInstructionFromADraftAndDiscardTheRemoval'
            '/Kugg.Browser.Tests/*/SkillsLibraryTests/SkillsLibrarySupportsFoldersSubagentFrontmatterUploadsAndExpertsOnlyConsultation'
            '/Kugg.Browser.Tests/*/MermaidDiagramTests/HandbookRendersOfflineOnDemandAndRedrawsWhenTheThemeChanges'
        )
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
