@echo off
setlocal
cd /d "%~dp0.."
if not exist tests\obj mkdir tests\obj
set REFS=/r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll
set SETUP=
for %%f in (installer\setup\*.cs) do if /i not "%%~nxf"=="AssemblyInfo.cs" call set SETUP=%%SETUP%% %%f
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:exe /platform:x64 /nowarn:0649 /main:DevMonitor.Tests /out:tests\obj\DevMonitorTests.exe %REFS% src\*.cs installer\common\*.cs %SETUP% tests\Tests.cs
if errorlevel 1 exit /b 1
tests\obj\DevMonitorTests.exe
