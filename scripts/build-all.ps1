[CmdletBinding()]
param(
    [ValidateSet('Debug','Release')]
    [string]$Configuration = 'Release',
    [ValidateSet('win-x64')]
    [string]$Runtime = 'win-x64',
    [switch]$SkipPublish,
    [switch]$CleanNativeBuild
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

# Some shells/CI sessions expose an empty TMP. MSBuild treats every output path
# as a child of an empty TMP and emits a false MSB8029 warning.
if ([string]::IsNullOrWhiteSpace($env:TEMP)) {
    $env:TEMP = Join-Path $env:LOCALAPPDATA 'Temp'
}
if ([string]::IsNullOrWhiteSpace($env:TMP)) {
    $env:TMP = $env:TEMP
}

$root = Split-Path -Parent $PSScriptRoot
$nativeRoot = Join-Path $root 'native-core'
$nativeBuild = Join-Path $nativeRoot 'build'
$nativeStage = Join-Path $root 'app\native'
$project = Join-Path $root 'app\Aetheris.csproj'
$dist = Join-Path $root 'dist'
$publishStage = Join-Path $root '_publish_staging'

# Fail fast before compiling if the published executable is still running.
# Windows locks a running single-file EXE, so replacing dist would otherwise fail
# at the final step after spending time building and testing.
$publishedExePath = [IO.Path]::GetFullPath((Join-Path $dist 'Aetheris.exe'))
$runningPublishedApp = Get-Process -Name @('Aetheris', 'DlrowOptimizer') -ErrorAction SilentlyContinue | Where-Object {
    try {
        -not [string]::IsNullOrWhiteSpace($_.Path) -and
        [IO.Path]::GetFullPath($_.Path).Equals($publishedExePath, [StringComparison]::OrdinalIgnoreCase)
    } catch { $false }
}
if ($runningPublishedApp) {
    throw "Aetheris ainda está aberto (PID $($runningPublishedApp.Id)). Feche o aplicativo e execute o build novamente; a distribuição existente foi preservada."
}

function Require-Command([string]$Name) {
    $cmd = Get-Command $Name -ErrorAction SilentlyContinue
    if (-not $cmd) {
        throw "Ferramenta '$Name' não encontrada. Instale Visual Studio 2022 Build Tools com Desktop development with C++, Windows 10/11 SDK e CMake 3.25+; depois abra o Developer PowerShell e execute novamente."
    }
    return $cmd.Source
}

$cmakeCommand = Get-Command 'cmake' -ErrorAction SilentlyContinue
$portableCmake = Join-Path $env:LOCALAPPDATA 'Programs\CMakePortable\cmake-4.4.4-windows-x86_64\bin\cmake.exe'
if ($cmakeCommand) {
    $cmake = $cmakeCommand.Source
} elseif (Test-Path $portableCmake) {
    $cmake = $portableCmake
    $env:PATH = "$(Split-Path -Parent $cmake);$env:PATH"
} else {
    throw "CMake 3.25+ não encontrado no PATH nem no caminho portátil '$portableCmake'. Instale o CMake e abra novamente o Developer PowerShell."
}
$dotnet = Require-Command 'dotnet'

# Read all output before taking the first line: 'Select-Object -First 1' stops the pipeline early,
# which in PowerShell 7 can leave $LASTEXITCODE unset and fails under strict mode in a fresh session.
$cmakeVersionText = @(& $cmake --version)[0]
if ($LASTEXITCODE -ne 0 -or $cmakeVersionText -notmatch '(\d+)\.(\d+)\.(\d+)') {
    throw "Não foi possível identificar a versão do CMake: $cmakeVersionText"
}
$cmakeVersion = [version]("$($Matches[1]).$($Matches[2]).$($Matches[3])")
if ($cmakeVersion -lt [version]'3.25.0') {
    throw "CMake 3.25+ é necessário; detectado $cmakeVersion."
}

Write-Host "Projeto: $root"
Write-Host "Configuração: $Configuration | Runtime: $Runtime | CMake: $cmakeVersion"

if ($CleanNativeBuild -and (Test-Path $nativeBuild)) {
    Remove-Item $nativeBuild -Recurse -Force
}

Write-Host '[1/7] Configurando o core nativo C++20 (x64)...'
& $cmake -S $nativeRoot -B $nativeBuild -A x64
if ($LASTEXITCODE -ne 0) { throw "CMake configure falhou: $LASTEXITCODE" }

Write-Host '[2/7] Compilando o core nativo...'
& $cmake --build $nativeBuild --config $Configuration --clean-first
if ($LASTEXITCODE -ne 0) { throw "Build C++ falhou: $LASTEXITCODE" }

$dllCandidates = @(Get-ChildItem $nativeBuild -Recurse -File -Filter 'dlrow-core.dll')
$dll = $dllCandidates | Where-Object { $_.DirectoryName -eq (Join-Path $nativeBuild 'bin') } | Select-Object -First 1
if (-not $dll) {
    $dll = $dllCandidates | Where-Object { $_.FullName -match [regex]::Escape($Configuration) } | Select-Object -First 1
}
if (-not $dll -and $dllCandidates.Count -gt 0) { $dll = $dllCandidates[0] }
if (-not $dll) { throw 'Build terminou sem dlrow-core.dll. Não continue para publicação.' }

New-Item -ItemType Directory -Path $nativeStage -Force | Out-Null
Copy-Item $dll.FullName (Join-Path $nativeStage 'dlrow-core.dll') -Force
$stagedDll = Join-Path $nativeStage 'dlrow-core.dll'
if ((Get-Item $stagedDll).Length -le 0) { throw 'A DLL staged está vazia.' }
Write-Host "Core compilado e copiado: $stagedDll"
Write-Host '[3/7] Validando ABI e consultas nativas somente de leitura...'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-native-core.ps1') -DllPath $stagedDll
if ($LASTEXITCODE -ne 0) { throw "Smoke test do core nativo falhou: $LASTEXITCODE" }

Write-Host '[4/7] Restaurando dependências para o runtime alvo...'
& $dotnet restore $project --runtime $Runtime
if ($LASTEXITCODE -ne 0) { throw "dotnet restore falhou: $LASTEXITCODE" }
# The test projects are built with --no-restore below, so a clean checkout (CI) needs them restored here too.
foreach ($testProject in @('tests\NativeCoreSmoke\NativeCoreSmoke.csproj', 'tests\TransactionIntegration\TransactionIntegration.csproj')) {
    & $dotnet restore (Join-Path $root $testProject) --runtime $Runtime
    if ($LASTEXITCODE -ne 0) { throw "dotnet restore falhou para ${testProject}: $LASTEXITCODE" }
}

Write-Host '[5/7] Compilando o aplicativo WPF...'
& $dotnet build $project -c $Configuration --no-restore
if ($LASTEXITCODE -ne 0) { throw "Build WPF falhou: $LASTEXITCODE" }

Write-Host '[6/7] Testando a ponte CSharp para C++ com chamadas reais somente de leitura...'
$managedTest = Join-Path $root 'tests\NativeCoreSmoke\NativeCoreSmoke.csproj'
& $dotnet build $managedTest -c $Configuration -r $Runtime --no-restore
$nativeSmokeDll = Join-Path $root "tests\NativeCoreSmoke\bin\$Configuration\net10.0-windows\NativeCoreSmoke.dll"
if (-not (Test-Path $nativeSmokeDll)) { $nativeSmokeDll = Join-Path $root "tests\NativeCoreSmoke\bin\$Configuration\net10.0-windows\$Runtime\NativeCoreSmoke.dll" }
& $dotnet exec $nativeSmokeDll
if ($LASTEXITCODE -ne 0) { throw "Smoke test da ponte CSharp para C++ falhou: $LASTEXITCODE" }

Write-Host '[6/7] Testando backup/rollback real em chaves isoladas do HKCU...'
$transactionTest = Join-Path $root 'tests\TransactionIntegration\TransactionIntegration.csproj'
& $dotnet build $transactionTest -c $Configuration -r $Runtime --no-restore
$txDll = Join-Path $root "tests\TransactionIntegration\bin\$Configuration\net10.0-windows\TransactionIntegration.dll"
if (-not (Test-Path $txDll)) { $txDll = Join-Path $root "tests\TransactionIntegration\bin\$Configuration\net10.0-windows\$Runtime\TransactionIntegration.dll" }
& $dotnet exec $txDll
if ($LASTEXITCODE -ne 0) { throw "Teste de transação/rollback falhou: $LASTEXITCODE" }

if ($SkipPublish) {
    Write-Host '[7/7] Publicação ignorada por parâmetro.'
    Write-Host 'Build híbrido e testes nativos/gerenciados aprovados; ainda faltam testes funcionais da aplicação.'
    exit 0
}

Write-Host '[7/7] Publicando em staging e validando antes de substituir dist...'
if (Test-Path $publishStage) { Remove-Item $publishStage -Recurse -Force }
New-Item -ItemType Directory -Path $publishStage -Force | Out-Null
& $dotnet publish $project -c $Configuration -r $Runtime --self-contained false --no-restore -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=false -p:IncludeNativeLibrariesForSelfExtract=false -o $publishStage
if ($LASTEXITCODE -ne 0) { throw "dotnet publish falhou: $LASTEXITCODE" }

# Debug symbols are useful for local diagnostics, but are not part of the customer package.
Get-ChildItem $publishStage -Filter '*.pdb' -File -ErrorAction SilentlyContinue | Remove-Item -Force

$publishedExe = Join-Path $publishStage 'Aetheris.exe'
$publishedDll = Join-Path $publishStage 'dlrow-core.dll'
if (-not (Test-Path $publishedExe)) { throw 'EXE não encontrado no staging; dist anterior foi preservado.' }
if (-not (Test-Path $publishedDll)) { throw 'dlrow-core.dll não está lado a lado no staging; dist anterior foi preservado.' }
if ((Get-Item $publishedExe).Length -le 0 -or (Get-Item $publishedDll).Length -le 0) {
    throw 'EXE ou DLL vazio no staging; dist anterior foi preservado.'
}
Write-Host 'Validando a DLL exata do pacote publicado antes de substituir dist...'
& powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot 'test-native-core.ps1') -DllPath $publishedDll
if ($LASTEXITCODE -ne 0) { throw "Smoke test da DLL publicada falhou: $LASTEXITCODE; dist anterior foi preservado." }

Write-Host 'Executando smoke test de interface no executável publicado em staging...'
$uiTest = Join-Path $root 'tests\UiAutomationSmoke\UiAutomationSmoke.csproj'
$visualAuditDir = Join-Path $root 'tests\VisualAudit'
New-Item -ItemType Directory -Path $visualAuditDir -Force | Out-Null
$visualAuditPath = Join-Path $visualAuditDir 'Aetheris-Home.png'
$gamesAuditPath = Join-Path $visualAuditDir 'Aetheris-Games.png'
$optimizationAuditPath = Join-Path $visualAuditDir 'Aetheris-Optimization.png'
$componentsAuditPath = Join-Path $visualAuditDir 'Aetheris-Components.png'
& $dotnet run --project $uiTest -c $Configuration -- $publishedExe $visualAuditPath $gamesAuditPath $optimizationAuditPath $componentsAuditPath
if ($LASTEXITCODE -ne 0) { throw "Smoke test de interface falhou: $LASTEXITCODE; dist anterior foi preservado." }

$backupDist = Join-Path $root ("dist-backup-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
if (Test-Path $dist) {
    # Copy instead of renaming the active distribution directory. Some Windows
    # security scanners/indexers can deny Move-Item on the directory even when
    # every file is unlocked; preserve the old release without risking dist loss.
    Copy-Item $dist $backupDist -Recurse
    Write-Host "Distribuição anterior copiada para backup: $backupDist"
}
$finalExe = Join-Path $dist 'Aetheris.exe'
$finalDll = Join-Path $dist 'dlrow-core.dll'
$stagedExe = Join-Path $publishStage 'Aetheris.exe'
$stagedDll = Join-Path $publishStage 'dlrow-core.dll'
try {
    # Replace the release contents, not just overwrite files, so the old branded
    # executable cannot remain beside Aetheris.exe in the public dist folder.
    if (Test-Path $dist) {
        Get-ChildItem $dist -Force | Remove-Item -Recurse -Force
    } else {
        New-Item -ItemType Directory -Path $dist -Force | Out-Null
    }
    Copy-Item (Join-Path $publishStage '*') $dist -Recurse -Force

    if (-not (Test-Path $finalExe) -or -not (Test-Path $finalDll)) {
        throw "Pacote incompleto em dist."
    }
    $stagedExeHash = (Get-FileHash $stagedExe -Algorithm SHA256).Hash
    $finalExeHash = (Get-FileHash $finalExe -Algorithm SHA256).Hash
    $stagedDllHash = (Get-FileHash $stagedDll -Algorithm SHA256).Hash
    $finalDllHash = (Get-FileHash $finalDll -Algorithm SHA256).Hash
    if ($stagedExeHash -ne $finalExeHash -or $stagedDllHash -ne $finalDllHash) {
        throw "A verificação SHA-256 do pacote em dist falhou."
    }
} catch {
    # Restore the previous release if publishing or integrity verification fails.
    if (Test-Path $dist) {
        Get-ChildItem $dist -Force | Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
    } else {
        New-Item -ItemType Directory -Path $dist -Force | Out-Null
    }
    if (Test-Path $backupDist) {
        Copy-Item (Join-Path $backupDist '*') $dist -Recurse -Force
    }
    throw "Falha ao instalar o pacote validado em dist; a versão anterior foi restaurada quando disponível. Detalhes: $($_.Exception.Message)"
}

Write-Host "EXE: $((Get-Item $finalExe).Length) bytes | SHA256 OK"
Write-Host "DLL: $((Get-Item $finalDll).Length) bytes | SHA256 OK"

# Staging is disposable after successful publication; retain only the three newest
# timestamped build backups. Named forensic/feature backups are intentionally untouched.
if (Test-Path $publishStage) { Remove-Item $publishStage -Recurse -Force }
$timestampedBackups = @(Get-ChildItem $root -Directory -Filter 'dist-backup-????????-??????' | Sort-Object LastWriteTime -Descending)
if ($timestampedBackups.Count -gt 3) {
    $timestampedBackups | Select-Object -Skip 3 | ForEach-Object {
        Write-Host "Removendo backup de build antigo: $($_.Name)"
        Remove-Item $_.FullName -Recurse -Force
    }
}
Write-Host 'Build híbrido, testes nativos/gerenciados/UI e cópia verificada do pacote concluídos.'
