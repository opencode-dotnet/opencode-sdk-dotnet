[CmdletBinding()]
param(
    [Parameter(Mandatory, ParameterSetName = 'Record')][switch]$Record,
    [Parameter(Mandatory, ParameterSetName = 'Verify')][switch]$Verify
)

$ErrorActionPreference = 'Stop'
# Compare the persistent value, not the runner's process PATH. Preserve the distinction
# between absent, empty, REG_SZ and REG_EXPAND_SZ without logging user directories.
$key = Get-Item -LiteralPath 'HKCU:\Environment'
$state = 'absent'
if ($key.GetValueNames() -contains 'Path') {
    $kind = $key.GetValueKind('Path')
    $raw = $key.GetValue('Path', $null, 'DoNotExpandEnvironmentNames')
    if ($raw -isnot [string]) { throw 'Cannot read the Windows user PATH as a string.' }
    $state = "${kind}:$raw"
}
$bytes = [Text.Encoding]::Unicode.GetBytes($state)
$hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
if ($Record) {
    "fingerprint=$hash" >> $env:GITHUB_OUTPUT
} elseif ($hash -cne $env:EXPECTED_USER_PATH_HASH) {
    throw 'The Windows user PATH changed during tests. Check child CLI homes and DOTNET_ADD_GLOBAL_TOOLS_TO_PATH.'
}
