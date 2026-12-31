@echo off
setlocal
cd /d "%~dp0.."
set "CSC=%windir%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%windir%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
"%CSC%" /nologo /target:exe /main:GridTests /warn:1 /out:tests\GridTests.exe ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll ^
  /r:System.Web.Extensions.dll /r:System.Net.Http.dll /r:System.Security.dll /r:System.Management.dll ^
  /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /recurse:src\*.cs tests\GridTests.cs
if errorlevel 1 exit /b 1
tests\GridTests.exe
exit /b %errorlevel%
