# Build the mount from this folder and install it into s&box (Windows; also runs under PowerShell on Linux).
#   .\install.ps1              build and install
#   .\install.ps1 -Uninstall   remove it again
#   .\install.ps1 -SboxDir "D:\SteamLibrary\steamapps\common\sbox"   if s&box isn't found
# Needs nothing but s&box itself: it brings its own .NET and compilers.
param(
	[switch]$Uninstall,
	[string]$SboxDir = $env:SBOX_DIR
)
$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$dll = 'package.local.decimaengine.dll'
$onWindows = [System.Environment]::OSVersion.Platform -eq 'Win32NT'

function Steam-Libraries {
	$roots = @()
	if ($onWindows) {
		foreach ($key in 'HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam') {
			$item = Get-ItemProperty -Path $key -ErrorAction SilentlyContinue
			if ($item.SteamPath) { $roots += $item.SteamPath }
			if ($item.InstallPath) { $roots += $item.InstallPath }
		}
		$roots += "${env:ProgramFiles(x86)}\Steam"
	} else {
		$roots += "$HOME/.local/share/Steam", "$HOME/.steam/steam", "$HOME/.var/app/com.valvesoftware.Steam/.local/share/Steam"
	}
	$libraries = @()
	foreach ($root in $roots) {
		$vdf = Join-Path $root 'steamapps/libraryfolders.vdf'
		if (-not (Test-Path -LiteralPath $vdf)) { continue }
		$libraries += $root
		foreach ($line in Get-Content -LiteralPath $vdf) {
			if ($line -match '^\s*"path"\s*"(.*)"\s*$') { $libraries += ($Matches[1] -replace '\\\\', '\') }
		}
	}
	$libraries | Select-Object -Unique
}

if ($SboxDir -and -not (Test-Path -LiteralPath (Join-Path $SboxDir 'bin/managed/ProjectBuild.dll'))) {
	throw "There is no s&box in '$SboxDir'. Leave out -SboxDir (and the SBOX_DIR variable) to have your Steam libraries searched for it."
}
if (-not $SboxDir) {
	foreach ($library in Steam-Libraries) {
		$candidate = Join-Path $library 'steamapps/common/sbox'
		if (Test-Path -LiteralPath (Join-Path $candidate 'bin/managed/ProjectBuild.dll')) { $SboxDir = $candidate; break }
	}
}
if (-not $SboxDir -or -not (Test-Path -LiteralPath (Join-Path $SboxDir 'bin/managed/ProjectBuild.dll'))) {
	throw 's&box was not found in your Steam libraries. Run again with -SboxDir "<path to steamapps\common\sbox>".'
}
$target = Join-Path $SboxDir 'mounts/DecimaEngine'

if ($Uninstall) {
	if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Recurse -Force }
	Write-Host "Removed $target"
	return
}
Write-Host "Building with s&box at $SboxDir"

# s&box's own .NET launcher; older s&box builds have none, so borrow the system one and point it at s&box's runtime
$launcher = Join-Path $SboxDir ($(if ($onWindows) { 'bin/dotnet/dotnet.exe' } else { 'bin/dotnet/dotnet' }))
$borrowed = $null
if (-not (Test-Path -LiteralPath $launcher)) {
	$system = Get-Command dotnet -ErrorAction SilentlyContinue
	if (-not $system) { throw "s&box has no .NET launcher and no system 'dotnet' was found; update s&box or install .NET." }
	$borrowed = Join-Path ([IO.Path]::GetTempPath()) ("decimaengine-dotnet-" + [Guid]::NewGuid())
	New-Item -ItemType Directory -Path $borrowed | Out-Null
	Copy-Item -LiteralPath $system.Source -Destination $borrowed
	$link = $(if ($onWindows) { 'Junction' } else { 'SymbolicLink' })
	foreach ($name in 'host', 'shared') {
		New-Item -ItemType $link -Path (Join-Path $borrowed $name) -Target (Join-Path $SboxDir "bin/dotnet/$name") | Out-Null
	}
	$launcher = Join-Path $borrowed (Split-Path -Leaf $system.Source)
	$env:DOTNET_ROOT = $borrowed
}

function Run-Tool([string[]]$arguments) {
	Push-Location -LiteralPath $SboxDir
	try {
		& $launcher @arguments 2>&1 | ForEach-Object { "$_" } |
			Where-Object { $_ -notmatch 'NullStaticReferences|Source2Shutdown|ShutdownSource2Logging' } | Write-Host
	} finally { Pop-Location }
}

try {
	# Compile with s&box's own compiler (the same rules, including the API whitelist, the game applies)
	$out = Join-Path $project 'build'
	New-Item -ItemType Directory -Force -Path $out | Out-Null
	Remove-Item -LiteralPath (Join-Path $out $dll) -ErrorAction SilentlyContinue
	Run-Tool @('bin/managed/ProjectBuild.dll', '--project', (Join-Path $project '.sbproj'), '--out', $out)
	if (-not (Test-Path -LiteralPath (Join-Path $out $dll))) { throw 'Build failed (see the messages above).' }

	# Shaders compile next to their source; the mount gets only the compiled ones
	$assets = Join-Path $project 'Assets'
	Get-ChildItem -LiteralPath $assets -Recurse -File -Filter '*_c' | Remove-Item -Force
	Run-Tool @('bin/managed/ShaderCompiler.dll', '-slang', '-assets', $assets)
	foreach ($shader in Get-ChildItem -LiteralPath (Join-Path $assets 'shaders') -Filter '*.shader') {
		if (-not (Test-Path -LiteralPath "$($shader.FullName)_c")) { throw "Shader build failed ($($shader.Name))." }
	}

	# Install: the assembly and the assets, without shader sources
	New-Item -ItemType Directory -Force -Path $target | Out-Null
	Copy-Item -LiteralPath (Join-Path $out $dll) -Destination $target -Force
	$installed = Join-Path $target 'Assets'
	if (Test-Path -LiteralPath $installed) { Remove-Item -LiteralPath $installed -Recurse -Force }
	Copy-Item -LiteralPath $assets -Destination $installed -Recurse
	Get-ChildItem -LiteralPath $installed -Recurse -File -Filter '*.shader' | Remove-Item -Force
	Write-Host "Installed to $target - restart s&box to pick it up"
} finally {
	if ($borrowed) { Remove-Item -LiteralPath $borrowed -Recurse -Force -ErrorAction SilentlyContinue }
}
