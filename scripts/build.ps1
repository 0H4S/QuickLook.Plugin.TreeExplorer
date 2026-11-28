<#
  Compila o plugin e gera o arquivo instalavel .qlplugin
  Requisitos: .NET SDK 6+ (https://dotnet.microsoft.com/download). Nao precisa de Visual Studio.

  Uso:   powershell -ExecutionPolicy Bypass -File scripts\build.ps1
  Saida: bin\Release\QuickLook.Plugin.TreeExplorer.qlplugin
#>
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

dotnet build -c Release
if ($LASTEXITCODE -ne 0) { throw 'Falha no build' }

$out = Join-Path (Get-Location) 'bin\Release\QuickLook.Plugin.TreeExplorer.qlplugin'
Write-Host ''
Write-Host "Plugin gerado: $out" -ForegroundColor Green
Write-Host 'Instalacao: selecione o arquivo .qlplugin no Explorer, aperte ESPACO e clique em "Install"; reinicie o QuickLook.'
