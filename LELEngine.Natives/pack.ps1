<#
.SYNOPSIS
	Packs the built libraries into packages/LELEngine.Native.{Glfw,Vma,Shaderc}.<version>.nupkg.
.DESCRIPTION
	Reads <WorkDir>/out/{win-x64,linux-x64,osx-arm64} (build-windows.ps1 and the Dockerfile write them), checks the files
	(scripts/check.py) and packs them with the versions of versions.env. Prints the SHA-256 of every library for README.md.
	A version that is in packages/ already is an error: give a rebuild a new number in versions.env and delete the old file.
	-Library packs only the ones it names: ./pack.ps1 -WorkDir <folder> -Library Shaderc
#>
param([string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) 'lelengine-natives'),
	[ValidateSet('Glfw', 'Vma', 'Shaderc')][string[]]$Library = @('Glfw', 'Vma', 'Shaderc'))

$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
. (Join-Path $here 'scripts/common.ps1')
$v = Read-Versions (Join-Path $here 'versions.env')
$binaries = (Join-Path $WorkDir 'out') -replace '\\', '/'
$packages = Join-Path $here 'packages'

Invoke-Tool python @((Join-Path $here 'scripts/check.py'), $WorkDir)

function Pack-Library([string]$library, [string]$version, [string]$name, [string]$url, [string]$file, [string[]]$licenses) {
	$package = Join-Path $packages "LELEngine.Native.$library.$version.nupkg"
	if (Test-Path $package) { throw "$package exists. NuGet caches packages by version: give the rebuild a new one in versions.env." }
	$objects = (Join-Path $WorkDir "pack/$library/") -replace '\\', '/'
	if (Test-Path $objects) { Remove-Item -Recurse -Force $objects }
	Invoke-Tool dotnet @('pack', (Join-Path $here 'pack/LELEngine.Native.csproj'), '--nologo', '-v', 'quiet', '-c', 'Release', '-o', $packages,
		"-p:Library=$library", "-p:LibraryVersion=$version", "-p:LibraryUrl=$url", "-p:Binaries=$binaries",
		"-p:LibraryDescription=$name for LELEngine (win-x64 / linux-x64 / osx-arm64). Built by LELEngine.Natives.",
		"-p:WindowsFile=$file.dll", "-p:LinuxFile=lib$file.so", "-p:MacFile=lib$file.dylib",
		"-p:MainLicense=$($licenses[0])", "-p:Licenses=$($licenses -join '%2C')",
		"-p:BaseOutputPath=$objects", "-p:BaseIntermediateOutputPath=$objects", "-p:MSBuildProjectExtensionsPath=$objects")
	Write-Host "$package"
}

New-Item -ItemType Directory -Force $packages | Out-Null
if ($Library -contains 'Glfw') { Pack-Library Glfw $v.GLFW_PACKAGE "GLFW $($v.GLFW_TAG)" $v.GLFW_URL glfw3 @('GLFW.txt') }
if ($Library -contains 'Vma') { Pack-Library Vma $v.VMA_PACKAGE "Vulkan Memory Allocator $($v.VMA_TAG)" $v.VMA_URL vma @('VulkanMemoryAllocator.txt') }
if ($Library -contains 'Shaderc') { Pack-Library Shaderc $v.SHADERC_PACKAGE "shaderc $($v.SHADERC_TAG)" $v.SHADERC_URL shaderc_shared @('shaderc.txt', 'glslang.txt', 'SPIRV-Tools.txt', 'SPIRV-Headers.txt') }

foreach ($rid in 'win-x64', 'linux-x64', 'osx-arm64') {
	Get-ChildItem (Join-Path $binaries $rid) -File | Sort-Object Name | ForEach-Object {
		'| `{0}/{1}` | `{2}` |' -f $rid, $_.Name, (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
	}
}
