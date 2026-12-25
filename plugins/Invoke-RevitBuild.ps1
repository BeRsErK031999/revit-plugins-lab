# Use a private SDK selection directory for 2027. Leave the repository global.json unchanged.
function Invoke-RevitBuild {
    param([string] $DotNet, [string] $Year, [string] $Work, [string[]] $Arguments)
    if ($Year -ne '2027') {
        & $DotNet build @Arguments
        return
    }
    $localSdk = Join-Path $PSScriptRoot '../tools/.dotnet/dotnet.exe'
    if (Test-Path -LiteralPath $localSdk) {
        if (& $localSdk --list-sdks | Where-Object { $_ -match '^10\.' }) { $DotNet = $localSdk }
    }
    $versions = @(& $DotNet --list-sdks | Where-Object { $_ -match '^10\.' } | ForEach-Object { ($_ -split ' ')[0] })
    if (!$versions.Count) { throw 'Revit 2027 requires .NET SDK 10.' }
    @{ sdk = @{ version = $versions[-1]; rollForward = 'latestPatch' } } | ConvertTo-Json |
        Set-Content -LiteralPath (Join-Path $Work 'global.json') -Encoding UTF8
    Push-Location -LiteralPath $Work
    try { & $DotNet build @Arguments }
    finally { Pop-Location }
}
