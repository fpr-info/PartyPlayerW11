@echo off
rem Baut PartyPlayer.exe mit dem in Windows enthaltenen C#-Compiler (.NET Framework 4.x)
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo csc.exe nicht gefunden - .NET Framework 4.x fehlt.
  exit /b 1
)
if not exist "%~dp0dist" mkdir "%~dp0dist"
set ICON=
if exist "%~dp0src\app.ico" set ICON=/win32icon:"%~dp0src\app.ico"
"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu %ICON% /out:"%~dp0dist\PartyPlayer.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.CSharp.dll /r:System.Web.Extensions.dll ^
  "%~dp0src\Program.cs"
exit /b %ERRORLEVEL%
