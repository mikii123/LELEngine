<#
.SYNOPSIS
	Builds glfw3.dll, vma.dll and shaderc_shared.dll for win-x64 from the sources versions.env pins.
.DESCRIPTION
	Needs a Visual Studio (or its Build Tools) with the C++ toolset versions.env names, git and Python 3. CMake and Ninja are downloaded
	(pinned by hash). Everything is written under -WorkDir; the libraries end up in <WorkDir>/out/win-x64. The environment
	variable CMAKE_BUILD_PARALLEL_LEVEL limits how many compilers run at once (Ninja's default: two more than the processors).
#>
param([string]$WorkDir = (Join-Path ([IO.Path]::GetTempPath()) 'lelengine-natives'))

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$here = $PSScriptRoot
. (Join-Path $here 'scripts/common.ps1')
$v = Read-Versions (Join-Path $here 'versions.env')

$cache = Join-Path $WorkDir 'cache'
$src = Join-Path $WorkDir 'src'
$build = Join-Path $WorkDir 'build/win-x64'
$out = Join-Path $WorkDir 'out/win-x64'
if (Test-Path $build) { Remove-Item -Recurse -Force $build }
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force $cache, $src, $build, $out | Out-Null

$cmake = Join-Path (Get-Archive $v.CMAKE_WINDOWS_URL $v.CMAKE_WINDOWS_SHA256 $cache) 'cmake-3.31.10-windows-x86_64/bin/cmake.exe'
$ninja = Join-Path (Get-Archive $v.NINJA_WINDOWS_URL $v.NINJA_WINDOWS_SHA256 $cache) 'ninja.exe'

$glfw = Get-Source glfw $v.GLFW_URL $v.GLFW_COMMIT $src
$vma = Get-Source vma $v.VMA_URL $v.VMA_COMMIT $src
$headers = Get-Source vulkan-headers $v.VULKAN_HEADERS_URL $v.VULKAN_HEADERS_COMMIT $src
$shaderc = Get-Source shaderc $v.SHADERC_URL $v.SHADERC_COMMIT $src
$glslang = Get-Source glslang $v.GLSLANG_URL $v.GLSLANG_COMMIT $src
$spirvTools = Get-Source spirv-tools $v.SPIRV_TOOLS_URL $v.SPIRV_TOOLS_COMMIT $src
$spirvHeaders = Get-Source spirv-headers $v.SPIRV_HEADERS_URL $v.SPIRV_HEADERS_COMMIT $src

# The x64 compiler's environment.
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$vs = & $vswhere -products * -property installationPath | Where-Object {
	(Test-Path "$_/VC/Tools/MSVC/$($v.MSVC_TOOLSET)*/include") -and (Test-Path "$_/VC/Auxiliary/Build/vcvarsall.bat")
} | Select-Object -First 1
if (-not $vs) { throw "No Visual Studio with the C++ toolset $($v.MSVC_TOOLSET) (x64) was found." }
$env:PATH += ';' + (Split-Path $vswhere)
$vcvars = Join-Path $vs 'VC/Auxiliary/Build/vcvars64.bat'
cmd /c "`"$vcvars`" -vcvars_ver=$($v.MSVC_TOOLSET) >nul && set" | ForEach-Object {
	if ($_ -match '^([^=]+)=(.*)$') { Set-Item -Path "env:$($Matches[1])" -Value $Matches[2] }
}
if ($LASTEXITCODE -ne 0) { throw "vcvars64.bat -vcvars_ver=$($v.MSVC_TOOLSET) failed." }

# The static C runtime (no Visual C++ redistributable is needed), /O2, no debug information; /Brepro leaves the time and
# other changing data out, so the same sources and compiler give the same file.
$common = @(
	'-G', 'Ninja', "-DCMAKE_MAKE_PROGRAM=$ninja", '-DCMAKE_BUILD_TYPE=Release',
	'-DCMAKE_C_COMPILER=cl.exe', '-DCMAKE_CXX_COMPILER=cl.exe',
	'-DCMAKE_POLICY_DEFAULT_CMP0091=NEW', '-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded',
	'-DCMAKE_C_FLAGS_RELEASE=/O2 /Ob2 /DNDEBUG /Brepro', '-DCMAKE_CXX_FLAGS_RELEASE=/O2 /Ob2 /DNDEBUG /Brepro',
	'-DCMAKE_SHARED_LINKER_FLAGS_RELEASE=/INCREMENTAL:NO /OPT:REF /OPT:ICF /Brepro',
	'-DCMAKE_STATIC_LINKER_FLAGS_RELEASE=/Brepro')

function Build-Library([string]$name, [string]$source, [string]$target, [string]$library, [string]$as, [string[]]$options) {
	$dir = Join-Path $build $name
	Invoke-Tool $cmake (@('-S', $source, '-B', $dir) + $common + $options)
	Invoke-Tool $cmake @('--build', $dir, '--target', $target)
	Copy-Item (Join-Path $dir $library) (Join-Path $out $as)
}

Build-Library glfw $glfw glfw 'src/glfw3.dll' 'glfw3.dll' @(
	'-DBUILD_SHARED_LIBS=ON', '-DUSE_MSVC_RUNTIME_LIBRARY_DLL=OFF',
	'-DGLFW_BUILD_EXAMPLES=OFF', '-DGLFW_BUILD_TESTS=OFF', '-DGLFW_BUILD_DOCS=OFF', '-DGLFW_INSTALL=OFF')

Build-Library vma (Join-Path $here 'vma') vma 'vma.dll' 'vma.dll' @("-DVMA_DIR=$vma", "-DVULKAN_HEADERS_DIR=$headers")

# shaderc is the one library whose own speed is waited for (every program that is not in the shader cache), so it is inlined
# further (/Ob3) and generated as a whole at link time (/GL, /LTCG). An option given twice: the later one counts.
Build-Library shaderc $shaderc shaderc_shared 'libshaderc/shaderc_shared.dll' 'shaderc_shared.dll' @(
	'-DCMAKE_C_FLAGS_RELEASE=/O2 /Ob3 /GL /Gw /Gy /DNDEBUG /Brepro', '-DCMAKE_CXX_FLAGS_RELEASE=/O2 /Ob3 /GL /Gw /Gy /DNDEBUG /Brepro',
	'-DCMAKE_SHARED_LINKER_FLAGS_RELEASE=/INCREMENTAL:NO /OPT:REF /OPT:ICF /LTCG /Brepro',
	'-DCMAKE_STATIC_LINKER_FLAGS_RELEASE=/LTCG /Brepro',
	"-DSHADERC_GLSLANG_DIR=$glslang", "-DSHADERC_SPIRV_TOOLS_DIR=$spirvTools", "-DSHADERC_SPIRV_HEADERS_DIR=$spirvHeaders",
	'-DSHADERC_ENABLE_SHARED_CRT=OFF', '-DSHADERC_SKIP_TESTS=ON', '-DSHADERC_SKIP_EXAMPLES=ON', '-DSHADERC_SKIP_EXECUTABLES=ON',
	'-DSHADERC_SKIP_COPYRIGHT_CHECK=ON', '-DSPIRV_SKIP_EXECUTABLES=ON', '-DENABLE_GLSLANG_BINARIES=OFF')

Get-ChildItem $out | ForEach-Object { '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }
