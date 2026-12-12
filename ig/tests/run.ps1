# Builds and runs the CIGI decoder tests with Visual Studio's C++ compiler. Unreal is not needed.
$ErrorActionPreference = 'Stop'
$installer = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
$vs = & "$installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'Visual Studio with the C++ tools is not installed.' }
if (-not (Test-Path "${env:ProgramFiles(x86)}\Windows Kits\10\Include\*\ucrt\stddef.h")) {
    throw 'The Windows SDK is not installed. Add it in the Visual Studio Installer, or use g++ (see ig/README.md).'
}

$out = Join-Path $PSScriptRoot 'bin'
New-Item -ItemType Directory -Force $out | Out-Null
$build = @"
@echo off
set "PATH=%PATH%;$installer"
call "$vs\VC\Auxiliary\Build\vcvars64.bat" >nul || exit /b 1
cd /d "$out"
cl /nologo /std:c++20 /EHsc /W4 /WX /Fe:CigiDecoderTests.exe "$PSScriptRoot\CigiDecoderTests.cpp" "$PSScriptRoot\..\Source\UavTrainerIg\Cigi\CigiDecoder.cpp" || exit /b 1
CigiDecoderTests.exe "$PSScriptRoot\class-frame.bin"
"@
$script = Join-Path $out 'build.cmd'
[IO.File]::WriteAllText($script, $build)
& $env:ComSpec /d /c "`"$script`""
exit $LASTEXITCODE
