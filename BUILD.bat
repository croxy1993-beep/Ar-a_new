@echo off
rem Gerekli: .NET 8 SDK. Kurulum paketi icin ayrica Inno Setup 6.
cd /d "%~dp0"
dotnet publish Aria.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o out || goto :fail
set ISCC=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe
if exist "%ISCC%" ( "%ISCC%" installer.iss || goto :fail ) else ( echo Inno Setup bulunamadi, sadece out\Aria.exe uretildi. )
echo Tamam.
pause
exit /b 0
:fail
echo Derleme basarisiz.
pause
exit /b 1
