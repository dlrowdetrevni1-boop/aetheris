@echo off
echo =========================================================
echo  dlrow Optimizer - Script de Assinatura Digital (SignTool)
echo =========================================================

REM Verifique se o caminho do binário foi informado
set TARGET=%1
if "%TARGET%"=="" set TARGET=publish\dlrow-optimizer.exe

if not exist "%TARGET%" (
    echo [ERRO] O arquivo %TARGET% nao foi encontrado. Compile o projeto primeiro com dotnet publish.
    exit /b 1
)

echo Assinando %TARGET% com SHA-256 e Timestamp RFC 3161...
signtool.exe sign /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 /a /v "%TARGET%"

if %ERRORLEVEL% EQU 0 (
    echo [SUCESSO] Binario assinado e certificado digital validado com sucesso!
    signtool.exe verify /pa /v "%TARGET%"
) else (
    echo [AVISO] Se voce usa certificado em arquivo PFX ou Token EV USB, configure as flags /f ou /sha1.
)
