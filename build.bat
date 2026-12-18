@echo off
rem Recompile Hevc2Gif.exe a partir de Hevc2Gif.cs (compilateur fourni avec Windows, rien a installer).
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /platform:anycpu /codepage:65001 /out:Hevc2Gif.exe /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll Hevc2Gif.cs
if errorlevel 1 (echo ECHEC de la compilation & exit /b 1)
echo OK : Hevc2Gif.exe
