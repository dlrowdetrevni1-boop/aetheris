<#
.SYNOPSIS
    Envia um prompt ao Gemini usando a API do Google AI Studio.
.DESCRIPTION
    Ferramenta de apoio ao desenvolvimento. A chave nunca fica no repositório:
    defina GEMINI_API_KEY no ambiente do usuário antes de executar o script.
#>

param(
    [Parameter(Position = 0)]
    [string]$Prompt = "",
    [string]$PromptFile = "",
    [string]$Model = "",
    [string]$ApiVersion = "v1beta"
)

$ErrorActionPreference = "Stop"

if ([string]::IsNullOrWhiteSpace($env:GEMINI_API_KEY)) {
    throw "A variável de ambiente GEMINI_API_KEY não está definida. Configure-a localmente e tente novamente."
}

if (-not [string]::IsNullOrWhiteSpace($PromptFile)) {
    if (-not (Test-Path -LiteralPath $PromptFile -PathType Leaf)) {
        throw "Arquivo de prompt não encontrado: $PromptFile"
    }

    $Prompt = Get-Content -LiteralPath $PromptFile -Raw
}

if ([string]::IsNullOrWhiteSpace($Prompt)) {
    $Prompt = [Console]::In.ReadToEnd()
}

if ([string]::IsNullOrWhiteSpace($Prompt)) {
    throw "Informe um prompt como argumento, com -PromptFile ou pela entrada padrão."
}

if ([string]::IsNullOrWhiteSpace($Model)) {
    $Model = if ([string]::IsNullOrWhiteSpace($env:GEMINI_MODEL)) { "gemini-flash-latest" } else { $env:GEMINI_MODEL }
}

$endpoint = "https://generativelanguage.googleapis.com/$ApiVersion/models/$Model`:generateContent?key=$([uri]::EscapeDataString($env:GEMINI_API_KEY))"
$body = @{
    contents = @(
        @{
            parts = @(
                @{
                    text = $Prompt
                }
            )
        }
    )
} | ConvertTo-Json -Depth 8

try {
    $response = Invoke-RestMethod -Method Post -Uri $endpoint -ContentType "application/json" -Body $body
}
catch {
    $details = $_.ErrorDetails.Message
    if ([string]::IsNullOrWhiteSpace($details)) {
        $details = $_.Exception.Message
    }

    throw "A chamada ao Gemini falhou: $details"
}

$text = @(
    $response.candidates |
        ForEach-Object { $_.content.parts } |
        ForEach-Object { $_.text }
) -join "`n"

if ([string]::IsNullOrWhiteSpace($text)) {
    $finishReason = $response.candidates[0].finishReason
    throw "O Gemini não retornou texto. Motivo informado: $finishReason"
}

Write-Output $text
