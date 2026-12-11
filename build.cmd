@echo off
rem Build with the .NET Framework 4.x compiler that ships with Windows.
setlocal
cd /d "%~dp0"
if not exist bin mkdir bin
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 ^
  /out:bin\HoverBright.exe ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Management.dll /r:System.Web.Extensions.dll /r:System.Core.dll ^
  src\*.cs
if errorlevel 1 exit /b 1
echo Built: %~dp0bin\HoverBright.exe
