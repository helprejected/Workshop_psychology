@echo off
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo Could not find the built-in .NET Framework 4 x64 C# compiler at "%CSC%".
  echo MurmurBuddy needs 64-bit Windows with .NET Framework 4.x installed.
  exit /b 1
)

if not exist "buddy\Buddy.xaml" (
  echo Missing buddy\Buddy.xaml; cannot build MurmurBuddy.exe.
  exit /b 1
)

if not exist "buddy\Murmur.ico" (
  echo Missing buddy\Murmur.ico; cannot build MurmurBuddy.exe.
  exit /b 1
)

"%CSC%" /nologo /target:winexe /platform:x64 /optimize+ /win32icon:"%~dp0buddy\Murmur.ico" /out:"%~dp0MurmurBuddy.exe" ^
  /lib:"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\WPF" ^
  /reference:System.dll ^
  /reference:System.Core.dll ^
  /reference:System.Security.dll ^
  /reference:System.Web.Extensions.dll ^
  /reference:System.Net.Http.dll ^
  /reference:System.Xaml.dll ^
  /reference:PresentationFramework.dll ^
  /reference:PresentationCore.dll ^
  /reference:WindowsBase.dll ^
  /reference:System.Windows.Forms.dll ^
  /reference:System.Drawing.dll ^
  /resource:buddy\Buddy.xaml,Buddy.xaml ^
  buddy\*.cs
if errorlevel 1 (
  echo Failed to build MurmurBuddy.exe.
  exit /b 1
)

echo Built MurmurBuddy.exe
exit /b 0
