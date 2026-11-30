@echo off
setlocal
set CSC="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist %CSC% (
  echo Error: .NET Framework C# compiler not found at %CSC%
  exit /b 1
)
echo Building MovieRecServer.exe...
%CSC% /nologo /target:exe /out:MovieRecServer.exe /r:System.Web.Extensions.dll src\Models.cs src\AuthService.cs src\DataStore.cs src\RecommendationEngine.cs src\ApiServer.cs src\Program.cs
if errorlevel 1 exit /b 1
echo Build succeeded: MovieRecServer.exe
