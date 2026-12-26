# Builds Calio with the compiler that ships in Windows. No SDK or download needed.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$net = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
Push-Location $PSScriptRoot
try {
    if (-not (Test-Path assets\Calio.ico)) { & .\assets\make-icon.ps1 }
    & "$net\MSBuild.exe" Calio.csproj /nologo /v:minimal /t:Rebuild
    if ($LASTEXITCODE) { throw 'Build failed.' }
    if ($Test) {
        & "$net\csc.exe" /nologo /out:bin\CalioTests.exe /r:bin\Calio.exe /r:System.Net.Http.dll /r:System.Web.Extensions.dll /r:"$net\WPF\PresentationCore.dll" /r:"$net\WPF\WindowsBase.dll" tests\*.cs
        if ($LASTEXITCODE) { throw 'Test build failed.' }
        & .\bin\CalioTests.exe
        if ($LASTEXITCODE) { throw 'Tests failed.' }
    }
} finally { Pop-Location }
