# Local checks and Ubuntu CI use the same selection.
# -Suite runs one part of the full regression, so that CI can give each part a machine of its own.
# BrowserRest is everything BrowserWork leaves out, so a new test always belongs to one of them.
param(
    [string]$Version = '0.2.0', [switch]$FullBrowserTests, [switch]$NoBuild, [switch]$Chromium,
    [ValidateSet('All', 'Core', 'BrowserWork', 'BrowserRest')][string]$Suite = 'All'
)

$ErrorActionPreference = 'Stop'
$previous = @{}
foreach ($key in 'PATH', 'CHROME_BIN', 'PARITY_ONLY', 'PARITY_MOTION', 'PW_CHANNEL') {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}
$pythonHome = $null
$gitBin = $null
Push-Location (Join-Path $PSScriptRoot '..')
try {
    $env:CHROME_BIN = $env:PARITY_ONLY = $env:PARITY_MOTION = $null
    $env:PW_CHANNEL = $null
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
    if (!$NoBuild) {
        dotnet build Kugg.slnx -c Release "-p:Version=$Version"
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    if ($Chromium) {
        $env:PW_CHANNEL = 'chromium'
    } elseif ($IsLinux) {
        # Ubuntu can expose the same Chrome through both /usr/bin and /bin.
        $stable = Get-Command google-chrome-stable -CommandType Application -TotalCount 1 -ErrorAction SilentlyContinue
        if ($stable) {
            $env:CHROME_BIN = $stable.Source
            if (!(Test-Path -LiteralPath $env:CHROME_BIN -PathType Leaf)) {
                throw "Chrome executable not found at '$env:CHROME_BIN'."
            }
        }
    }

    $filters = @('--minimum-expected-tests', '11')
    $projects = @('--solution', 'Kugg.slnx')
    $work = @('Boards', 'Jobs', 'Agents') | ForEach-Object { "Kugg.Browser.Tests.Features.$_*" }
    if ($Suite -eq 'BrowserWork') {
        $projects = @('--project', 'tests/Kugg.Browser.Tests')
        $filters = @('--minimum-expected-tests', '100', '--filter-namespace') + $work
    } elseif ($Suite -eq 'BrowserRest') {
        $projects = @('--project', 'tests/Kugg.Browser.Tests')
        $filters = @('--minimum-expected-tests', '100', '--filter-not-namespace') + $work
    } elseif ($Suite -eq 'Core') {
        $projects = @('--test-modules', 'tests/Kugg.Tests/bin/Release/net11.0/Kugg.Tests.dll;tests/Kugg.UnitTests/bin/Release/net11.0/Kugg.UnitTests.dll')
        $filters = @('--minimum-expected-tests', '1600')
    } elseif (!$FullBrowserTests) {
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
    if ($IsMacOS) {
        # Resolve Apple's dispatcher once. Keep custom Git installations and all other PATH entries intact.
        if ((Get-Command git -CommandType Application -TotalCount 1).Source -eq '/usr/bin/git') {
            $git = xcrun --find git
            if ($LASTEXITCODE -eq 0 -and $git -and $git -ne '/usr/bin/git') {
                $gitBin = [IO.Directory]::CreateTempSubdirectory('kugg-test-git-')
                $null = [IO.File]::CreateSymbolicLink((Join-Path $gitBin.FullName 'git'), $git)
                $env:PATH = "$($gitBin.FullName):$env:PATH"
            }
        }
    }
    # The tests mostly wait for servers and pages. Four threads leave a larger computer idle.
    if ([Environment]::ProcessorCount -ge $(if ($IsLinux) { 8 } else { 16 }) -and !$IsWindows) { $filters = @('--max-threads', '8') + $filters }
    # Keep failing test names visible even after hundreds of lines of simulated runner output.
    $failures = [Collections.Generic.List[string]]::new()
    $remaining = 0
    $timings = [Collections.Generic.List[string]]::new()
    # Both projects spawn real servers and workers. Keep parallelism within each project
    # so a burst of worker launches cannot starve the browser fixtures at startup.
    $build = if ($Suite -eq 'Core') { @() } else { @('-c', 'Release', '--no-build') }
    dotnet test @projects @build --max-parallel-test-modules 1 --show-slowest-tests 10 --fail-skips on @filters 2>&1 | ForEach-Object {
        $line = "$_" -replace '\x1b\[[0-9;]*m', ''
        if ($env:GITHUB_STEP_SUMMARY) {
            if ($line -match '(Kugg\.(Browser\.)?Tests\.dll .*(?:passed|failed) \[.*)$') {
                $timings.Add($Matches[1])
            } elseif ($line -match '^\s*(\d[^\r\n]*?\s+Kugg\.(Browser\.)?Tests\.[\w.]+)') {
                $timings.Add($Matches[1])
            }
        }
        # Include the expected and actual values after xUnit's collection diff marker.
        if ($line -match '^\s*failed Kugg\.') { $remaining = 6 }
        if ($remaining -gt 0) {
            $failures.Add($line)
            $remaining--
        }
        $_
    }
    $result = $LASTEXITCODE
    if ($timings.Count) {
        @('### Test durations and slowest cases', '', 'Times overlap within each test project.', '') +
            @($timings | Select-Object -Unique | ForEach-Object { "    $_" }) |
            Add-Content -LiteralPath $env:GITHUB_STEP_SUMMARY -ErrorAction Continue
    }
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
    if ($gitBin) { $gitBin.Delete($true) }
    if ($pythonHome) { $pythonHome.Delete($true) }
    Pop-Location
}
