param(
    [string]$GameDirectory = 'C:\Program Files (x86)\Steam\steamapps\common\Blood West'
)
$ErrorActionPreference = 'Stop'
$managed = Join-Path $GameDirectory 'Blood West_Data\Managed'
$core = Join-Path $GameDirectory 'BepInEx\core'
foreach ($file in @((Join-Path $managed 'BloodWest.dll'), (Join-Path $core 'BepInEx.dll'), (Join-Path $core '0Harmony.dll'))) {
    if (-not (Test-Path -LiteralPath $file)) { throw "Missing dependency: $file" }
}
$dotnet = (Get-Command dotnet -ErrorAction Stop).Source
$sdk = @(& $dotnet --list-sdks) | Select-Object -Last 1
if ($sdk -notmatch '^([^ ]+) \[(.+)\]$') { throw 'Install a .NET SDK (not only the runtime).' }
$compiler = Join-Path $Matches[2] ($Matches[1] + '\Roslyn\bincore\csc.dll')
if (-not (Test-Path -LiteralPath $compiler)) { throw "Compiler not found: $compiler" }
Push-Location $PSScriptRoot
try {
    New-Item -ItemType Directory -Force -Path dist,obj | Out-Null
    $arguments = @('/nostdlib+', '/target:library', '/langversion:latest', '/deterministic+',
        '/out:dist/BloodWestBlink.dll', 'src/Blink.cs', 'src/BlinkHand.cs', 'src/BlinkAudio.cs')
    $arguments += Get-ChildItem -LiteralPath $managed -Filter '*.dll' | Sort-Object Name | ForEach-Object { '/r:"' + $_.FullName + '"' }
    $arguments += '/r:"' + (Join-Path $core 'BepInEx.dll') + '"'
    $arguments += '/r:"' + (Join-Path $core '0Harmony.dll') + '"'
    [IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'obj\build.rsp'), $arguments)
    & $dotnet $compiler /noconfig '@obj/build.rsp'
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }
    Get-FileHash -LiteralPath 'dist\BloodWestBlink.dll' -Algorithm SHA256
} finally { Pop-Location }
