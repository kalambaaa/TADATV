@echo off
rem TADATV programini derler. Windows'un kendi C# derleyicisi yeterlidir, baska arac gerekmez.
setlocal
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /nowarn:0649 /unsafe /optimize+ /platform:x64 /codepage:65001 /target:winexe ^
 /r:System.Web.Extensions.dll /r:System.Windows.Forms.dll /r:System.Numerics.dll /r:System.Xml.dll ^
 /win32icon:src\simge.ico /res:src\ldpc.txt,ldpc.txt /res:web\index.html,index.html /res:web\panel.css,panel.css /res:web\panel.js,panel.js ^
 /out:TADATV.exe src\*.cs
if errorlevel 1 (echo DERLENEMEDI & exit /b 1)
echo Tamam: TADATV.exe
