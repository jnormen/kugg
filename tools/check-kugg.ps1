param([switch]$Dashboard, [switch]$FullEdge)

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

    if ($Dashboard -or $FullEdge) {
        $env:PW_CHANNEL = 'msedge'
        $selection = @()
        if (!$FullEdge) {
            # One case per browser integration. Keep normal CI and the Chrome run above unfiltered here.
            $selection = @(
                '--minimum-expected-tests', '5', '--filter-query'
                '/Kugg.Browser.Tests/*/LiveBoardTests/ExpiredSessionOffersSignInAndReloadsTheSameWorkspace'
                '/Kugg.Browser.Tests/*/LiveBoardTests/TwoDashboardsStayIdleAndCatchUpAfterADisconnect'
                '/Kugg.Browser.Tests/*/WorkspaceNavigationTests/EditorCanRemoveAnInstructionFromADraftAndDiscardTheRemoval'
                '/Kugg.Browser.Tests/*/SkillsLibraryTests/SkillsLibrarySupportsFoldersSubagentFrontmatterUploadsAndExpertsOnlyConsultation'
                '/Kugg.Browser.Tests/*/MermaidDiagramTests/HandbookRendersOfflineOnDemandAndRedrawsWhenTheThemeChanges'
            )
        }
        dotnet test --project tests/Kugg.Browser.Tests -c Release --no-build @selection
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}
finally {
    $env:PW_CHANNEL = $previousChannel
    $env:CHROME_BIN = $previousExecutable
    Pop-Location
}
