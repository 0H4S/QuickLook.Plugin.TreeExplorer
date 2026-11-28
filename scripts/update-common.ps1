<#
  Atualiza libs\QuickLook.Common.dll a partir do QuickLook instalado.
  Rode isto quando o QuickLook lancar uma versao nova (a API IViewer/ContextObject muda raramente).

  Uso: powershell -ExecutionPolicy Bypass -File scripts\update-common.ps1 [-QuickLookDir "C:\caminho\do\QuickLook"]
#>
param([string]$QuickLookDir)
$ErrorActionPreference = 'Stop'
Set-Location (Join-Path $PSScriptRoot '..')

if (-not $QuickLookDir) {
  $candidates = @(
    "$env:LOCALAPPDATA\Programs\QuickLook",
    "$env:ProgramFiles\QuickLook",
    "${env:ProgramFiles(x86)}\QuickLook"
  )
  $QuickLookDir = $candidates | Where-Object { Test-Path (Join-Path $_ 'QuickLook.Common.dll') } | Select-Object -First 1
}
if (-not $QuickLookDir) { throw 'QuickLook.Common.dll nao encontrado. Informe -QuickLookDir.' }

Copy-Item (Join-Path $QuickLookDir 'QuickLook.Common.dll') 'libs\QuickLook.Common.dll' -Force
Write-Host "Atualizado a partir de: $QuickLookDir" -ForegroundColor Green
