@echo off
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize /platform:x64 /target:winexe /out:"%~dp0Windows10HdrCalibrationTool.exe" "%~dp0Windows10HdrCalibrationTool.cs"
