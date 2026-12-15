param([string]$Project, [switch]$Preview)
$ErrorActionPreference = 'Stop'
try {
    $runtimePython = Join-Path $PSScriptRoot 'runtime\python\python.exe'
    if (-not (Test-Path -LiteralPath $runtimePython)) { throw 'Extract the complete Antigravity Win64 ZIP first.' }
    & $runtimePython -B (Join-Path $PSScriptRoot 'tools\verify_package.py') --root $PSScriptRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    if (-not $Project) {
        $Project = (Read-Host 'Unity project folder (contains Assets and ProjectSettings)').Trim().Trim('"')
    }
    $installArguments = @((Join-Path $PSScriptRoot 'antigravity\install.py'), '--project', $Project)
    if (-not $Preview) { $installArguments += '--apply' }
    & $runtimePython -B @installArguments
    exit $LASTEXITCODE
} catch {
    Write-Error $_
    exit 2
}
