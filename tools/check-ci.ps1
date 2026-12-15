# Normal pushes and local checks use the same test selection. Tags opt into all Chrome cases.
param([string]$Version = '0.2.0', [switch]$FullBrowserTests)

$ErrorActionPreference = 'Stop'
$previous = @{}
foreach ($key in 'PATH', 'CHROME_BIN', 'PARITY_ONLY', 'PARITY_MOTION', 'PW_CHANNEL', 'KUGG_REQUIRE_PYTHON_TESTS') {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}
$pythonHome = $null
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $env:CHROME_BIN = $env:PARITY_ONLY = $env:PARITY_MOTION = $null
    $env:PW_CHANNEL = 'chrome'
    $env:KUGG_REQUIRE_PYTHON_TESTS = '1'
    if ($IsWindows) {
        # Windows Python installs often expose only python.exe and a Store stub for python3.
        # The runner needs a real python3.exe. Give this process a private venv launcher.
        $python = Get-Command python3.exe -CommandType Application -ErrorAction SilentlyContinue
        if (!$python -or $python.Source -like '*\Microsoft\WindowsApps\*') {
            $pythonHome = [IO.Directory]::CreateTempSubdirectory('kugg-ci-python-')
            python -m venv --without-pip $pythonHome.FullName
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
            $bin = Join-Path $pythonHome.FullName 'Scripts'
            Copy-Item -LiteralPath (Join-Path $bin 'python.exe') -Destination (Join-Path $bin 'python3.exe')
            $env:PATH = "$bin;$env:PATH"
        }
    }
    python3 --version
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    dotnet build Kugg.slnx -c Release "-p:Version=$Version"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if ($IsLinux) {
        # Ubuntu can expose the same Chrome through both /usr/bin and /bin.
        $stable = Get-Command google-chrome-stable -CommandType Application -TotalCount 1 -ErrorAction SilentlyContinue
        if ($stable) {
            $env:CHROME_BIN = $stable.Source
            if (!(Test-Path -LiteralPath $env:CHROME_BIN -PathType Leaf)) {
                throw "Chrome executable not found at '$env:CHROME_BIN'."
            }
        } elseif ($env:GITHUB_ACTIONS -eq 'true' -and !(Get-Command google-chrome -ErrorAction SilentlyContinue)) {
            pwsh -File tests/Kugg.Browser.Tests/bin/Release/net11.0/playwright.ps1 install --with-deps chrome
            if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
        }
    }

    $filters = @()
    if (!$FullBrowserTests) {
        $filters = @(
            '--minimum-expected-tests', '22', '--filter-query'
            '/!Kugg.Browser.Tests'
            '/Kugg.Browser.Tests/*/StartupTests/SupportedBrowserOpensDashboard'
            '/Kugg.Browser.Tests/*/JobsTests/SelectingRowFocusesItsBoardCard'
            '/Kugg.Browser.Tests/*/MermaidDiagramTests/HandbookRendersOfflineOnDemandAndRedrawsWhenTheThemeChanges'
            '/Kugg.Browser.Tests/*/WorkspaceNavigationTests'
            '/Kugg.Browser.Tests/*/SkillQualityViewTests'
            '/Kugg.Browser.Tests/*/RepolessBoardUiTests'
        )
    }
    # Keep failing test names visible even after hundreds of lines of simulated runner output.
    $failures = [Collections.Generic.List[string]]::new()
    $remaining = 0
    # Both projects spawn real servers and workers. Keep parallelism within each project
    # so a burst of worker launches cannot starve the browser fixtures at startup.
    dotnet test --solution Kugg.slnx -c Release --no-build --max-parallel-test-modules 1 @filters 2>&1 | ForEach-Object {
        $line = "$_" -replace '\x1b\[[0-9;]*m', ''
        if ($line -match '^\s*failed Kugg\.') { $remaining = 4 }
        if ($remaining -gt 0) {
            $failures.Add($line)
            $remaining--
        }
        $_
    }
    $result = $LASTEXITCODE
    if ($result -ne 0 -and $failures.Count) {
        $failures
        if ($env:GITHUB_ACTIONS -eq 'true') {
            $message = ($failures -join "`n").Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
            Write-Output "::error title=Failed tests::$message"
        }
    }
    exit $result
}
finally {
    foreach ($key in $previous.Keys) {
        [Environment]::SetEnvironmentVariable($key, $previous[$key])
    }
    if ($pythonHome) { $pythonHome.Delete($true) }
    Pop-Location
}
