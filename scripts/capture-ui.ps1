<#
.SYNOPSIS
    Abre o Aetheris, percorre as páginas, as subpáginas e as abas, e salva uma captura de cada uma.

.DESCRIPTION
    Serve a dois propósitos: prova que o app inicia e que cada tela abre sem derrubar o processo,
    e deixa imagens reais da interface para revisão visual. Usa UI Automation, então precisa de uma
    sessão de desktop interativa (o runner windows-latest do GitHub Actions tem uma).
#>
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [switch]$EmitBase64
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type -Namespace Native -Name Win -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr hWnd);
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
'@
[Native.Win]::SetProcessDPIAware() | Out-Null

try { powershell -NoProfile -Command "Set-DisplayResolution -Width 1920 -Height 1080 -Force" | Out-Null }
catch { Write-Host "Resolução da tela não alterada: $($_.Exception.Message)" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$process = Start-Process -FilePath $Exe -PassThru

$deadline = (Get-Date).AddSeconds(90)
while ($process.MainWindowHandle -eq [IntPtr]::Zero) {
    if ($process.HasExited) { throw "O Aetheris encerrou durante a inicialização (código $($process.ExitCode))." }
    if ((Get-Date) -gt $deadline) { throw 'A janela principal não apareceu em 90 segundos.' }
    Start-Sleep -Milliseconds 500
    $process.Refresh()
}

$window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
[Native.Win]::SetForegroundWindow($process.MainWindowHandle) | Out-Null

function Find-Element([System.Windows.Automation.AutomationProperty]$Property, [string]$Value) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($Property, $Value)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Invoke-Element($Element) {
    $Element.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

# Um passo é o nome exato de um botão ou, com '#' na frente, o AutomationId de um elemento.
# Procurar só por botões evita cair no título da página, que costuma ter o mesmo texto do item de navegação.
function Find-Step([string]$Step) {
    if ($Step.StartsWith('#')) {
        return Find-Element ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) $Step.Substring(1)
    }
    $byName = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Step)
    $isButton = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $condition = New-Object System.Windows.Automation.AndCondition($byName, $isButton)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
}

function Open-Step([string]$Step, [int]$WaitMs) {
    $element = Find-Step $Step
    if (-not $element) { throw "Elemento não encontrado: $Step" }
    Invoke-Element $element
    Start-Sleep -Milliseconds $WaitMs
}

# Leva uma área de rolagem até o fim, para a captura mostrar o que fica abaixo da primeira dobra.
function Scroll-ToEnd([string]$AutomationId) {
    $scroll = Find-Element ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) $AutomationId
    if (-not $scroll) { throw "Área de rolagem não encontrada: $AutomationId" }
    $pattern = $scroll.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    $pattern.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
    Start-Sleep -Milliseconds 500
}

function Save-Capture([string]$Name) {
    if ($process.HasExited) { throw "O Aetheris encerrou antes da captura '$Name' (código $($process.ExitCode))." }
    $bounds = $window.Current.BoundingRectangle
    $bitmap = New-Object System.Drawing.Bitmap ([int]$bounds.Width), ([int]$bounds.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen([int]$bounds.X, [int]$bounds.Y, 0, 0, $bitmap.Size)
        $path = Join-Path $OutDir "$Name.png"
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
        Write-Host "Captura salva: $path"
        if ($EmitBase64) {
            $jpeg = Join-Path $OutDir "$Name.jpg"
            $codec = [System.Drawing.Imaging.ImageCodecInfo]::GetImageEncoders() | Where-Object MimeType -eq 'image/jpeg'
            $quality = New-Object System.Drawing.Imaging.EncoderParameters 1
            $quality.Param[0] = New-Object System.Drawing.Imaging.EncoderParameter ([System.Drawing.Imaging.Encoder]::Quality), 82L
            $bitmap.Save($jpeg, $codec, $quality)
            Write-Host "@@CAPTURE-BEGIN $Name"
            Write-Host ([Convert]::ToBase64String([IO.File]::ReadAllBytes($jpeg)))
            Write-Host "@@CAPTURE-END $Name"
            Remove-Item $jpeg
        }
    }
    finally { $graphics.Dispose(); $bitmap.Dispose() }
}

try {
    Start-Sleep -Seconds 3
    $accept = Find-Element ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) 'RiskAcceptButton'
    if ($accept -and -not $accept.Current.IsOffscreen) {
        Save-Capture '00-aviso'
        Invoke-Element $accept
        Start-Sleep -Seconds 2
    }

    # Tempo para as primeiras leituras de hardware chegarem à tela inicial.
    Start-Sleep -Seconds 6
    $pages = [ordered]@{
        '01-inicio'         = 'Início'
        '02-componentes'    = 'Componentes'
        '03-jogos'          = 'Jogos'
        '04-engenharia-pro' = 'Engenharia Pro'
        '05-otimizacoes'    = 'Otimizações'
        '06-debloat'        = 'Debloat'
        '07-rede'           = 'Rede'
        '08-reparo'         = 'Reparo'
        '09-diagnostico'    = 'Diagnóstico'
        '10-pos-formatacao' = 'Pós-formatação'
        '11-ajustes'        = 'Perfil e ajustes'
    }
    foreach ($entry in $pages.GetEnumerator()) {
        Open-Step $entry.Value 2500
        Save-Capture $entry.Key
    }

    # Subpáginas e abas: cada caminho parte de um item da barra lateral.
    $views = [ordered]@{
        '02a-processador'               = @('Componentes', 'Processador')
        '02b-placa-de-video'            = @('Componentes', 'Placa de vídeo')
        '02c-memoria'                   = @('Componentes', 'Memória')
        '02d-armazenamento'             = @('Componentes', 'Armazenamento')
        '02e-entrada'                   = @('Componentes', 'Entrada')
        '05a-otimizacoes-perfil'        = @('Otimizações', 'Avançado')
        '05b-otimizacoes-personalizacao' = @('Otimizações', 'Personalização')
        '05c-otimizacoes-energia'       = @('Otimizações', 'Energia')
        '05d-otimizacoes-privacidade'   = @('Otimizações', 'Privacidade')
        '05e-otimizacoes-kernel'        = @('Otimizações', 'Kernel')
        '05f-otimizacoes-limpeza'       = @('Otimizações', 'Limpeza')
        '06a-debloat-inicializacao'     = @('Debloat', '#DebloatStartupTabButton')
        '06b-debloat-servicos'          = @('Debloat', '#DebloatServicesTabButton')
        '06c-debloat-padroes'           = @('Debloat', '#DebloatDefaultsTabButton')
    }
    foreach ($view in $views.GetEnumerator()) {
        foreach ($step in $view.Value) { Open-Step $step 1800 }
        Save-Capture $view.Key
    }

    # Filtro de uma lista longa: o texto digitado precisa aparecer no campo e reduzir a lista.
    # A tela guarda a aba em que ficou, então a de aplicativos é reaberta antes de procurar o campo.
    Open-Step 'Debloat' 1200
    Open-Step '#DebloatAppsTabButton' 1200
    $filter = Find-Element ([System.Windows.Automation.AutomationElement]::NameProperty) 'Filtrar aplicativos'
    if (-not $filter) { throw 'Filtro de aplicativos não encontrado.' }
    $filter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('micro')
    Start-Sleep -Milliseconds 900
    Save-Capture '06d-debloat-filtro'
    $filter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')

    # Rede: o teste de conexão escreve o resultado na própria linha (quatro envios de até 2 s cada);
    # o fim da tela traz as ferramentas do Windows.
    Open-Step 'Rede' 2500
    Open-Step '#NetworkPingButton' 9500
    Scroll-ToEnd 'NetworkScroll'
    Save-Capture '07a-rede-teste'

    # Barra lateral expandida: o ponteiro sobre o trilho abre os rótulos.
    Open-Step 'Início' 600
    $bounds = $window.Current.BoundingRectangle
    [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point ([int]($bounds.X + 44)), ([int]($bounds.Y + 240))
    Start-Sleep -Milliseconds 1500
    Save-Capture '12-barra-lateral-aberta'

    # Busca do topo: o texto digitado abre a lista; Enter leva ao primeiro resultado.
    [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point ([int]($bounds.X + 700)), ([int]($bounds.Y + 420))
    Start-Sleep -Milliseconds 700
    $search = Find-Element ([System.Windows.Automation.AutomationElement]::NameProperty) 'Pesquisar no painel'
    if (-not $search) { throw 'Campo de busca não encontrado.' }
    $search.SetFocus()
    $search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('memoria')
    Start-Sleep -Milliseconds 1200
    Save-Capture '13-busca'
    try {
        [System.Windows.Forms.SendKeys]::SendWait('{DOWN}{ENTER}')
        Start-Sleep -Milliseconds 500
        Save-Capture '13a-busca-destino'
    }
    catch { Write-Host "Aviso: não foi possível enviar teclas para a busca: $($_.Exception.Message)" }
}
finally {
    if (-not $process.HasExited) { $process.Kill() }
}
