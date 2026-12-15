param(
    [string]$ExecutablePath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist\Aetheris.exe'),
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'tests\UiAutomationSmoke\UiAutomationSmoke.csproj'

if (-not (Test-Path $ExecutablePath)) {
    throw "Executável não encontrado: $ExecutablePath"
}
if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'O .NET SDK é necessário para compilar e executar os testes FlaUI.'
}

Write-Host "Executável sob teste: $ExecutablePath"
Write-Host 'Escopo: inicialização, navegação do módulo Componentes e responsividade.'
Write-Host 'As otimizações do Windows não são aplicadas por esta suíte.'
& dotnet run --project $project -c $Configuration -- $ExecutablePath
if ($LASTEXITCODE -ne 0) {
    throw "Testes FlaUI falharam com código $LASTEXITCODE."
}
Write-Host 'Testes FlaUI aprovados.'
