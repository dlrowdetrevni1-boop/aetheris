[CmdletBinding()]
param(
    [string]$DllPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'app\native\dlrow-core.dll')
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if (-not (Test-Path -LiteralPath $DllPath -PathType Leaf)) {
    throw "DLL não encontrada: $DllPath. Compile com scripts\build-all.ps1 primeiro."
}

$resolved = (Resolve-Path -LiteralPath $DllPath).Path
if ([Environment]::Is64BitOperatingSystem -and -not [Environment]::Is64BitProcess) {
    throw 'Execute este teste num PowerShell de 64 bits para validar a DLL x64.'
}

$source = @'
using System;
using System.Runtime.InteropServices;

public static class DlrowNativeSmoke {
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetDllDirectory(string path);

    [StructLayout(LayoutKind.Sequential)]
    public struct Result {
        public int Code;
        public uint Win32Error;
        public int NtStatus;
    }

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern uint DlrowCore_GetAbiVersion();

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl)]
    public static extern Result DlrowCore_QueryTimerResolution(out uint min, out uint max, out uint current);

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    public static extern Result DlrowCore_GetActivePowerScheme([Out] char[] buffer, uint count);

    [DllImport("dlrow-core.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    public static extern Result DlrowCore_QueryService(string name, out uint startType, out uint state);
}
'@

Add-Type -TypeDefinition $source
$dllDir = Split-Path -Parent $resolved
$oldPath = [Environment]::GetEnvironmentVariable('PATH', 'Process')
try {
    [Environment]::SetEnvironmentVariable('PATH', "$dllDir;$oldPath", 'Process')
    if (-not [DlrowNativeSmoke]::SetDllDirectory($dllDir)) {
        throw "SetDllDirectory falhou: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())"
    }
    $abi = [DlrowNativeSmoke]::DlrowCore_GetAbiVersion()
    if ($abi -ne 0x00010000) {
        throw ('ABI incompatível: esperado 0x00010000, recebido 0x{0:X8}' -f $abi)
    }
    Write-Host ('PASS ABI version: 0x{0:X8}' -f $abi)

    [uint32]$min = 0; [uint32]$max = 0; [uint32]$current = 0
    $timer = [DlrowNativeSmoke]::DlrowCore_QueryTimerResolution([ref]$min, [ref]$max, [ref]$current)
    if ($timer.Code -ne 0) {
        throw "QueryTimerResolution falhou: code=$($timer.Code), Win32=$($timer.Win32Error), NTSTATUS=$($timer.NtStatus)"
    }
    # O Windows informa a resolucao medida, que em hardware real fica um pouco
    # fora dos limites nominais (ex.: 4988 com minimo 5000). Tolerancia de 1%.
    if ($min -eq 0 -or $max -eq 0 -or $current -eq 0 -or $min -gt $max -or $current -lt ($min * 0.99) -or $current -gt ($max * 1.01)) {
        throw "Consulta de timer retornou valores inválidos/inconsistentes: min=$min max=$max current=$current"
    }
    Write-Host "PASS Timer query: min=$min max=$max current=$current (unidades de 100 ns)"

    $guid = New-Object char[] 64
    $power = [DlrowNativeSmoke]::DlrowCore_GetActivePowerScheme($guid, [uint32]$guid.Length)
    if ($power.Code -ne 0) {
        throw "GetActivePowerScheme falhou: code=$($power.Code), Win32=$($power.Win32Error)"
    }
    $guidText = -join $guid
    if ($guidText -notmatch '\{[0-9A-Fa-f-]{36}\}') {
        throw "GUID do plano de energia não parece válido: $guidText"
    }
    Write-Host "PASS Active power scheme query: $($Matches[0])"

    [uint32]$startType = 0; [uint32]$state = 0
    $service = [DlrowNativeSmoke]::DlrowCore_QueryService('EventLog', [ref]$startType, [ref]$state)
    if ($service.Code -ne 0) {
        throw "QueryService(EventLog) falhou: code=$($service.Code), Win32=$($service.Win32Error)"
    }
    Write-Host "PASS Service query (read-only): EventLog startType=$startType state=$state"
    Write-Host 'Todos os testes nativos de leitura passaram. Nenhum serviço, timer ou plano de energia foi alterado.'
}
finally {
    [void][DlrowNativeSmoke]::SetDllDirectory($null)
    [Environment]::SetEnvironmentVariable('PATH', $oldPath, 'Process')
}
