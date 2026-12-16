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

# Espera um botão voltar a ficar disponível: é o sinal de que a ação que o desligou terminou.
function Wait-Enabled([string]$Step, [int]$TimeoutSeconds) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        Start-Sleep -Milliseconds 400
        $element = Find-Step $Step
        if ($element -and $element.Current.IsEnabled) { return }
    } while ((Get-Date) -lt $deadline)
    throw "O elemento não voltou a ficar disponível em $TimeoutSeconds s: $Step"
}

# Leva uma área de rolagem até o fim, para a captura mostrar o que fica abaixo da primeira dobra.
# Confere a posição depois de pedir e pede de novo se a tela ainda não tinha a altura final.
function Scroll-ToEnd([string]$AutomationId) {
    $scroll = Find-Element ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) $AutomationId
    if (-not $scroll) { throw "Área de rolagem não encontrada: $AutomationId" }
    $pattern = $scroll.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    if (-not $pattern.Current.VerticallyScrollable) {
        Write-Host "Rolagem ${AutomationId}: o conteúdo cabe inteiro na tela."
        return
    }
    foreach ($attempt in 1..4) {
        $before = $pattern.Current.VerticalScrollPercent
        $pattern.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
        Start-Sleep -Milliseconds 500
        $after = $pattern.Current.VerticalScrollPercent
        Write-Host ("Rolagem {0}, tentativa {1}: de {2:0.#}% para {3:0.#}% (parte visível: {4:0.#}%)." -f $AutomationId, $attempt, $before, $after, $pattern.Current.VerticalViewSize)
        if ($after -ge 99) { return }
    }
    Write-Host "Aviso: a rolagem de $AutomationId não chegou ao fim."
}

# Registra onde uma área de rolagem está, para dizer em que momento a tela se mexeu sozinha.
function Write-ScrollPosition([string]$AutomationId, [string]$Moment) {
    $scroll = Find-Element ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) $AutomationId
    if (-not $scroll) { return }
    $pattern = $scroll.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    Write-Host ("Rolagem {0} {1}: {2:0.#}%." -f $AutomationId, $Moment, $pattern.Current.VerticalScrollPercent)
}

# Acompanha um texto da tela e registra cada mudança com o tempo decorrido. Volta quando o texto
# satisfaz a condição ou quando o prazo acaba, sem falhar: o registro é que conta o que houve.
function Watch-Text([string]$AutomationId, [scriptblock]$Until, [int]$TimeoutSeconds) {
    $started = Get-Date
    $deadline = $started.AddSeconds($TimeoutSeconds)
    $last = $null
    do {
        $element = Find-Element ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) $AutomationId
        $text = if ($element) { $element.Current.Name } else { '' }
        if ($text -ne $last) {
            Write-Host ("Texto {0} aos {1:0.0} s: {2}" -f $AutomationId, ((Get-Date) - $started).TotalSeconds, $text)
            $last = $text
        }
        if (& $Until $text) { return }
        Start-Sleep -Milliseconds 250
    } while ((Get-Date) -lt $deadline)
    Write-Host "Aviso: o texto de $AutomationId não chegou ao estado esperado em $TimeoutSeconds s."
}

# Uma janela de diálogo do Aetheris: fica no nível da área de trabalho, não dentro da janela principal.
function Find-Dialog([string]$Title, [int]$TimeoutSeconds) {
    $byProcess = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
    $byName = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Title)
    $condition = New-Object System.Windows.Automation.AndCondition($byProcess, $byName)
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $dialog = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
        if (-not $dialog) { $dialog = $window.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition) }
        if ($dialog) { return $dialog }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    return $null
}

# Os processos do serviço de reparo do Windows: com eles ocupados, o SFC espera sem informar andamento.
function Write-ServicingProcesses([string]$Moment) {
    $found = Get-Process -Name TiWorker, TrustedInstaller, DismHost -ErrorAction SilentlyContinue |
        ForEach-Object { '{0} ({1}, {2:0.0} s de processador)' -f $_.ProcessName, $_.Id, $_.CPU }
    $list = if ($found) { $found -join '; ' } else { 'nenhum processo' }
    Write-Host "Serviço de reparo ${Moment}: $list"
}

# As últimas linhas do registro do Aetheris que citam um termo.
function Write-AppLog([string]$Term, [int]$Last) {
    $log = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'Aetheris\logs') -Filter 'app-*.jsonl' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime | Select-Object -Last 1
    if (-not $log) { Write-Host 'Aviso: o registro do Aetheris não foi encontrado.'; return }
    Get-Content $log.FullName -Encoding UTF8 | Where-Object { $_ -like "*$Term*" } | Select-Object -Last $Last |
        ForEach-Object { Write-Host "  | $_" }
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
    Write-ScrollPosition 'NetworkScroll' 'ao abrir a tela'
    Open-Step '#NetworkPingButton' 500
    Write-ScrollPosition 'NetworkScroll' 'com o teste em andamento'
    Wait-Enabled '#NetworkPingButton' 30
    Write-ScrollPosition 'NetworkScroll' 'depois do teste'
    Scroll-ToEnd 'NetworkScroll'
    Save-Capture '07a-rede-teste'

    # Reparo: uma verificação longa mostra o andamento e aceita cancelar; uma correção curta escreve
    # o resultado na própria linha. Enquanto uma tarefa roda, os botões das outras ficam desligados.
    # O SFC demora a escrever a primeira porcentagem; a captura espera por ela, até 60 s.
    Open-Step 'Reparo' 2500
    Write-ServicingProcesses 'antes do SFC'
    Open-Step '#RepairSfcButton' 300
    Watch-Text 'RepairSfcStatusText' { param($text) $text -match '\d\s*%' } 120
    Write-ServicingProcesses 'com o SFC em andamento'
    Save-Capture '08a-reparo-andamento'
    $sfc = Find-Step '#RepairSfcButton'
    if ($sfc -and $sfc.Current.Name -like 'Cancelar*') { Invoke-Element $sfc }
    Wait-Enabled '#RepairSpoolerButton' 60
    Write-AppLog 'SFC encerrado' 1
    Save-Capture '08b-reparo-cancelado'
    Open-Step '#RepairSpoolerButton' 500
    Wait-Enabled '#RepairSfcButton' 150
    Scroll-ToEnd 'RepairScroll'
    Save-Capture '08c-reparo-fim'

    # Diagnóstico: o relatório é gravado na pasta de dados do Aetheris e o caminho aparece na linha.
    Open-Step 'Diagnóstico' 2500
    Open-Step '#DiagExportButton' 500
    Wait-Enabled '#DiagExportButton' 60
    Save-Capture '09a-diagnostico-relatorio'
    $report = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'DlrowOptimizer\reports') -Filter 'diagnostic-*.txt' -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime | Select-Object -Last 1
    if ($report) {
        Write-Host "Relatório exportado: $($report.FullName)"
        Get-Content $report.FullName -Encoding UTF8 | Select-Object -First 90 | ForEach-Object { Write-Host "  | $_" }
    }
    else { Write-Host 'Aviso: nenhum relatório de diagnóstico foi encontrado na pasta de dados.' }

    # Engenharia Pro: o interruptor liga e desliga o acompanhamento de jogos, e a lista de MSI
    # vem do WMI, então demora um pouco mais que a tela para aparecer.
    Open-Step 'Engenharia Pro' 3500
    $watcher = Find-Step '#ProWatcherToggle'
    if (-not $watcher) { throw 'Interruptor do acompanhamento de jogos não encontrado.' }
    $watcher.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Watch-Text 'ProWatcherState' { param($text) $text -eq 'Ativado' } 15
    Watch-Text 'ProWatcherGameText' { param($text) $text -ne 'Acompanhamento desligado' } 15
    Save-Capture '04a-engenharia-pro-acompanhando'
    $watcher.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Watch-Text 'ProWatcherState' { param($text) $text -eq 'Desativado' } 15
    Scroll-ToEnd 'ProEngineeringScroll'
    Save-Capture '04b-engenharia-pro-fim'

    # Pós-formatação: o fim da lista e a janela que confirma as etapas, fechada sem aplicar nada.
    Open-Step 'Pós-formatação' 2000
    Scroll-ToEnd 'PostInstallScroll'
    Save-Capture '10a-pos-formatacao-fim'
    Open-Step '#PostInstallApplyButton' 1500
    $dialog = Find-Dialog 'Pós-formatação' 10
    if (-not $dialog) { throw 'A janela de confirmação da pós-formatação não abriu.' }
    Save-Capture '10b-pos-formatacao-confirmar'
    $cancel = $dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
        (New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CancelButton')))
    if (-not $cancel) { throw 'O botão Cancelar da confirmação não foi encontrado.' }
    Invoke-Element $cancel
    Wait-Enabled '#PostInstallApplyButton' 15

    # Perfil e ajustes: o interruptor de abrir com o Windows cria uma tarefa agendada. O registro
    # mostra o que o Agendador guardou, e a tarefa é removida em seguida pelo mesmo interruptor.
    Open-Step 'Perfil e ajustes' 2500
    Watch-Text 'SettingsLogonState' { param($text) $text -in 'Ativado', 'Desativado' } 40
    $logon = Find-Step '#SettingsLogonToggle'
    if (-not $logon) { throw 'Interruptor de abrir com o Windows não encontrado.' }
    $logon.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Watch-Text 'SettingsLogonState' { param($text) $text -eq 'Ativado' } 60
    cmd /c 'schtasks /Query /TN "Aetheris - Abrir ao entrar" /V /FO LIST 2>&1' | ForEach-Object { Write-Host "  | $_" }
    if ($LASTEXITCODE -ne 0) { throw 'O interruptor ficou em Ativado, mas o Agendador de Tarefas não tem a tarefa.' }
    Save-Capture '11a-ajustes-abrir-com-windows'
    $logon.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
    Watch-Text 'SettingsLogonState' { param($text) $text -eq 'Desativado' } 60
    cmd /c 'schtasks /Query /TN "Aetheris - Abrir ao entrar" 2>&1' | Out-Null
    if ($LASTEXITCODE -eq 0) { throw 'O interruptor voltou para Desativado, mas a tarefa continua no Agendador de Tarefas.' }
    Write-Host 'Tarefa agendada removida pelo interruptor.'
    # A consulta acima falha de propósito. Sem zerar o código, o passo do CI terminaria com ele.
    $global:LASTEXITCODE = 0
    Scroll-ToEnd 'SettingsScroll'
    Save-Capture '11b-ajustes-fim'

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
