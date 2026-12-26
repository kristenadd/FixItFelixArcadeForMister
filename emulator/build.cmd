@echo off
rem Builds FelixEmu.exe with the C# compiler that is part of Windows. Nothing to install.
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
cd /d "%~dp0"
if not exist dist mkdir dist
if not exist build mkdir build
"%CSC%" /nologo /warn:4 /warnaserror /optimize+ /out:build\CpuTest.exe test\CpuTest.cs src\Z80.cs || exit /b 1
build\CpuTest.exe || exit /b 1
"%CSC%" /nologo /warn:4 /optimize+ /target:winexe /platform:anycpu /out:dist\FelixEmu.exe ^
  /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll src\*.cs || exit /b 1
echo Built dist\FelixEmu.exe
