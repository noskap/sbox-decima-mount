# Loads the installed mount in s&box's test host: .\run.ps1 dsdc part_sam_body_suiti
$sbox = if ($env:SBOX_DIR) { $env:SBOX_DIR } else { 'C:\Program Files (x86)\Steam\steamapps\common\sbox' }
$env:SBOX_DIR = $sbox
dotnet build -c Release -v q --nologo $PSScriptRoot\hosttest.csproj | Select-String 'error'
$out = Join-Path $PSScriptRoot 'bin\Release\net10.0'
Copy-Item (Join-Path $sbox 'bin\managed\ProjectBuild.runtimeconfig.json') (Join-Path $out 'hosttest.runtimeconfig.json') -Force
& (Join-Path $sbox 'bin\dotnet\dotnet.exe') (Join-Path $out 'hosttest.dll') @args
