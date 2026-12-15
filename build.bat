@echo off
setlocal

title Aetheris - Build Hibrido (.NET 10 WPF + C++20)
color 0b

set "ROOT=%~dp0"
set "CHOICE=%~1"
if not defined CHOICE set "CHOICE=1"

if /I "%CHOICE%"=="1" goto BUILD_RELEASE
if /I "%CHOICE%"=="2" goto BUILD_SETUP
if /I "%CHOICE%"=="3" goto CLEAN_ALL

echo [AVISO] Opcao invalida: %CHOICE%. Usando o build Release.
goto BUILD_RELEASE

:BUILD_RELEASE
echo ===============================================================
echo AETHERIS - BUILD HIBRIDO RELEASE x64
echo ===============================================================
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%ROOT%scripts\build-all.ps1" -Configuration Release -Runtime win-x64
if errorlevel 1 goto BUILD_ERROR
echo.
echo [SUCESSO] Pacote validado em:
echo %ROOT%dist\Aetheris.exe
echo %ROOT%dist\dlrow-core.dll
if "%~1"=="" pause
exit /b 0

:BUILD_SETUP
echo [*] Executando build hibrido e testes antes do instalador...
call "%~f0" 1
if errorlevel 1 exit /b 1
set "INNO_PATH=%ProgramFiles(x86)%\Inno Setup 6\ISCC.exe"
if not exist "%INNO_PATH%" set "INNO_PATH=%ProgramFiles%\Inno Setup 6\ISCC.exe"
if not exist "%INNO_PATH%" goto INNO_MISSING
if not exist "%ROOT%installer\Aetheris.iss" goto ISS_MISSING
"%INNO_PATH%" "%ROOT%installer\Aetheris.iss"
if errorlevel 1 goto SETUP_ERROR
echo [SUCESSO] Instalador Aetheris compilado.
exit /b 0

:CLEAN_ALL
echo [*] Limpando artefatos temporarios sem apagar a ultima distribuicao valida...
if exist "%ROOT%_publish_staging" rmdir /s /q "%ROOT%_publish_staging"
if exist "%ROOT%app\bin" dotnet clean "%ROOT%app\Aetheris.csproj" -c Release
if errorlevel 1 goto CLEAN_ERROR
if exist "%ROOT%native-core\build" (
  cmake --build "%ROOT%native-core\build" --config Release --target clean
  if errorlevel 1 goto CLEAN_ERROR
)
echo [SUCESSO] Artefatos de build limpos. A distribuicao valida em dist foi preservada.
exit /b 0
:CLEAN_ERROR
echo [ERRO] A limpeza nao foi concluida. A distribuicao em dist nao foi apagada.
exit /b 1

:BUILD_ERROR
echo [ERRO] O pipeline hibrido falhou. A distribuicao anterior foi preservada quando possivel.
exit /b 1
:INNO_MISSING
echo [AVISO] Inno Setup 6 nao encontrado. O pacote standalone ja esta em %ROOT%dist.
exit /b 0
:ISS_MISSING
echo [ERRO] installer\Aetheris.iss nao encontrado.
exit /b 1
:SETUP_ERROR
echo [ERRO] Falha ao compilar o instalador.
exit /b 1
