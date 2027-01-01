# Windows version of install-dev.sh
#
# Packs the already built DLLs with mkrelease.ps1 and installs them in KSP.
# The debug DLL is installed unless -Release is given.

param(
	[switch]$Release, # install the release DLL
	[string]$KspDir   # default is the KSP_DIR environment variable, then KSP_DIR in the .csproj
)

$ErrorActionPreference = 'Stop'
$name = 'DockRotate'

if (-not $KspDir) { $KspDir = $env:KSP_DIR }
if (-not $KspDir) {
	$proj = [xml](Get-Content -Raw -LiteralPath "$PSScriptRoot\$name\$name.csproj")
	$KspDir = $proj.SelectSingleNode("//*[local-name()='KSP_DIR']").InnerText
}
$gameData = "$KspDir\GameData"
if (-not (Test-Path -LiteralPath $gameData -PathType Container)) {
	[Console]::Error.WriteLine("ABORTING: $gameData directory not found")
	exit 1
}

# a running game locks the DLL, and the installation would be left half removed
if (Get-Process -Name 'KSP_x64' -ErrorAction SilentlyContinue) {
	[Console]::Error.WriteLine('ABORTING: KSP is running, close it first')
	exit 1
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) "$name-$([Guid]::NewGuid())"
New-Item -ItemType Directory -Path $tmp | Out-Null
try {
	& "$PSScriptRoot\mkrelease.ps1" -Force -Zip "$tmp\$name.zip" -KspDir $KspDir
	if ($LASTEXITCODE -ne 0) { exit 1 }

	Expand-Archive -LiteralPath "$tmp\$name.zip" -DestinationPath $tmp
	$new = "$tmp\GameData\$name"
	if (-not $Release) {
		Move-Item -LiteralPath "$new\$name.dll" -Destination "$new\$name.releasedll"
		Move-Item -LiteralPath "$new\$name.debugdll" -Destination "$new\$name.dll"
	}

	$old = "$gameData\$name"
	if (Test-Path -LiteralPath $old) {
		Write-Host 'removing previous installation...'
		Remove-Item -LiteralPath $old -Recurse -Force
	}
	Write-Host "installing $(if ($Release) { 'release' } else { 'debug' }) build in $old..."
	Copy-Item -LiteralPath $new -Destination $gameData -Recurse
	Write-Host 'done.'
} finally {
	Remove-Item -LiteralPath $tmp -Recurse -Force
}
exit 0
