# Windows version of mkrelease.sh
#
# Checks the sources and packs the already built DLLs into a release zip.
# Build first: dotnet build . -c Release; dotnet build . -c Debug

param(
	[switch]$Force,   # create the zip even if the KSP or JSON versions don't match
	[string]$Zip,     # output file, default is tmp\DockRotate-<version>.zip
	[string]$KspDir   # default is the KSP_DIR environment variable, then KSP_DIR in the .csproj
)

$ErrorActionPreference = 'Stop'
$name = 'DockRotate'
$root = $PSScriptRoot

function Stop-Script([string]$msg) {
	[Console]::Error.WriteLine("ABORTING: $msg")
	exit 1
}

function Format-Version($v, [string[]]$fields) {
	($fields | ForEach-Object { $v.$_ }) -join '.'
}

if ($Zip) {
	# relative paths are relative to the caller's current directory
	$Zip = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Zip)
}

if (-not $KspDir) { $KspDir = $env:KSP_DIR }
if (-not $KspDir) {
	$proj = [xml](Get-Content -Raw -LiteralPath "$root\$name\$name.csproj")
	$KspDir = $proj.SelectSingleNode("//*[local-name()='KSP_DIR']").InnerText
}
if (-not (Test-Path -LiteralPath "$KspDir\GameData" -PathType Container)) {
	Stop-Script "$KspDir\GameData directory not found"
}

# version coherency

$info = Get-Content -Raw -LiteralPath "$root\$name\Properties\AssemblyInfo.cs"
if ($info -notmatch '(?m)^\[assembly: AssemblyVersion\s*\("([^"]+)"\)') {
	Stop-Script "can't find assembly version number"
}
$version = $Matches[1]
if ($info -notmatch '(?m)^\[assembly: AssemblyFileVersion\s*\("([^"]+)"\)' -or $Matches[1] -ne $version) {
	Stop-Script "version incoherency between AssemblyVersion and AssemblyFileVersion"
}

$dll = "$root\$name\bin\Release\$name.dll"
$debugDll = "$root\$name\bin\Debug\$name.dll"

$sources = Get-ChildItem -LiteralPath "$root\$name" -Recurse -Filter *.cs |
	Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }

# source spacing

$bad = $sources | Select-String -Pattern '\t | \t|[^\t]\t|[ \t]$|\bclass\b.*[ \t]:'
if ($bad) {
	$bad | ForEach-Object { [Console]::Error.WriteLine("$($_.Path):$($_.LineNumber):$($_.Line)") }
	Stop-Script 'found bad spacing, see above'
}
Write-Host 'source spacing is ok'

# DLLs must be up to date

foreach ($d in @(@($dll, 'Release'), @($debugDll, 'Debug'))) {
	$build = "run: dotnet build . -c $($d[1])"
	if (-not (Test-Path -LiteralPath $d[0])) {
		Stop-Script "$($d[0]) not found, $build"
	}
	$built = (Get-Item -LiteralPath $d[0]).LastWriteTimeUtc
	$newer = $sources | Where-Object { $_.LastWriteTimeUtc -gt $built } | Select-Object -First 1
	if ($newer) {
		Stop-Script "$($newer.Name) is newer than $($d[0]), $build"
	}
	$dllVersion = [Reflection.AssemblyName]::GetAssemblyName($d[0]).Version.ToString()
	if ($dllVersion -ne $version) {
		Stop-Script "$($d[0]) version is $dllVersion, source version is $version, $build"
	}
}

# KSP and JSON versions

$problems = @()
$json = Get-Content -Raw -LiteralPath "$root\Resources\$name.version" | ConvertFrom-Json
$jsonVersion = Format-Version $json.VERSION 'MAJOR', 'MINOR', 'PATCH', 'BUILD'
if ($jsonVersion -ne $version) {
	$problems += "DLL version is $version, JSON version is $jsonVersion"
}
$kspVersion = $null
if (Test-Path -LiteralPath "$KspDir\readme.txt") {
	$kspVersion = Get-Content -LiteralPath "$KspDir\readme.txt" -TotalCount 30 |
		Where-Object { $_ -match '^\s*Version\s+(\S+)\s*$' } |
		ForEach-Object { $Matches[1] } | Select-Object -First 1
}
$jsonKspVersion = Format-Version $json.KSP_VERSION 'MAJOR', 'MINOR', 'PATCH'
if (-not $kspVersion) {
	$problems += "can't find KSP version number"
} elseif ($kspVersion -ne $jsonKspVersion) {
	$problems += "KSP version is $kspVersion, JSON version is $jsonKspVersion"
}

$suffix = ''
if ($problems) {
	$problems | ForEach-Object { [Console]::Error.WriteLine("PROBLEM: $_") }
	if (-not $Force) {
		Stop-Script 'use -Force to force zip creation'
	}
	[Console]::Error.WriteLine('RESUMING: -Force option activated, forcing zip creation')
	$suffix = '-forced'
}
if (-not $Zip) {
	$Zip = "$root\tmp\$name-$version$suffix.zip"
}

# ModuleManager is part of the release

$mm = @(Get-ChildItem -LiteralPath "$KspDir\GameData" -File |
	Where-Object { $_.Name -like 'ModuleManager.*.dll' })
if ($mm.Count -ne 1) {
	Stop-Script "there should be one ModuleManager.*.dll in GameData, there are $($mm.Count): $($mm.Name -join ', ')"
}

# zip entry name -> source file

$files = [ordered]@{
	"GameData/$($mm[0].Name)" = $mm[0].FullName
	'GameData/ModuleManagerLicense.md' = "$root\ModuleManagerLicense.md"
	"GameData/$name/$name.dll" = $dll
	"GameData/$name/$name.debugdll" = $debugDll
	"GameData/$name/README.md" = "$root\README.md"
	"GameData/$name/LICENSE.md" = "$root\LICENSE.md"
}
$resources = (Get-Item -LiteralPath "$root\Resources").FullName
Get-ChildItem -LiteralPath $resources -Recurse -File | ForEach-Object {
	$rel = $_.FullName.Substring($resources.Length + 1).Replace('\', '/')
	$files["GameData/$name/$rel"] = $_.FullName
}

Write-Host "generating release $Zip"
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $Zip) | Out-Null
if (Test-Path -LiteralPath $Zip) { Remove-Item -LiteralPath $Zip }

# Compress-Archive can write backslashes in entry names, which breaks unzip on Linux and Mac
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
$archive = [IO.Compression.ZipFile]::Open($Zip, 'Create')
try {
	foreach ($entry in $files.Keys) {
		Write-Host "  $entry"
		[IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $files[$entry], $entry) | Out-Null
	}
} finally {
	$archive.Dispose()
}
Write-Host ('generated {0} {1:N0} KB' -f $Zip, ((Get-Item -LiteralPath $Zip).Length / 1KB))
exit 0
