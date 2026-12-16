<#
.SYNOPSIS
    Abre o Aetheris, percorre as páginas, as subpáginas e as abas, e salva uma captura de cada uma.

.DESCRIPTION
    Serve a dois propósitos: prova que o app inicia e que cada tela abre sem derrubar o processo,
    e deixa imagens reais da interface para revisão visual. Usa UI Automation, então precisa de uma
    sessão de desktop interativa (o runner windows-latest do GitHub Actions tem uma).

    O roteiro aciona o Aetheris de verdade: pede um ponto de restauração ao Windows, inicia e
    cancela o SFC, reinicia o spooler, religa serviços, cria e remove a tarefa de abrir com o
    Windows (pela automação e depois pela barra de espaço) e troca o plano de energia ativo, que
    volta em seguida. Sem -ApplyOptimizations não aplica nenhum ajuste de Otimizações: as
    perguntas de confirmação são canceladas.

    Também mede, sem aprovar nem reprovar nada: quanto processador o Aetheris gasta parado (logo
    depois de abrir, depois de percorrer as telas e com a janela minimizada) e quanto a lista da
    busca leva para aparecer na tela.

.PARAMETER StageGames
    Monta jogos de mentira antes de abrir o Aetheris, para a tela Jogos ter o que mostrar numa
    máquina sem jogos: uma biblioteca da Steam numa pasta temporária com o Counter-Strike 2, o
    endereço steam:// apontando para um programa que só espera, e o arquivo de configuração do
    Fortnite. Mexe no Registro do usuário e em %LOCALAPPDATA%, e desfaz tudo no fim. O script
    se recusa a montar isso num PC que já tem a Steam ou o Fortnite.

.PARAMETER ApplyOptimizations
    Aplica de verdade dois ajustes da aba Essenciais de Otimizações, a aceleração do mouse e as
    notificações de aplicativos, pelo botão de aplicar em lote, e desfaz cada um em seguida no
    próprio interruptor. Os dois moram no Registro do usuário, e a aceleração do mouse também é
    conferida na sessão aberta do Windows; desfazer grava o padrão do Windows, não o valor que
    havia antes. Onde o Windows recusou o ponto de restauração da tela inicial,
    confirma também o lote do perfil Otimizado para ver a pergunta sobre aplicar sem ponto, e a
    cancela; se o Windows aceitar o ponto nesse segundo pedido, o perfil inteiro é aplicado.
    Também troca o atraso dos menus, no Registro e pelo seletor de Personalização, e devolve o
    valor que havia. Por fim age enquanto a tela ainda lê o Windows: marca um perfil e aciona o
    interruptor da aceleração do mouse nesse intervalo, e muda por fora, no Registro, a política
    das notificações, para ver a leitura chegar. Os dois voltam ao que eram. Feito para a máquina
    descartável do CI.
#>
param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [Parameter(Mandatory = $true)][string]$OutDir,
    [switch]$EmitBase64,
    [switch]$StageGames,
    [switch]$ApplyOptimizations
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing, System.Windows.Forms
Add-Type -Namespace Native -Name Win -MemberDefinition @'
[DllImport("user32.dll")] public static extern bool SetForegroundWindow(System.IntPtr hWnd);
[DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
[DllImport("user32.dll")] public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, System.UIntPtr dwExtraInfo);
[DllImport("user32.dll")] public static extern System.IntPtr GetForegroundWindow();
[DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(System.IntPtr hWnd, out uint processId);
[DllImport("user32.dll")] static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
[DllImport("user32.dll")] static extern bool BringWindowToTop(System.IntPtr hWnd);
[DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(System.IntPtr hWnd, System.Text.StringBuilder text, int count);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(System.IntPtr hWnd, System.Text.StringBuilder text, int count);
[DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint action, uint param, int[] value, uint flags);

// Limite 1, limite 2 e aceleração do mouse que a sessão aberta usa agora (SPI_GETMOUSE).
public static string ReadMouse()
{
    int[] values = new int[3];
    return SystemParametersInfo(3, 0, values, 0) ? string.Join(",", values) : "sem resposta";
}

// Devolve os três valores à sessão aberta (SPI_SETMOUSE), sem gravar no perfil.
public static bool WriteMouse(int threshold1, int threshold2, int speed)
{
    return SystemParametersInfo(4, 0, new int[] { threshold1, threshold2, speed }, 2);
}

// Põe a janela na frente. Quando o Windows recusa o pedido simples, ele é refeito com a entrada
// desta thread ligada à da janela que está na frente, que é quem pode ceder o lugar.
public static bool BringToFront(System.IntPtr window)
{
    if (GetForegroundWindow() == window) return true;
    SetForegroundWindow(window);
    System.IntPtr front = GetForegroundWindow();
    if (front == window) return true;
    uint processId;
    uint self = GetCurrentThreadId();
    uint other = front == System.IntPtr.Zero ? 0 : GetWindowThreadProcessId(front, out processId);
    bool attached = other != 0 && other != self && AttachThreadInput(self, other, true);
    try
    {
        BringWindowToTop(window);
        SetForegroundWindow(window);
    }
    finally
    {
        if (attached) AttachThreadInput(self, other, false);
    }
    return GetForegroundWindow() == window;
}

public static string Describe(System.IntPtr window)
{
    if (window == System.IntPtr.Zero) return "nenhuma janela";
    var title = new System.Text.StringBuilder(256);
    var kind = new System.Text.StringBuilder(256);
    GetWindowText(window, title, title.Capacity);
    GetClassName(window, kind, kind.Capacity);
    uint processId;
    GetWindowThreadProcessId(window, out processId);
    return "a janela '" + title + "' (classe " + kind + ", processo " + processId + ")";
}
'@
[Native.Win]::SetProcessDPIAware() | Out-Null

try { powershell -NoProfile -Command "Set-DisplayResolution -Width 1920 -Height 1080 -Force" | Out-Null }
catch { Write-Host "Resolução da tela não alterada: $($_.Exception.Message)" }

New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# Os jogos de mentira da tela Jogos. $games fica nulo quando nada foi montado. $staged anota cada
# peça antes de ela ser criada, para a limpeza desfazer o que houver, pare onde parar a montagem.
$games = $null
$staged = @{}
$process = $null

function Stop-StandIn {
    Get-Process -Name cs2 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

# Desfaz só o que a montagem anotou em $staged: o programa que faz o papel do jogo, as chaves do
# Registro e as pastas.
function Remove-StagedGames {
    if ($staged.Count -eq 0) { return }
    Stop-StandIn
    foreach ($key in $staged.SteamKey, $staged.ProtocolKey) { if ($key) { Remove-Item $key -Recurse -Force -ErrorAction SilentlyContinue } }
    if ($staged.ValveKey) { Remove-Item $staged.ValveKey -Force -ErrorAction SilentlyContinue }
    foreach ($folder in $staged.FortniteFolder, $staged.Root) { if ($folder) { Remove-Item $folder -Recurse -Force -ErrorAction SilentlyContinue } }
}

$launched = $false
try {
    if ($StageGames) {
        $steamKey = 'HKCU:\Software\Valve\Steam'
        $protocolKey = 'HKCU:\Software\Classes\steam'
        $fortniteFolder = Join-Path $env:LOCALAPPDATA 'FortniteGame'
        $real = @($steamKey, 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam', 'HKLM:\SOFTWARE\Valve\Steam', 'Registry::HKEY_CLASSES_ROOT\steam',
            (Join-Path ${env:ProgramFiles(x86)} 'Steam'), $fortniteFolder) | Where-Object { Test-Path $_ }
        if ($real) { throw "-StageGames não monta jogos de mentira por cima dos de verdade. Já existe neste PC: $($real -join ', ')" }
        if (Get-Process -Name cs2 -ErrorAction SilentlyContinue) { throw '-StageGames precisa do Counter-Strike 2 fechado.' }

        $temp = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
        $root = Join-Path $temp ('aetheris-jogos-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
        $steam = Join-Path $root 'Steam'
        $gameFolder = Join-Path $steam 'steamapps\common\Counter-Strike Global Offensive'
        $standIn = Join-Path $gameFolder 'game\bin\win64\cs2.exe'
        $video = Join-Path $steam 'userdata\10203040\730\local\cfg\cs2_video.txt'
        $fortnite = Join-Path $fortniteFolder 'Saved\Config\WindowsClient\GameUserSettings.ini'
        $staged.Root = $root
        $staged.FortniteFolder = $fortniteFolder
        New-Item -ItemType Directory -Force -Path (Split-Path $standIn), (Split-Path $video), (Split-Path $fortnite) | Out-Null

        # O programa que faz o papel do jogo: sem janela, só espera. Quem o compila é o Windows
        # PowerShell, porque o PowerShell 7 não gera executáveis.
        $source = 'public static class StandIn { public static void Main() { System.Threading.Thread.Sleep(900000); } }'
        powershell -NoProfile -Command "Add-Type -TypeDefinition '$source' -OutputAssembly '$standIn' -OutputType WindowsApplication"
        if (-not (Test-Path $standIn)) { throw 'O programa que faz o papel do jogo não foi compilado.' }

        $manifest = @'
"AppState"
{
	"appid"		"730"
	"name"		"Counter-Strike 2"
	"installdir"		"Counter-Strike Global Offensive"
}
'@
        $videoOriginal = @'
"video.cfg"
{
	"Version"		"15"
	"VendorID"		"4318"
	"setting.fullscreen"		"1"
	"setting.mat_vsync"		"1"
	"setting.videocfg_shadow_quality"		"2"
	"setting.videocfg_particle_detail"		"2"
	"setting.shaderquality"		"1"
	"setting.aspectratiomode"		"0"
}
'@
        # O que o perfil Desempenho deve deixar: as quatro linhas em 0 e o resto igual, caractere por caractere.
        $videoPerformance = $videoOriginal
        foreach ($key in 'setting.mat_vsync', 'setting.videocfg_shadow_quality', 'setting.videocfg_particle_detail', 'setting.shaderquality') {
            $videoPerformance = [regex]::Replace($videoPerformance, '("' + [regex]::Escape($key) + '"\s+")[^"]*(")', '${1}0${2}')
        }
        $fortniteOriginal = @'
[/Script/FortniteGame.FortGameUserSettings]
bUseVSync=True
ResolutionSizeX=1920
ResolutionSizeY=1080

[ScalabilityGroups]
sg.ResolutionQuality=100.000000
sg.ShadowQuality=3
sg.EffectsQuality=2
sg.PostProcessQuality=3
'@
        $utf8 = New-Object System.Text.UTF8Encoding $false
        [IO.File]::WriteAllText((Join-Path $steam 'steamapps\appmanifest_730.acf'), $manifest, $utf8)
        [IO.File]::WriteAllText($video, $videoOriginal, $utf8)
        [IO.File]::WriteAllText($fortnite, $fortniteOriginal, $utf8)

        # A Steam grava o caminho dela com a barra comum; o endereço steam:// abre o programa de mentira.
        if (-not (Test-Path 'HKCU:\Software\Valve')) { $staged.ValveKey = 'HKCU:\Software\Valve' }
        $staged.SteamKey = $steamKey
        New-Item -Path $steamKey -Force | Out-Null
        Set-ItemProperty -Path $steamKey -Name 'SteamPath' -Value ($steam -replace '\\', '/')
        $staged.ProtocolKey = $protocolKey
        New-Item -Path "$protocolKey\shell\open\command" -Force | Out-Null
        Set-ItemProperty -Path $protocolKey -Name '(default)' -Value 'URL:steam protocol'
        Set-ItemProperty -Path $protocolKey -Name 'URL Protocol' -Value ''
        Set-ItemProperty -Path "$protocolKey\shell\open\command" -Name '(default)' -Value "`"$standIn`" `"%1`""

        $games = @{
            StandIn = $standIn; GameFolder = $gameFolder
            Video = $video; VideoOriginal = $videoOriginal; VideoPerformance = $videoPerformance
        }
        Write-Host "Jogos de mentira montados em $root"
    }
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
    $launched = $true
}
finally {
    # A montagem ou a abertura parou no meio, também por Ctrl+C: o Aetheris fecha, se abriu, e sai
    # o que já foi montado. O erro segue adiante sozinho.
    if (-not $launched) {
        try { if ($process -and -not $process.HasExited) { $process.Kill() } }
        catch { Write-Host "Aviso: o Aetheris não foi fechado: $($_.Exception.Message)" }
        Remove-StagedGames
    }
}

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

# O elemento com o foco do teclado, como o Windows o informa: tipo, nome e identificador.
function Get-FocusName {
    try {
        $focused = [System.Windows.Automation.AutomationElement]::FocusedElement
        if (-not $focused) { return 'nenhum elemento' }
        $current = $focused.Current
        $type = $current.ControlType.ProgrammaticName -replace '^ControlType\.', ''
        $id = if ($current.AutomationId) { " (#$($current.AutomationId))" } else { '' }
        return "$type '$($current.Name)'$id"
    }
    catch { return "sem leitura ($($_.Exception.Message))" }
}

# Registra onde uma área de rolagem está e quem tem o foco, para dizer em que momento a tela se
# mexeu sozinha: o WPF rola até o controle que recebe o foco do teclado.
function Write-ScrollPosition([string]$AutomationId, [string]$Moment) {
    $scroll = Find-Element ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) $AutomationId
    if (-not $scroll) { return }
    $pattern = $scroll.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    Write-Host ("Rolagem {0} {1}: {2:0.#}%. Foco: {3}. Na frente: {4}." -f $AutomationId, $Moment, $pattern.Current.VerticalScrollPercent, (Get-FocusName), (Get-FrontName))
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

function Read-Text([string]$AutomationId) {
    $element = Find-Element ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) $AutomationId
    if ($element) { return $element.Current.Name }
    return ''
}

# Espera um texto da tela chegar ao esperado e falha, mostrando os dois, quando não chega.
# Com -Like o esperado é um padrão com curingas.
function Wait-Text([string]$AutomationId, [string]$Expected, [int]$TimeoutSeconds = 25, [switch]$Like) {
    Watch-Text $AutomationId { param($text) if ($Like) { $text -clike $Expected } else { $text -ceq $Expected } } $TimeoutSeconds
    $actual = Read-Text $AutomationId
    $reached = if ($Like) { $actual -clike $Expected } else { $actual -ceq $Expected }
    if (-not $reached) { throw "Texto de ${AutomationId}: esperado '$Expected', veio '$actual'." }
}

# Acompanha o nome de um elemento já encontrado, sem procurar de novo na árvore: cada leitura custa
# uma chamada só, e é isso que deixa ver a tela em intervalos de poucos milissegundos. Devolve o
# tempo do relógio em que a condição passou a valer e falha quando o prazo acaba antes.
function Wait-Name($Element, [System.Diagnostics.Stopwatch]$Clock, [int]$TimeoutMs, [string]$What, [scriptblock]$Until) {
    $deadline = $Clock.ElapsedMilliseconds + $TimeoutMs
    do {
        $name = $Element.Current.Name
        if (& $Until $name) { return $Clock.ElapsedMilliseconds }
        Start-Sleep -Milliseconds 5
    } while ($Clock.ElapsedMilliseconds -lt $deadline)
    throw "Esperado em $TimeoutMs ms e não visto: $What. Texto na tela: '$name'."
}

function Get-FrontName {
    $front = [Native.Win]::GetForegroundWindow()
    if ($front -eq $process.MainWindowHandle) { return 'o Aetheris' }
    return [Native.Win]::Describe($front)
}

# Teclas de verdade vão para a janela que o Windows tem na frente, e o foco que o Aetheris mostra
# no campo não garante que seja ele. Põe o Aetheris lá e registra quem estava antes.
function Set-AppForeground {
    $before = Get-FrontName
    if ($before -ne 'o Aetheris') {
        [Native.Win]::BringToFront($process.MainWindowHandle) | Out-Null
        Start-Sleep -Milliseconds 300
    }
    Write-Host "Na frente antes das teclas: $before. Na hora das teclas: $(Get-FrontName)."
}

# Uma tecla apertada e solta, entregue à janela que está na frente como a de um teclado.
# Entrou no lugar do SendKeys do Windows Forms: com ele, em 4 de 9 rodadas do CI a lista da busca
# fechou e o Enter não abriu nada.
function Send-Key([byte]$VirtualKey, [switch]$Extended) {
    $flags = if ($Extended) { 1 } else { 0 }
    [Native.Win]::keybd_event($VirtualKey, 0, $flags, [UIntPtr]::Zero)
    [Native.Win]::keybd_event($VirtualKey, 0, ($flags -bor 2), [UIntPtr]::Zero)
    Start-Sleep -Milliseconds 200
}

# Os identificadores das palavras de estado que dizem "alteração pendente" na tela aberta.
function Get-PendingRows {
    $isText = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
    foreach ($text in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $isText)) {
        if ($text.Current.Name -clike '*, alteração pendente') { $text.Current.AutomationId }
    }
}

function Switch-Toggle([string]$Step) {
    $element = Find-Step $Step
    if (-not $element) { throw "Interruptor não encontrado: $Step" }
    $element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
}

# Escolhe um botão de opção ou outro elemento de escolha única.
function Select-Step([string]$Step) {
    $element = Find-Step $Step
    if (-not $element) { throw "Elemento não encontrado: $Step" }
    $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

function Find-Combo([string]$Name) {
    $byName = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    $isCombo = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ComboBox)
    return $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.AndCondition($byName, $isCombo)))
}

# O texto que um seletor mostra como escolhido; vazio quando nada está escolhido.
function Read-Combo($Combo) {
    $selected = $Combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
    if (-not $selected -or $selected.Count -eq 0) { return '' }
    return $selected[0].Current.Name
}

function Wait-Combo($Combo, [string]$Expected, [int]$TimeoutSeconds) {
    $deadline = (Get-Date).AddSeconds($TimeoutSeconds)
    do {
        $shown = Read-Combo $Combo
        if ($shown -ceq $Expected) { return }
        Start-Sleep -Milliseconds 300
    } while ((Get-Date) -lt $deadline)
    throw "O seletor '$($Combo.Current.Name)' mostra '$shown'; esperado '$Expected'."
}

# Escolhe um item de um seletor. O WPF só põe os itens na árvore de automação, e só deixa
# escolher um deles, depois de a lista ter montado as linhas: abre a lista, espera o item
# aparecer e fecha. A escolha é feita com ela fechada, como a de quem usa as setas.
function Select-ComboItem($Combo, [string]$Item) {
    $list = $Combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $byName = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Item)
    $isItem = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $condition = New-Object System.Windows.Automation.AndCondition($byName, $isItem)
    $list.Expand()
    $deadline = (Get-Date).AddSeconds(5)
    do {
        Start-Sleep -Milliseconds 250
        $element = $Combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    } while (-not $element -and (Get-Date) -lt $deadline)
    $list.Collapse()
    Start-Sleep -Milliseconds 300
    if (-not $element) { throw "O seletor '$($Combo.Current.Name)' não tem o item '$Item'." }
    $element.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

function Select-ListItem([string]$Name) {
    $byName = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    $isItem = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $item = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.AndCondition($byName, $isItem)))
    if (-not $item) { throw "Item de lista não encontrado: $Name" }
    $item.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
}

# Os planos de energia do Windows: identificador, nome e qual está ativo. O começo da linha muda
# com o idioma; o identificador, o nome entre parênteses e o asterisco do plano ativo, não.
function Get-PowerPlans {
    foreach ($line in (powercfg /list)) {
        if ($line -match '([0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12})\s+\(([^)]*)\)\s*(\*?)') {
            [pscustomobject]@{ Guid = $Matches[1].ToLowerInvariant(); Name = $Matches[2].Trim(); Active = $Matches[3] -eq '*' }
        }
    }
}

# O plano de energia ativo, pelo identificador: o nome muda com o idioma do Windows.
function Get-ActivePowerPlan {
    $match = [regex]::Match((powercfg /getactivescheme | Out-String), '[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}')
    if ($match.Success) { return $match.Value.ToLowerInvariant() }
    return ''
}

# Os serviços que a linha "Religar serviços" do Reparo inicia, como o Windows os mostra.
$guardedServices = 'PcaSvc', 'PlugPlay', 'DPS', 'DiagTrack', 'SysMain', 'EventLog'
function Write-GuardedServices([string]$Moment) {
    $list = Get-Service -Name $guardedServices -ErrorAction SilentlyContinue |
        ForEach-Object { '{0} ({1}, {2})' -f $_.Name, $_.Status, $_.StartType }
    Write-Host "Serviços ${Moment}: $($list -join '; ')"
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

# Aciona um botão de uma janela de diálogo pelo texto dele.
function Invoke-DialogButton($Dialog, [string]$Name) {
    $byName = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    $isButton = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $button = $Dialog.FindFirst([System.Windows.Automation.TreeScope]::Descendants, (New-Object System.Windows.Automation.AndCondition($byName, $isButton)))
    if (-not $button) { throw "O botão '$Name' não está na janela '$($Dialog.Current.Name)'." }
    Invoke-Element $button
}

# O número do ponto de restauração mais novo, lido pelo Windows PowerShell (o PowerShell 7 não tem
# esse comando): 0 com a lista vazia, -1 quando o Windows não deixa ler a lista.
function Get-NewestRestorePoint {
    $number = powershell -NoProfile -Command 'try { [int]@(Get-ComputerRestorePoint -ErrorAction Stop | Sort-Object SequenceNumber)[-1].SequenceNumber } catch { -1 }'
    return [int]($number | Select-Object -Last 1)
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

# Quanto processador o Aetheris gasta sem ninguém mexer nele: o tempo de processador do processo
# num intervalo em que o roteiro não faz nenhuma chamada, como fração de um núcleo.
function Measure-IdleCpu([string]$Moment, [int]$Seconds = 5) {
    $process.Refresh()
    $before = $process.TotalProcessorTime
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    Start-Sleep -Seconds $Seconds
    $process.Refresh()
    $used = ($process.TotalProcessorTime - $before).TotalMilliseconds
    Write-Host ("Processador com o Aetheris parado, {0}: {1:0} ms de processador em {2:0.0} s, {3:0.0}% de um núcleo." -f $Moment, $used, ($clock.ElapsedMilliseconds / 1000), (100 * $used / $clock.ElapsedMilliseconds))
}

# As cores de uma grade de pontos de uma área da tela, numa leitura só.
function Get-ScreenSample([System.Drawing.Rectangle]$Area) {
    $bitmap = New-Object System.Drawing.Bitmap $Area.Width, $Area.Height
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($Area.X, $Area.Y, 0, 0, $bitmap.Size)
        for ($y = 8; $y -lt $Area.Height; $y += 16) {
            for ($x = 8; $x -lt $Area.Width; $x += 24) { $bitmap.GetPixel($x, $y) }
        }
    }
    finally { $graphics.Dispose(); $bitmap.Dispose() }
}

# Diz se duas leituras da mesma área diferem em algum ponto por mais que a tolerância, canal por canal.
function Test-SampleChanged($First, $Second, [int]$Tolerance) {
    for ($index = 0; $index -lt $First.Count; $index++) {
        $a = $First[$index]
        $b = $Second[$index]
        if ([Math]::Abs($a.R - $b.R) -gt $Tolerance -or [Math]::Abs($a.G - $b.G) -gt $Tolerance -or [Math]::Abs($a.B - $b.B) -gt $Tolerance) { return $true }
    }
    return $false
}

function Save-Capture([string]$Name) {
    if ($process.HasExited) { throw "O Aetheris encerrou antes da captura '$Name' (código $($process.ExitCode))." }
    $bounds = $window.Current.BoundingRectangle
    $bitmap = New-Object System.Drawing.Bitmap ([int]$bounds.Width), ([int]$bounds.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        # A cópia vem da tela já composta pelo Windows, então traz também as janelas transparentes
        # que ficam por cima, como a da mira. O Aetheris é uma delas.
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

# Uma seção que falha não derruba as seguintes: a falha fica anotada com a linha do script e uma
# captura da tela naquele momento, e o script termina em erro depois de percorrer todas.
$failures = New-Object System.Collections.Generic.List[string]
function Add-Failure([string]$Section, [System.Management.Automation.ErrorRecord]$Problem) {
    # A pilha traz a linha onde a espera falhou e a linha da seção que a chamou.
    $lines = @([regex]::Matches([string]$Problem.ScriptStackTrace, 'line (\d+)') | ForEach-Object { $_.Groups[1].Value })
    $where = if ($lines.Count -gt 0) { $lines -join ' < ' } else { [string]$Problem.InvocationInfo.ScriptLineNumber }
    $failures.Add("$Section (linha $where): $($Problem.Exception.Message)")
    Write-Host "FALHA na seção $Section, linha ${where}: $($Problem.Exception.Message)"
    if ($process.HasExited) { throw "O Aetheris encerrou durante a seção $Section (código $($process.ExitCode))." }
    try { Save-Capture "falha-$Section" }
    catch { Write-Host "A captura da falha não foi salva: $($_.Exception.Message)" }
}

try {
    Start-Sleep -Seconds 3
    # Primeira abertura neste perfil do Windows: o aviso ocupa o lugar da tela inicial, e a barra
    # lateral só existe depois de "Entendi, continuar". Num perfil que já leu o aviso, ele não aparece.
    try {
        $noticeMark = Join-Path $env:LOCALAPPDATA 'Aetheris\terms-accepted.txt'
        $accept = Find-Step '#FirstRunAcceptButton'
        if ($accept) {
            if (Find-Step 'Início') { throw 'A barra lateral está ao alcance com o aviso de primeira abertura na tela.' }
            Save-Capture '00-aviso'
            Invoke-Element $accept
            Start-Sleep -Seconds 2
            if (Find-Step '#FirstRunAcceptButton') { throw 'O aviso de primeira abertura continua na tela depois de aceito.' }
            if (-not (Find-Step 'Início')) { throw 'A barra lateral não voltou depois do aviso de primeira abertura.' }
            $mark = if (Test-Path $noticeMark) { (Get-Content $noticeMark -Raw).Trim() } else { '' }
            if (-not $mark) { throw "O aviso foi aceito, mas a leitura não ficou gravada em $noticeMark." }
            Write-Host "Aviso de primeira abertura aceito; leitura gravada como '$mark'."
        }
        elseif ((Test-Path $noticeMark) -or (Test-Path (Join-Path $env:LOCALAPPDATA 'dlrow\terms-accepted.txt'))) {
            Write-Host 'Aviso de primeira abertura: já lido neste perfil do Windows.'
        }
        else { throw 'Este perfil do Windows nunca leu o aviso de primeira abertura, e ele não apareceu.' }
    }
    catch { Add-Failure 'aviso' $_ }

    # Tempo para as primeiras leituras de hardware chegarem à tela inicial.
    Start-Sleep -Seconds 6
    # Duas medições seguidas: a primeira ainda pode pegar o fim do trabalho de abertura.
    Measure-IdleCpu 'na tela inicial, logo depois de abrir'
    Measure-IdleCpu 'na tela inicial, cinco segundos depois'
    # O uso da placa de vídeo na tela inicial sai de uma consulta só ao Windows. Onde ele lista
    # motores 3D, a tela precisa mostrar um número depois desses segundos, não n/d.
    try {
        $gpuText = Read-Text 'HomeGpuUsage'
        $engines = @((Get-Counter -ListSet 'GPU Engine' -ErrorAction SilentlyContinue).PathsWithInstances |
            Where-Object { $_ -like '*engtype_3D)\Utilization Percentage' }).Count
        Write-Host "Placa de vídeo na tela inicial: '$gpuText'; o Windows lista $engines motor(es) 3D."
        if ($engines -gt 0 -and $gpuText -notmatch '^\d+%$') { throw "O Windows lista motores 3D, e a tela inicial mostra '$gpuText' para a placa de vídeo." }
    }
    catch { Add-Failure 'placa-de-video-inicio' $_ }
    $pages = [ordered]@{
        '01-inicio'         = 'Início'
        '02-componentes'    = 'Componentes'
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
        try {
            Open-Step $entry.Value 2500
            Save-Capture $entry.Key
        }
        catch { Add-Failure $entry.Key $_ }
    }

    # Jogos: a procura termina, a lista mostra o que há neste PC e o jogo do topo abre à direita.
    try {
        Open-Step 'Jogos' 1200
        Watch-Text 'GamesLead' { param($text) $text -match 'encontrad|não terminou' } 60
        if ($games) {
            # O Counter-Strike 2 de mentira: instalado pela Steam, fechado, com o arquivo de vídeo de uma conta.
            Wait-Text 'GamesLead' '2 jogos encontrados.'
            Wait-Text 'GameDetailTitle' 'Counter-Strike 2'
            Wait-Text 'GameDetailState' "Instalado pela Steam em $($games.GameFolder)."
            Wait-Text 'GamePriorityText' 'Jogo fechado'
            Wait-Text 'GameConfigSummary' '4 linhas mudam com o perfil Desempenho.'
            $launch = Find-Step '#GameLaunchButton'
            if (-not $launch -or $launch.Current.Name -cne 'Iniciar pela Steam') { throw 'O botão Iniciar pela Steam não está na tela do Counter-Strike 2.' }
        }
        Start-Sleep -Milliseconds 800
        Write-Host "Jogos: $(Read-Text 'GamesLead') Aberto à direita: $(Read-Text 'GameDetailTitle'). $(Read-Text 'GameDetailState')"
        Save-Capture '03-jogos'
    }
    catch { Add-Failure 'jogos-lista' $_ }

    if ($games) {
        # Aplicar o perfil: o arquivo muda só nas quatro linhas e a cópia de antes fica ao lado dele.
        try {
            $cfg = Split-Path $games.Video
            Open-Step '#GameConfigApplyButton' 300
            Wait-Text 'GameConfigSummary' 'O arquivo já está igual ao perfil Desempenho.'
            if ([IO.File]::ReadAllText($games.Video) -cne $games.VideoPerformance) {
                throw "O arquivo não ficou como o perfil Desempenho pede:`n$([IO.File]::ReadAllText($games.Video))"
            }
            $copies = @(Get-ChildItem $cfg -Filter 'cs2_video.txt.dlrow-backup-*' | Where-Object Extension -ne '.sha256')
            if ($copies.Count -ne 1 -or [IO.File]::ReadAllText($copies[0].FullName) -cne $games.VideoOriginal) {
                throw "A cópia de antes da aplicação não está ao lado do arquivo. Encontradas: $($copies.Count)"
            }
            Write-Host "Perfil aplicado. Rodapé: $(Read-Text 'StatusText') | $(Read-Text 'GameConfigBackupText')"
            Save-Capture '03a-jogos-perfil-aplicado'

            # Outro perfil e desfazer: o arquivo volta ao que era, caractere por caractere, e a cópia é consumida.
            Select-Step '#GameProfileQualityRadio'
            Wait-Text 'GameConfigSummary' '4 linhas mudam com o perfil Qualidade.'
            Open-Step '#GameConfigRestoreButton' 300
            Wait-Text 'GameConfigSummary' 'O arquivo já está igual ao perfil Qualidade.'
            if ([IO.File]::ReadAllText($games.Video) -cne $games.VideoOriginal) {
                throw "Desfazer não devolveu o arquivo original:`n$([IO.File]::ReadAllText($games.Video))"
            }
            $left = @(Get-ChildItem $cfg -Filter 'cs2_video.txt.dlrow-backup-*')
            if ($left.Count -ne 0) { throw "Desfazer deixou cópias para trás: $($left.Name -join ', ')" }
            Write-Host "Aplicação desfeita. Rodapé: $(Read-Text 'StatusText')"
            Select-Step '#GameProfilePerformanceRadio'
            Wait-Text 'GameConfigSummary' '4 linhas mudam com o perfil Desempenho.'
        }
        catch { Add-Failure 'jogos-perfil' $_ }

        # Iniciar: o pedido passa pelo endereço steam://, o processo aparece e a tela passa a acompanhá-lo.
        try {
            Open-Step '#GameLaunchButton' 300
            $deadline = (Get-Date).AddSeconds(40)
            while (-not ($game = Get-Process -Name cs2 -ErrorAction SilentlyContinue | Select-Object -First 1)) {
                if ((Get-Date) -gt $deadline) { throw "O botão Iniciar pela Steam não abriu o programa registrado em steam://. Rodapé: $(Read-Text 'StatusText')" }
                Start-Sleep -Milliseconds 300
            }
            $parentId = (Get-CimInstance Win32_Process -Filter "ProcessId = $($game.Id)").ParentProcessId
            $parent = Get-Process -Id $parentId -ErrorAction SilentlyContinue
            $parentName = if ($parent) { "$($parent.ProcessName) ($parentId)" } else { "um processo que já fechou ($parentId)" }
            Write-Host "Jogo iniciado: processo $($game.Id), filho de $parentName; o Aetheris é o processo $($process.Id). Rodapé: $(Read-Text 'StatusText')"
            Wait-Text 'GameDetailState' 'Aberto agora.*' -Like
            Wait-Text 'GamesLead' '2 jogos encontrados, 1 aberto agora.'
            Wait-Text 'GamePriorityText' 'Desativado'
            Wait-Text 'GameConfigSummary' 'Feche o Counter-Strike 2 para aplicar. Um jogo aberto regrava o arquivo ao sair.'

            # Prioridade: o interruptor muda o processo de verdade, e o Windows confirma.
            Switch-Toggle '#GamePriorityToggle'
            Wait-Text 'GamePriorityText' 'Ativado'
            $game.Refresh()
            if ($game.PriorityClass -ne 'AboveNormal') { throw "A tela diz Ativado, mas o Windows mostra a prioridade $($game.PriorityClass)." }
            Write-Host "Prioridade do processo com o interruptor ligado: $($game.PriorityClass). Rodapé: $(Read-Text 'StatusText')"
            Save-Capture '03b-jogos-aberto'
            Switch-Toggle '#GamePriorityToggle'
            Wait-Text 'GamePriorityText' 'Desativado'
            $game.Refresh()
            if ($game.PriorityClass -ne 'Normal') { throw "A tela diz Desativado, mas o Windows mostra a prioridade $($game.PriorityClass)." }

            # O jogo fecha e a tela volta sozinha ao estado de jogo fechado.
            Stop-Process -Id $game.Id -Force
            Wait-Text 'GamePriorityText' 'Jogo fechado'
            Wait-Text 'GamesLead' '2 jogos encontrados.'
        }
        catch { Add-Failure 'jogos-aberto' $_ }
        finally { Stop-StandIn }

        # Outro jogo da lista: do Fortnite só existe o arquivo de configuração.
        try {
            Select-ListItem 'Fortnite'
            Wait-Text 'GameDetailTitle' 'Fortnite'
            Wait-Text 'GameDetailState' 'A instalação não foi encontrada, mas o arquivo de configuração do jogo está neste PC.'
            Wait-Text 'GameConfigSummary' '4 linhas mudam com o perfil Desempenho.'
            Save-Capture '03c-jogos-so-o-arquivo'
        }
        catch { Add-Failure 'jogos-so-o-arquivo' $_ }
    }

    # A mira: liga, troca o desenho e desliga. A janela dela fica no centro do monitor principal,
    # por cima de tudo, e por isso aparece na própria captura.
    try {
        Scroll-ToEnd 'GamesScroll'
        Switch-Toggle '#CrosshairToggle'
        Wait-Text 'CrosshairState' 'Ativado'
        Select-ListItem 'Branca com ponto'
        Wait-Text 'CrosshairNameText' 'Branca com ponto'
        $overlay = Find-Dialog 'Mira do Aetheris' 5
        if (-not $overlay) { throw 'O interruptor da mira ficou em Ativado, mas a janela dela não existe.' }
        $mark = $overlay.Current.BoundingRectangle
        $screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
        Write-Host ("Mira: janela de {0}x{1} com o centro em ({2}, {3}); o centro do monitor principal é ({4}, {5})." -f `
            $mark.Width, $mark.Height, ($mark.X + $mark.Width / 2), ($mark.Y + $mark.Height / 2), ($screen.X + $screen.Width / 2), ($screen.Y + $screen.Height / 2))
        if ([Math]::Abs(($mark.X + $mark.Width / 2) - ($screen.X + $screen.Width / 2)) -gt 2 -or
            [Math]::Abs(($mark.Y + $mark.Height / 2) - ($screen.Y + $screen.Height / 2)) -gt 2) {
            throw 'A mira não está no centro do monitor principal.'
        }
        Start-Sleep -Milliseconds 600
        Save-Capture '03d-jogos-mira'
        Switch-Toggle '#CrosshairToggle'
        Wait-Text 'CrosshairState' 'Desativado'
        if (Find-Dialog 'Mira do Aetheris' 1) { throw 'O interruptor da mira ficou em Desativado, mas a janela dela continua aberta.' }
    }
    catch { Add-Failure 'jogos-mira' $_ }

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
        try {
            foreach ($step in $view.Value) { Open-Step $step 1800 }
            Save-Capture $view.Key
        }
        catch { Add-Failure $view.Key $_ }
    }

    # Ponto de restauração pelo botão da tela inicial: a linha de estado diz o que o Windows respondeu,
    # e a resposta precisa bater com a lista de pontos do próprio Windows. Num Windows Server, como o
    # do CI, o recurso não existe: o esperado ali é a recusa, com a resposta do Windows na frase.
    $restoreRefused = $false
    try {
        Open-Step 'Início' 1000
        $newestBefore = Get-NewestRestorePoint
        Open-Step '#HomeRestoreTaskButton' 300
        Wait-Enabled '#HomeRestoreTaskButton' 200
        $answer = Read-Text 'StatusText'
        $newestAfter = Get-NewestRestorePoint
        Write-Host "Ponto de restauração: $answer | Mais novo na lista do Windows antes: $newestBefore; depois: $newestAfter (0 = lista vazia, -1 = lista ilegível)."
        if ($answer -cnotmatch '^(Ponto de restauração (criado|não criado)|O Windows (não criou outro|aceitou o pedido|não informou erro))') {
            throw "A linha de estado não traz o resultado do pedido: $answer"
        }
        $created = $answer -ceq 'Ponto de restauração criado pelo Windows.'
        if ($created -ne ($newestAfter -gt $newestBefore)) {
            throw "A tela e o Windows discordam: a tela diz '$answer', e o ponto mais novo da lista passou de $newestBefore para $newestAfter."
        }
        $restoreRefused = $answer -clike 'Ponto de restauração não criado.*'
        Save-Capture '01a-inicio-ponto-de-restauracao'
        # O aviso flutuante de uma falha fica 6 s na tela; as capturas seguintes não devem carregá-lo.
        Start-Sleep -Seconds 7
    }
    catch { Add-Failure 'ponto-de-restauracao' $_ }

    # Otimizações, aplicar em lote: um perfil deixa alterações pendentes e a pergunta escurece a janela.
    # Cancelar não grava nada. Onde o Windows recusa o ponto de restauração, a segunda pergunta traz a
    # resposta dele, e cancelar ali também não grava nada. A primeira pergunta só é confirmada com
    # -ApplyOptimizations e quando o Windows acabou de recusar o ponto: se ele aceitar o pedido nessa
    # vez, não há segunda pergunta e o perfil inteiro é aplicado.
    try {
        Open-Step 'Otimizações' 1500
        Open-Step 'Essenciais' 800
        Open-Step '#OptimizationPresetOptimizedButton' 700
        $pendingText = Read-Text 'OptimizationModernStateText'
        if ($pendingText -cnotmatch '^(\d+) alteraç(ão pendente|ões pendentes)$') {
            Write-Host "Otimizações: o perfil Otimizado não deixou alterações pendentes ($pendingText); não há pergunta para abrir."
        }
        else {
            $question = if ($Matches[1] -eq '1') { 'Aplicar 1 alteração?' } else { "Aplicar $($Matches[1]) alterações?" }
            Open-Step '#ApplyOptimizationControllerButton' 600
            $dialog = Find-Dialog $question 10
            if (-not $dialog) { throw "A pergunta '$question' não abriu." }
            Start-Sleep -Milliseconds 400
            Save-Capture '05g-otimizacoes-confirmar'
            Invoke-DialogButton $dialog 'Cancelar'
            Wait-Enabled '#ApplyOptimizationControllerButton' 15
            Wait-Text 'OptimizationModernStateText' $pendingText

            if ($restoreRefused -and $ApplyOptimizations) {
                Open-Step '#ApplyOptimizationControllerButton' 600
                $dialog = Find-Dialog $question 10
                if (-not $dialog) { throw "A pergunta '$question' não abriu pela segunda vez." }
                Invoke-DialogButton $dialog 'Aplicar'
                $second = Find-Dialog 'Aplicar sem ponto de restauração?' 200
                if (-not $second) { throw "A pergunta sobre aplicar sem ponto de restauração não abriu. Rodapé: $(Read-Text 'StatusText') | Barra: $(Read-Text 'OptimizationModernStateText')" }
                $preset = Find-Step '#OptimizationPresetDefaultButton'
                if (-not $preset -or $preset.Current.IsEnabled) { throw 'Os perfis continuam aceitando cliques com o lote em andamento.' }
                Start-Sleep -Milliseconds 400
                Save-Capture '05h-otimizacoes-sem-ponto'
                Invoke-DialogButton $second 'Cancelar'
                Wait-Text 'StatusText' 'Nada foi aplicado. As alterações continuam marcadas como pendentes.'
                Wait-Text 'OptimizationModernStateText' $pendingText
                Wait-Enabled '#OptimizationPresetDefaultButton' 15
                Save-Capture '05i-otimizacoes-nada-aplicado'
            }
            elseif ($restoreRefused) {
                Write-Host 'Otimizações: sem -ApplyOptimizations a primeira pergunta não é confirmada, então a pergunta sobre aplicar sem ponto de restauração não foi aberta e o perfil não foi aplicado.'
            }
            else {
                Write-Host 'Otimizações: este Windows não recusou o ponto de restauração, então a primeira pergunta não foi confirmada e o perfil não foi aplicado.'
            }
        }
    }
    catch { Add-Failure 'otimizacoes-lote' $_ }

    # Otimizações, aplicar de verdade (só com -ApplyOptimizations). Do perfil Otimizado ficam marcados
    # dois ajustes que moram no Registro do usuário; o lote os grava, cada linha mostra a resposta do
    # Windows e o Registro precisa concordar com a tela. Depois cada um é desfeito no próprio
    # interruptor, que é o caminho de quem mexe em uma linha só.
    if ($ApplyOptimizations) {
        $mouseKey = 'HKCU:\Control Panel\Mouse'
        $toastKey = 'HKCU:\SOFTWARE\Policies\Microsoft\Windows\CurrentVersion\PushNotifications'
        # O mouse e as notificações são lidos antes do primeiro trecho que os grava e voltam pelo
        # Registro no fim deste bloco, aconteça o que acontecer nos trechos. $toastCreated é a chave
        # mais alta do caminho da política que ainda não existe; se ela for criada, sai no fim.
        $toastBefore = if (Test-Path $toastKey) { (Get-ItemProperty $toastKey).NoToastApplicationNotification } else { $null }
        $toastCreated = $null
        $toastParent = $toastKey
        while (-not (Test-Path $toastParent)) { $toastCreated = $toastParent; $toastParent = Split-Path $toastParent }
        $mouseBefore = Get-ItemProperty $mouseKey
        try {
            try {
                $kept = 'Opt24MouseAccelerationTag', 'Opt24NotificationsTag'
                # A sessão carrega o Registro ao entrar no Windows, então as duas leituras precisam
                # coincidir na ordem em que o Aetheris grava: limite 1, limite 2, aceleração.
                $savedMouse = "$($mouseBefore.MouseThreshold1),$($mouseBefore.MouseThreshold2),$($mouseBefore.MouseSpeed)"
                $liveMouse = [Native.Win]::ReadMouse()
                Write-Host "Mouse antes do teste: Registro $savedMouse; sessão $liveMouse (limite 1, limite 2, aceleração)."
                if ($liveMouse -ne $savedMouse) { throw "A sessão do Windows ($liveMouse) não coincide com o Registro ($savedMouse) na ordem limite 1, limite 2, aceleração." }
                # Abrir a tela de novo desfaz o perfil deixado pelo trecho anterior e relê o Windows.
                Open-Step 'Início' 600
                Open-Step 'Otimizações' 1500
                Open-Step 'Essenciais' 800
                Wait-Text 'OptimizationModernStateText' '* ajustes ativos' -Like
                Open-Step '#OptimizationPresetOptimizedButton' 700
                # Desmarcar uma linha pendente a devolve ao estado do Windows sem gravar nada.
                foreach ($id in @(Get-PendingRows | Where-Object { $kept -notcontains $_ })) {
                    Switch-Toggle ('#' + ($id -replace 'Tag$', 'Toggle'))
                    Start-Sleep -Milliseconds 200
                }
                $pending = @(Get-PendingRows)
                $extra = @($pending | Where-Object { $kept -notcontains $_ })
                if ($extra.Count -gt 0) { throw "Linhas que deviam ter voltado ao estado do Windows continuam pendentes: $($extra -join ', ')" }
                if ($pending.Count -eq 0) {
                    Write-Host 'Otimizações: os dois ajustes do teste já estão ativos neste Windows; não há lote para aplicar.'
                }
                else {
                    $one = $pending.Count -eq 1
                    $question = if ($one) { 'Aplicar 1 alteração?' } else { "Aplicar $($pending.Count) alterações?" }
                    $done = if ($one) { '1 alteração aplicada e confirmada pelo Windows.' } else { "$($pending.Count) alterações aplicadas e confirmadas pelo Windows." }
                    Wait-Text 'OptimizationModernStateText' $(if ($one) { '1 alteração pendente' } else { "$($pending.Count) alterações pendentes" })
                    Open-Step '#ApplyOptimizationControllerButton' 600
                    $dialog = Find-Dialog $question 10
                    if (-not $dialog) { throw "A pergunta '$question' não abriu." }
                    Invoke-DialogButton $dialog 'Aplicar'
                    # Onde o Windows recusa o ponto de restauração, a segunda pergunta precisa de um sim.
                    $withoutRestorePoint = $false
                    $deadline = (Get-Date).AddSeconds(240)
                    do {
                        if (-not $withoutRestorePoint) {
                            $second = Find-Dialog 'Aplicar sem ponto de restauração?' 1
                            if ($second) {
                                Invoke-DialogButton $second 'Aplicar mesmo assim'
                                $withoutRestorePoint = $true
                            }
                        }
                        Start-Sleep -Milliseconds 300
                        $result = Read-Text 'StatusText'
                        # Só as frases do lote terminam a espera: a linha de estado pode trazer outra, mais antiga, que também fala do Windows.
                        $finished = $result -clike '*alteraç* confirmada* pelo Windows.*' -or $result -clike 'A aplicação parou*'
                    } while (-not $finished -and (Get-Date) -lt $deadline)
                    Write-Host "Otimizações, lote: $result"
                    $expected = if ($withoutRestorePoint) { "$done Sem ponto de restauração." } else { "$done*" }
                    if ($result -cnotlike $expected) { throw "O lote não terminou como esperado. Esperado: '$expected'. Linha de estado: '$result'." }
                    Wait-Enabled '#OptimizationPresetDefaultButton' 15
                    foreach ($id in $pending) { Wait-Text $id 'Ativado' 15 }
                    $mouse = (Get-ItemProperty $mouseKey).MouseSpeed
                    $liveMouse = [Native.Win]::ReadMouse()
                    $toast = (Get-ItemProperty $toastKey -ErrorAction SilentlyContinue).NoToastApplicationNotification
                    Write-Host "Registro depois do lote: MouseSpeed=$mouse; NoToastApplicationNotification=$toast. Mouse na sessão: $liveMouse."
                    if ($pending -contains 'Opt24MouseAccelerationTag' -and $mouse -ne '0') { throw "A tela diz que a aceleração do mouse está desativada, e MouseSpeed está em '$mouse'." }
                    if ($pending -contains 'Opt24MouseAccelerationTag' -and $liveMouse -ne '0,0,0') { throw "A tela diz que a aceleração do mouse está desativada, e a sessão do Windows usa $liveMouse." }
                    if ($pending -contains 'Opt24NotificationsTag' -and $toast -ne 1) { throw "A tela diz que as notificações estão desativadas, e NoToastApplicationNotification está em '$toast'." }
                    Save-Capture '05j-otimizacoes-aplicado'

                    # Um interruptor mexido à mão grava na hora, sem pergunta; a linha de estado diz o nome
                    # da linha e o estado que o Windows confirmou.
                    foreach ($id in $pending) {
                        $switch = '#' + ($id -replace 'Tag$', 'Toggle')
                        $title = (Find-Step $switch).Current.Name
                        Switch-Toggle $switch
                        Wait-Text 'StatusText' "${title}: desativado e confirmado pelo Windows."
                        Wait-Text $id 'Desativado' 15
                    }
                    $mouse = (Get-ItemProperty $mouseKey).MouseSpeed
                    $liveMouse = [Native.Win]::ReadMouse()
                    $toast = (Get-ItemProperty $toastKey -ErrorAction SilentlyContinue).NoToastApplicationNotification
                    Write-Host "Registro depois de desfazer: MouseSpeed=$mouse; NoToastApplicationNotification=$toast. Mouse na sessão: $liveMouse."
                    if ($pending -contains 'Opt24MouseAccelerationTag' -and $mouse -ne '1') { throw "A tela diz que a aceleração do mouse voltou, e MouseSpeed está em '$mouse'." }
                    if ($pending -contains 'Opt24MouseAccelerationTag' -and $liveMouse -ne '6,10,1') { throw "A tela diz que a aceleração do mouse voltou, e a sessão do Windows usa $liveMouse." }
                    if ($pending -contains 'Opt24NotificationsTag' -and $toast -ne 0) { throw "A tela diz que as notificações voltaram, e NoToastApplicationNotification está em '$toast'." }
                    Save-Capture '05k-otimizacoes-desfeito'
                }
            }
            catch { Add-Failure 'otimizacoes-aplicar' $_ }

            $desktopKey = 'HKCU:\Control Panel\Desktop'
            $delayBefore = (Get-ItemProperty $desktopKey).MenuShowDelay
            try {
                # O atraso dos menus é um número, não um interruptor. O seletor precisa mostrar o que o
                # Windows tem, mesmo um valor fora das quatro opções, e uma escolha é gravada e confirmada.
                try {
                    Set-ItemProperty $desktopKey -Name MenuShowDelay -Value '250'
                    # Abrir a aba relê o Windows.
                    Open-Step 'Início' 600
                    Open-Step 'Otimizações' 1500
                    Open-Step 'Personalização' 800
                    $combo = Find-Combo 'Atraso dos menus'
                    if (-not $combo) { throw 'Seletor do atraso dos menus não encontrado.' }
                    Wait-Combo $combo '250 ms' 20
                    # A linha fica no fim da aba.
                    Scroll-ToEnd 'OptimizationExtendedScrollViewer'
                    Write-ScrollPosition 'OptimizationExtendedScrollViewer' 'antes da captura'
                    Save-Capture '05l-otimizacoes-atraso-lido'
                    Write-ScrollPosition 'OptimizationExtendedScrollViewer' 'depois da captura'
                    Select-ComboItem $combo '100 ms'
                    Wait-Text 'StatusText' 'Atraso dos menus: 100 ms, confirmado pelo Windows.'
                    $written = (Get-ItemProperty $desktopKey).MenuShowDelay
                    Write-Host "Atraso dos menus: havia '$delayBefore' no Registro; posto em 250, o seletor mostrou 250 ms; escolhido 100 ms, o Registro ficou com '$written'."
                    if ($written -ne '100') { throw "A tela confirmou 100 ms, e MenuShowDelay está em '$written'." }
                    Wait-Combo $combo '100 ms' 10
                    Save-Capture '05m-otimizacoes-atraso-gravado'
                }
                catch { Add-Failure 'atraso-dos-menus' $_ }

                # Voltar para Otimizações relê a aba que ficou aberta. O valor muda por fora com outra
                # tela na frente, e a volta pela barra lateral, sem clique na aba, precisa mostrá-lo.
                try {
                    Open-Step 'Otimizações' 1500
                    Open-Step 'Personalização' 800
                    Open-Step 'Início' 600
                    Set-ItemProperty $desktopKey -Name MenuShowDelay -Value '200'
                    Open-Step 'Otimizações' 1500
                    $combo = Find-Combo 'Atraso dos menus'
                    if (-not $combo) { throw 'A aba Personalização não estava aberta na volta para Otimizações.' }
                    Wait-Combo $combo '200 ms' 20
                    Write-Host 'Otimizações, volta para a tela: o seletor mostrou os 200 ms postos no Registro, sem clique na aba.'
                }
                catch { Add-Failure 'otimizacoes-volta' $_ }
            }
            finally {
                # O valor de antes volta pelo Registro, aconteça o que acontecer acima.
                if ($null -eq $delayBefore) { Remove-ItemProperty $desktopKey -Name MenuShowDelay -ErrorAction SilentlyContinue }
                else { Set-ItemProperty $desktopKey -Name MenuShowDelay -Value $delayBefore }
            }

            # Otimizações lê o Windows fora da tela, e uma leitura dura o tempo de várias consultas a
            # serviços. O que a pessoa faz nesse intervalo precisa ficar: o perfil marcado continua
            # marcado, e o interruptor aplicado continua como o Windows respondeu. A chegada da leitura
            # é vista numa linha mudada por fora, a das notificações, que mora na política do usuário.
            try {
                if (-not (Test-Path $toastKey)) { New-Item $toastKey -Force | Out-Null }
                $byId = [System.Windows.Automation.AutomationElement]::AutomationIdProperty
                $exercised = $false
                foreach ($attempt in 1..3) {
                    Open-Step 'Início' 600
                    Open-Step 'Otimizações' 1500
                    Open-Step 'Essenciais' 800
                    $bar = Find-Element $byId 'OptimizationModernStateText'
                    $toastTag = Find-Element $byId 'Opt24NotificationsTag'
                    $mouseTag = Find-Element $byId 'Opt24MouseAccelerationTag'
                    $mouseSwitch = Find-Step '#Opt24MouseAccelerationToggle'
                    $page = Find-Step 'Otimizações'
                    $preset = Find-Step '#OptimizationPresetOptimizedButton'
                    foreach ($needed in $bar, $toastTag, $mouseTag, $mouseSwitch, $page, $preset) {
                        if (-not $needed) { throw 'Um elemento da aba Essenciais não foi encontrado.' }
                    }

                    # Ponto de partida sem leitura a caminho. Uma mudança feita por fora só aparece na
                    # linha quando chega uma leitura começada depois dela, e as leituras vêm uma de cada
                    # vez: ver a mudança garante que as leituras anteriores chegaram. As notificações são
                    # ativadas por fora, e desativadas antes quando a linha já as mostra ativadas, para a
                    # chegada se ver como mudança. Aqui a tela é aberta de novo a cada 4 s, porque uma
                    # abertura que encontra uma leitura já começada não começa outra, e aquela pode não
                    # trazer a mudança.
                    $clock = [System.Diagnostics.Stopwatch]::StartNew()
                    $values = @(if ($toastTag.Current.Name -ceq 'Ativado') { 0 }) + 1
                    foreach ($value in $values) {
                        $word = if ($value -eq 1) { 'Ativado' } else { 'Desativado' }
                        Set-ItemProperty $toastKey -Name NoToastApplicationNotification -Value $value -Type DWord
                        $clock.Restart()
                        $seen = $false
                        do {
                            $opened = $clock.ElapsedMilliseconds
                            Invoke-Element $page
                            do {
                                Start-Sleep -Milliseconds 20
                                $seen = $toastTag.Current.Name -ceq $word
                            } while (-not $seen -and $clock.ElapsedMilliseconds - $opened -lt 4000)
                        } while (-not $seen -and $clock.ElapsedMilliseconds -lt 20000)
                        if (-not $seen) { throw "As notificações postas por fora em '$word' não apareceram na tela em 20 s, com a tela aberta a cada 4 s. Linha: '$($toastTag.Current.Name)'." }
                    }
                    # Desativadas por fora e uma abertura só. Quando a linha mostrar a mudança, chegou a
                    # leitura que essa abertura começou ou encontrou a caminho, e nenhuma outra começou.
                    Set-ItemProperty $toastKey -Name NoToastApplicationNotification -Value 0 -Type DWord
                    $clock.Restart()
                    Invoke-Element $page
                    try { $readMs = Wait-Name $toastTag $clock 20000 'notificações desativadas por fora' { param($text) $text -ceq 'Desativado' } }
                    catch {
                        Write-Host "Ponto de partida, tentativa ${attempt}: $($_.Exception.Message) A tentativa recomeça."
                        continue
                    }
                    $startMouse = $mouseTag.Current.Name
                    $startBar = $bar.Current.Name
                    Write-Host "Ponto de partida, tentativa ${attempt}: a linha das notificações mostrou a mudança feita por fora $readMs ms depois de a tela ser aberta. Mouse: '$startMouse'. Barra: '$startBar'."
                    if ($startMouse -cne 'Desativado' -or $startBar -cnotlike '* ajustes ativos') {
                        throw "Ponto de partida fora do esperado. Mouse: '$startMouse'. Barra: '$startBar'."
                    }

                    # Um perfil marcado, para a abertura da tela ter o que desfazer.
                    Invoke-Element $preset
                    $null = Wait-Name $bar $clock 5000 'perfil Otimizado marcado' { param($text) $text -cmatch '^\d+ alteraç(ão pendente|ões pendentes)$' }
                    $marked = $bar.Current.Name
                    $count = [int]($marked -replace '\D')
                    if ($toastTag.Current.Name -cne 'Desativado, alteração pendente' -or $mouseTag.Current.Name -cne 'Desativado, alteração pendente') {
                        throw "O perfil Otimizado não marcou as duas linhas do teste. Notificações: '$($toastTag.Current.Name)'. Mouse: '$($mouseTag.Current.Name)'."
                    }

                    # As notificações mudam por fora. A tela só fica sabendo quando a leitura chegar.
                    Set-ItemProperty $toastKey -Name NoToastApplicationNotification -Value 1 -Type DWord
                    # Abrir a tela de novo desfaz a seleção na hora e começa a leitura do Windows.
                    $clock.Restart()
                    Invoke-Element $page
                    $discardedMs = Wait-Name $bar $clock 5000 'seleção desfeita ao abrir a tela' { param($text) $text -clike '* ajustes ativos' }
                    # O perfil é marcado com a leitura a caminho.
                    Invoke-Element $preset
                    $markedMs = Wait-Name $bar $clock 5000 'perfil marcado com a leitura a caminho' { param($text) $text -clike '*pendente*' }
                    $markedAgain = $bar.Current.Name
                    $toastAtMark = $toastTag.Current.Name
                    if ($toastAtMark -cne 'Desativado, alteração pendente') {
                        Write-Host "Perfil com a leitura a caminho, tentativa ${attempt}: a leitura do Windows chegou antes do perfil (seleção desfeita aos $discardedMs ms da abertura da tela, perfil marcado aos $markedMs ms, notificações em '$toastAtMark'). O caso não foi exercitado."
                        continue
                    }
                    # A leitura chega: as notificações aparecem ativadas, e o resto da seleção fica.
                    $landedMs = Wait-Name $toastTag $clock 30000 'leitura do Windows na linha das notificações' { param($text) $text -ceq 'Ativado' }
                    $after = $bar.Current.Name
                    $expected = if ($count -eq 2) { '1 alteração pendente' } else { "$($count - 1) alterações pendentes" }
                    Write-Host "Perfil com a leitura a caminho, tentativa ${attempt}: seleção desfeita aos $discardedMs ms da abertura da tela, perfil marcado aos $markedMs ms, leitura do Windows aos $landedMs ms. Barra com o perfil marcado: '$markedAgain'. Depois da leitura: '$after'."
                    if ($markedAgain -cne $marked) { throw "O perfil marcado de novo não deu a mesma barra da primeira vez: '$markedAgain' contra '$marked'." }
                    if ($after -cne $expected -or $mouseTag.Current.Name -cne 'Desativado, alteração pendente') {
                        throw "A leitura do Windows desfez o perfil marcado enquanto ela estava a caminho. Barra: '$after'; esperado '$expected'. Mouse: '$($mouseTag.Current.Name)'."
                    }
                    $exercised = $true
                    break
                }
                if (-not $exercised) { throw 'Em três tentativas a leitura do Windows chegou antes do perfil. O caso não foi exercitado.' }

                # Agora o interruptor. A leitura anterior chegou e nenhuma outra começou, então a abertura
                # da tela começa uma leitura nova. As notificações voltam por fora a desativadas, para a
                # chegada dela aparecer na linha, e a tela é aberta com o perfil ainda marcado.
                $title = $mouseSwitch.Current.Name
                $switch = $mouseSwitch.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                Set-ItemProperty $toastKey -Name NoToastApplicationNotification -Value 0 -Type DWord
                $clock.Restart()
                Invoke-Element $page
                $discardedMs = Wait-Name $bar $clock 5000 'seleção desfeita ao abrir a tela' { param($text) $text -clike '* ajustes ativos' }
                $switch.Toggle()
                $toggledMs = $clock.ElapsedMilliseconds
                $toastAtToggle = $toastTag.Current.Name
                if ($toastAtToggle -cne 'Ativado') {
                    throw "A leitura do Windows chegou antes do interruptor, acionado aos $toggledMs ms da abertura da tela. O caso não foi exercitado. Notificações: '$toastAtToggle'."
                }
                $landedMs = Wait-Name $toastTag $clock 30000 'leitura do Windows na linha das notificações' { param($text) $text -ceq 'Desativado' }
                Wait-Text 'StatusText' "${title}: ativado e confirmado pelo Windows." 20
                $shown = $switch.Current.ToggleState
                $tag = $mouseTag.Current.Name
                $mouse = (Get-ItemProperty $mouseKey).MouseSpeed
                $liveMouse = [Native.Win]::ReadMouse()
                $summary = $bar.Current.Name
                Write-Host "Interruptor com a leitura a caminho: seleção desfeita aos $discardedMs ms da abertura da tela, interruptor acionado aos $toggledMs ms, leitura do Windows aos $landedMs ms. Interruptor: $shown. Linha: '$tag'. MouseSpeed=$mouse. Mouse na sessão: $liveMouse. Barra: '$summary'."
                if ($shown -ne [System.Windows.Automation.ToggleState]::On -or $tag -cne 'Ativado' -or $mouse -ne '0' -or $liveMouse -ne '0,0,0') {
                    throw "O interruptor aplicado com a leitura a caminho não ficou como o Windows respondeu. Interruptor: $shown. Linha: '$tag'. MouseSpeed=$mouse. Mouse na sessão: $liveMouse."
                }
                if ($summary -cnotlike '* ajustes ativos') { throw "Depois do interruptor a barra não voltou ao resumo: '$summary'." }

                # Desfazer no próprio interruptor.
                $switch.Toggle()
                Wait-Text 'StatusText' "${title}: desativado e confirmado pelo Windows." 20
                Wait-Text 'Opt24MouseAccelerationTag' 'Desativado' 15
                $mouse = (Get-ItemProperty $mouseKey).MouseSpeed
                $liveMouse = [Native.Win]::ReadMouse()
                if ($mouse -ne '1') { throw "A tela diz que a aceleração do mouse voltou, e MouseSpeed está em '$mouse'." }
                if ($liveMouse -ne '6,10,1') { throw "A tela diz que a aceleração do mouse voltou, e a sessão do Windows usa $liveMouse." }
            }
            catch { Add-Failure 'otimizacoes-leitura-a-caminho' $_ }
        }
        finally {
            if ($toastCreated) { Remove-Item $toastCreated -Recurse -Force -ErrorAction SilentlyContinue }
            elseif ($null -ne $toastBefore) { Set-ItemProperty $toastKey -Name NoToastApplicationNotification -Value $toastBefore -Type DWord }
            elseif (Test-Path $toastKey) { Remove-ItemProperty $toastKey -Name NoToastApplicationNotification -ErrorAction SilentlyContinue }
            foreach ($name in 'MouseSpeed', 'MouseThreshold1', 'MouseThreshold2') { Set-ItemProperty $mouseKey -Name $name -Value $mouseBefore.$name }
            if (-not [Native.Win]::WriteMouse([int]$mouseBefore.MouseThreshold1, [int]$mouseBefore.MouseThreshold2, [int]$mouseBefore.MouseSpeed)) {
                Write-Host 'O Windows recusou devolver a aceleração do mouse à sessão; o Registro já tem o valor de antes.'
            }
        }
    }

    # Filtro de uma lista longa: o texto digitado precisa aparecer no campo e reduzir a lista.
    # A tela guarda a aba em que ficou, então a de aplicativos é reaberta antes de procurar o campo.
    try {
        Open-Step 'Debloat' 1200
        Open-Step '#DebloatAppsTabButton' 1200
        $filter = Find-Element ([System.Windows.Automation.AutomationElement]::NameProperty) 'Filtrar aplicativos'
        if (-not $filter) { throw 'Filtro de aplicativos não encontrado.' }
        $filter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('micro')
        Start-Sleep -Milliseconds 900
        Save-Capture '06d-debloat-filtro'
        $filter.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
    }
    catch { Add-Failure 'debloat-filtro' $_ }

    # Rede: o teste de conexão escreve o resultado na própria linha (quatro envios de até 2 s cada);
    # o fim da tela traz as ferramentas do Windows. Acionar o botão pela automação deixa o foco do
    # teclado nele, e o WPF rola a tela até o controle que recebe o foco: a tela já está rolada
    # quando o teste começa, e as três linhas de rolagem registram isso.
    try {
        Open-Step 'Rede' 2500
        Write-ScrollPosition 'NetworkScroll' 'ao abrir a tela'
        Open-Step '#NetworkPingButton' 500
        Write-ScrollPosition 'NetworkScroll' 'com o teste em andamento'
        Wait-Enabled '#NetworkPingButton' 30
        Write-ScrollPosition 'NetworkScroll' 'depois do teste'
        Scroll-ToEnd 'NetworkScroll'
        Save-Capture '07a-rede-teste'
    }
    catch { Add-Failure 'rede-teste' $_ }

    # Reparo: uma verificação longa mostra o andamento e aceita cancelar; uma correção curta escreve
    # o resultado na própria linha. Enquanto uma tarefa roda, os botões das outras ficam desligados.
    # O SFC precisa mostrar a porcentagem na linha: é a leitura por pseudoconsole funcionando no app.
    # Este é o primeiro uso do serviço de reparo do Windows neste trabalho do CI, então nada o atrasa.
    try {
        Open-Step 'Reparo' 2500
        Write-ServicingProcesses 'antes do SFC'
        Open-Step '#RepairSfcButton' 300
        Watch-Text 'RepairSfcStatusText' { param($text) $text -match '\d\s*%' } 120
        Write-ServicingProcesses 'com o SFC em andamento'
        if ((Read-Text 'RepairSfcStatusText') -notmatch '\d\s*%') { throw 'O SFC não mostrou a porcentagem na tela de Reparo em 120 s.' }
        Save-Capture '08a-reparo-andamento'
        $sfc = Find-Step '#RepairSfcButton'
        if ($sfc -and $sfc.Current.Name -like 'Cancelar*') { Invoke-Element $sfc }
        Wait-Enabled '#RepairSpoolerButton' 60
        Write-AppLog 'SFC encerrado' 1
        Save-Capture '08b-reparo-cancelado'
        Open-Step '#RepairSpoolerButton' 500
        Wait-Enabled '#RepairSfcButton' 150
    }
    catch { Add-Failure 'reparo' $_ }

    # Religar serviços: a frase da linha precisa bater com o que o Windows mostra depois.
    try {
        Open-Step 'Reparo' 1500
        Wait-Enabled '#RepairServicesButton' 150
        Write-GuardedServices 'antes de religar'
        Open-Step '#RepairServicesButton' 500
        Wait-Enabled '#RepairSfcButton' 200
        $servicesText = Read-Text 'RepairServicesStatusText'
        Write-Host "Religar serviços: $servicesText"
        Write-GuardedServices 'depois de religar'
        $stopped = @(Get-Service -Name $guardedServices -ErrorAction SilentlyContinue | Where-Object Status -ne 'Running' | ForEach-Object Name)
        if ($servicesText -notmatch 'rodando|não iniciou') { throw "A linha Religar serviços não chegou a um resultado: $servicesText" }
        if ($servicesText -notmatch 'não iniciou' -and $stopped.Count -gt 0) { throw "A tela diz que os serviços estão rodando, mas o Windows mostra parados: $($stopped -join ', ')." }
        if ($servicesText -match 'não iniciou' -and $stopped.Count -eq 0) { throw 'A tela diz que um serviço não iniciou, mas o Windows mostra todos rodando.' }
        Scroll-ToEnd 'RepairScroll'
        Save-Capture '08c-reparo-fim'
    }
    catch { Add-Failure 'reparo-servicos' $_ }

    # Diagnóstico: o relatório é gravado na pasta de dados do Aetheris e o caminho aparece na linha.
    try {
        Open-Step 'Diagnóstico' 2500
        Open-Step '#DiagExportButton' 500
        Wait-Enabled '#DiagExportButton' 60
        Save-Capture '09a-diagnostico-relatorio'
        $report = Get-ChildItem (Join-Path $env:LOCALAPPDATA 'DlrowOptimizer\reports') -Filter 'diagnostic-*.txt' -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime | Select-Object -Last 1
        if ($report) {
            Write-Host "Relatório exportado: $($report.FullName)"
            Get-Content $report.FullName -Encoding UTF8 | Select-Object -First 90 | ForEach-Object { Write-Host "  | $_" }
            # O atraso dos menus do relatório vem da mesma leitura do seletor de Personalização.
            # Sem o valor no Registro, vale o padrão do Windows, 400 ms.
            $delayInRegistry = (Get-ItemProperty 'HKCU:\Control Panel\Desktop').MenuShowDelay
            $delayExpected = if ($null -eq $delayInRegistry) { '400 ms' } else { "$delayInRegistry ms" }
            $delayLine = Get-Content $report.FullName -Encoding UTF8 | Where-Object { $_ -like '* Atraso dos menus' } | Select-Object -First 1
            if (-not $delayLine) { throw 'O relatório não traz a linha do atraso dos menus.' }
            if ($delayLine.Trim() -notlike "$delayExpected *") { throw "O relatório diz '$($delayLine.Trim())' e o Registro tem MenuShowDelay='$delayInRegistry'." }
        }
        else { Write-Host 'Aviso: nenhum relatório de diagnóstico foi encontrado na pasta de dados.' }
    }
    catch { Add-Failure 'diagnostico-relatorio' $_ }

    # Engenharia Pro: o interruptor liga e desliga o acompanhamento de jogos, e a lista de MSI
    # vem do WMI, então demora um pouco mais que a tela para aparecer. Se o teste parar no meio, o
    # acompanhamento é desligado e o plano de energia de antes volta.
    $planBefore = Get-ActivePowerPlan
    $watcherOn = $false
    try {
        Open-Step 'Engenharia Pro' 3500
        $watcher = Find-Step '#ProWatcherToggle'
        if (-not $watcher) { throw 'Interruptor do acompanhamento de jogos não encontrado.' }
        $watched = $null
        if ($games) {
            # Com um jogo aberto, o acompanhamento ativa o plano Alto desempenho e devolve o anterior quando o jogo fecha.
            Stop-StandIn
            $watched = Start-Process -FilePath $games.StandIn -PassThru
        }
        $watcherOn = $true
        $watcher.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
        Wait-Text 'ProWatcherState' 'Ativado' 15
        Watch-Text 'ProWatcherGameText' { param($text) $text -ne 'Acompanhamento desligado' } 15
        if ($watched) {
            Wait-Text 'ProWatcherGameText' "Counter-Strike 2, processo $($watched.Id)"
            $planDuring = Get-ActivePowerPlan
            Write-Host "Acompanhamento: $(Read-Text 'StatusText') Plano antes: $planBefore. Plano com o jogo aberto: $planDuring."
            $highPerformance = '8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c'
            $refused = [bool](Find-Element ([System.Windows.Automation.AutomationElement]::AutomationIdProperty) 'ProWatcherNoticeText')
            if ($refused -eq ($planDuring -eq $highPerformance)) {
                throw "A tela e o Windows discordam sobre o plano de energia: aviso de recusa na tela = $refused, plano ativo = $planDuring."
            }
        }
        Save-Capture '04a-engenharia-pro-acompanhando'
        if ($watched) {
            Stop-Process -Id $watched.Id -Force
            Wait-Text 'ProWatcherGameText' 'Nenhum jogo da lista aberto'
            $planAfter = Get-ActivePowerPlan
            Write-Host "Acompanhamento: $(Read-Text 'StatusText') Plano depois de o jogo fechar: $planAfter."
            if ($planAfter -ne $planBefore) { throw "O plano de energia anterior não voltou quando o jogo fechou: era $planBefore, ficou $planAfter." }
        }
        $watcher.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
        Wait-Text 'ProWatcherState' 'Desativado' 15
        $watcherOn = $false
        Scroll-ToEnd 'ProEngineeringScroll'
        Save-Capture '04b-engenharia-pro-fim'
    }
    catch { Add-Failure 'engenharia-pro' $_ }
    finally {
        Stop-StandIn
        if ($watcherOn) {
            try {
                if ((Read-Text 'ProWatcherState') -ceq 'Ativado') {
                    $watcher.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Toggle()
                    Watch-Text 'ProWatcherState' { param($text) $text -eq 'Desativado' } 15
                }
            }
            catch { Write-Host "Aviso: o acompanhamento de jogos não foi desligado: $($_.Exception.Message)" }
        }
        if ($planBefore -and (Get-ActivePowerPlan) -ne $planBefore) { powercfg /setactive $planBefore }
    }

    # Atalho da Engenharia Pro para a aba Energia: a lista de planos precisa ser a daquele momento.
    # O plano ativo é trocado por fora antes do atalho; uma lista lida antes ofereceria o plano que
    # já está em uso e não ofereceria o anterior.
    $planBeforeShortcut = Get-ActivePowerPlan
    try {
        $plans = @(Get-PowerPlans)
        $inUse = $plans | Where-Object Active | Select-Object -First 1
        $other = $plans | Where-Object { -not $_.Active } | Select-Object -First 1
        if (-not $inUse -or -not $other) {
            Write-Host "Atalho para a aba Energia: o Windows listou $($plans.Count) plano(s) de energia; sem um segundo plano não há troca para conferir."
        }
        else {
            Open-Step 'Engenharia Pro' 1500
            powercfg /setactive $other.Guid
            if ((Get-ActivePowerPlan) -ne $other.Guid) { throw "O Windows não ativou o plano '$($other.Name)' para o teste." }
            Open-Step 'Escolher o plano de energia' 1500
            $deadline = (Get-Date).AddSeconds(15)
            do {
                Start-Sleep -Milliseconds 300
                $offersPrevious = [bool](Find-Step "Usar o plano $($inUse.Name)")
                $offersCurrent = [bool](Find-Step "Usar o plano $($other.Name)")
                $fresh = $offersPrevious -and -not $offersCurrent
            } while (-not $fresh -and (Get-Date) -lt $deadline)
            Write-Host "Atalho para a aba Energia: plano trocado por fora de '$($inUse.Name)' para '$($other.Name)'. A tela oferece o anterior: $offersPrevious. Oferece o que está em uso: $offersCurrent."
            if (-not $fresh) { throw "O atalho abriu a aba Energia sem reler os planos: o Windows está em '$($other.Name)', e a tela ainda trata '$($inUse.Name)' como o plano em uso." }
            Save-Capture '04c-engenharia-pro-atalho-energia'
        }
    }
    catch { Add-Failure 'engenharia-pro-atalho' $_ }
    finally {
        if ($planBeforeShortcut) { powercfg /setactive $planBeforeShortcut }
    }

    # Pós-formatação: o fim da lista e a janela que confirma as etapas, fechada sem aplicar nada.
    try {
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
    }
    catch { Add-Failure 'pos-formatacao' $_ }

    # Perfil e ajustes: o interruptor de abrir com o Windows cria uma tarefa agendada. O registro
    # mostra o que o Agendador guardou, e a tarefa é removida em seguida pelo mesmo interruptor.
    # Se o teste parar no meio, a tarefa sai pelo Agendador.
    $logonToggled = $false
    try {
        Open-Step 'Perfil e ajustes' 2500
        Watch-Text 'SettingsLogonState' { param($text) $text -in 'Ativado', 'Desativado' } 40
        $logon = Find-Step '#SettingsLogonToggle'
        if (-not $logon) { throw 'Interruptor de abrir com o Windows não encontrado.' }
        $logonToggled = $true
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
        Scroll-ToEnd 'SettingsScroll'
        Save-Capture '11b-ajustes-fim'
    }
    catch { Add-Failure 'ajustes' $_ }
    finally {
        if ($logonToggled) { cmd /c 'schtasks /Delete /TN "Aetheris - Abrir ao entrar" /F >nul 2>&1' }
    }

    # Teclado: o interruptor se desliga enquanto o Agendador de Tarefas trabalha, e o WPF tira o
    # foco de um controle desligado. Quem usa o teclado precisa continuar no interruptor quando ele
    # volta. A barra de espaço de verdade liga e desliga "abrir com o Windows"; se o teste parar no
    # meio, a tarefa sai pelo Agendador.
    $logonPressed = $false
    try {
        Open-Step 'Perfil e ajustes' 2500
        Watch-Text 'SettingsLogonState' { param($text) $text -in 'Ativado', 'Desativado' } 40
        $logon = Find-Step '#SettingsLogonToggle'
        if (-not $logon) { throw 'Interruptor de abrir com o Windows não encontrado.' }
        $logonState = Read-Text 'SettingsLogonState'
        if ($logonState -cne 'Desativado') { throw "O teste parte do interruptor desligado, e ele está em '$logonState'." }
        Set-AppForeground
        $logon.SetFocus()
        Start-Sleep -Milliseconds 400
        if (-not $logon.Current.HasKeyboardFocus) { throw "O interruptor não recebeu o foco do teclado. Foco: $(Get-FocusName). Na frente: $(Get-FrontName)." }
        foreach ($state in 'Ativado', 'Desativado') {
            $logonPressed = $true
            Send-Key 0x20
            Wait-Text 'SettingsLogonState' $state 60
            # O foco volta junto com o interruptor; a espera cobre só o intervalo entre as leituras.
            $deadline = (Get-Date).AddSeconds(5)
            do {
                Start-Sleep -Milliseconds 200
                $kept = $logon.Current.HasKeyboardFocus
            } while (-not $kept -and (Get-Date) -lt $deadline)
            Write-Host "Teclado: barra de espaço, interruptor em $state. Foco: $(Get-FocusName)."
            if (-not $kept) { throw "Depois da barra de espaço o interruptor ficou em $state e o foco do teclado não voltou para ele. Foco: $(Get-FocusName)." }
        }
    }
    catch { Add-Failure 'teclado' $_ }
    finally {
        if ($logonPressed) { cmd /c 'schtasks /Delete /TN "Aetheris - Abrir ao entrar" /F >nul 2>&1' }
    }

    # Barra lateral expandida: o ponteiro sobre o trilho abre os rótulos.
    try {
        Open-Step 'Início' 600
        $bounds = $window.Current.BoundingRectangle
        [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point ([int]($bounds.X + 44)), ([int]($bounds.Y + 240))
        Start-Sleep -Milliseconds 1500
        Save-Capture '12-barra-lateral-aberta'

        # Busca do topo: o texto digitado abre a lista; seta para baixo e Enter abrem o segundo
        # resultado, que para "memoria" é a linha Memória da tela Diagnóstico.
        [System.Windows.Forms.Cursor]::Position = New-Object System.Drawing.Point ([int]($bounds.X + 700)), ([int]($bounds.Y + 420))
        Start-Sleep -Milliseconds 700
        $search = Find-Element ([System.Windows.Automation.AutomationElement]::NameProperty) 'Pesquisar no painel'
        if (-not $search) { throw 'Campo de busca não encontrado.' }
        Set-AppForeground
        $search.SetFocus()
        $typed = $search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        # A lista abre logo abaixo do campo. A área dela é lida antes e depois do texto, para
        # registrar quando a lista começa a aparecer e quando para de mudar. A captura espera por isso.
        # Só conta a mudança que vem depois de a lista existir para a automação: até lá, cada
        # leitura vira a referência, porque a luz do alto da janela também muda essa área quando a
        # carga do processador muda muito.
        $box = $search.Current.BoundingRectangle
        $listArea = New-Object System.Drawing.Rectangle ([int]$box.Left), ([int]$box.Bottom + 14), 416, 64
        $before = @(Get-ScreenSample $listArea)
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        $typed.SetValue('memoria')
        $typedMs = $clock.ElapsedMilliseconds
        $appearedMs = $null
        $steadyMs = $null
        $previous = $before
        $unchanged = 0
        $listOpen = $false
        do {
            Start-Sleep -Milliseconds 30
            $sample = @(Get-ScreenSample $listArea)
            $at = $clock.ElapsedMilliseconds
            if ($null -eq $appearedMs) {
                if (-not $listOpen) {
                    # A leitura foi feita antes desta busca; sem a lista agora, ela não tinha a lista.
                    $listOpen = $null -ne (Find-Step '#SearchResultsList')
                    if (-not $listOpen) { $before = $sample }
                }
                elseif (Test-SampleChanged $before $sample 8) { $appearedMs = $at }
            }
            elseif (Test-SampleChanged $previous $sample 2) { $unchanged = 0 }
            else {
                if ($unchanged -eq 0) { $since = $at }
                $unchanged++
                if ($unchanged -ge 3) { $steadyMs = $since }
            }
            $previous = $sample
        } while ($null -eq $steadyMs -and $clock.ElapsedMilliseconds -lt 5000)
        if (-not $listOpen) { Write-Host "Aviso: a lista da busca não apareceu para a automação em 5 s. O texto entrou no campo em $typedMs ms." }
        elseif ($null -eq $steadyMs) { Write-Host "Aviso: a lista da busca não foi vista parada em 5 s. O texto entrou no campo em $typedMs ms; primeira mudança na tela aos '$appearedMs' ms." }
        else { Write-Host "Busca: o texto entrou no campo em $typedMs ms; a lista começou a aparecer na tela aos $appearedMs ms e parou de mudar aos $steadyMs ms." }
        Save-Capture '13-busca'
        Send-Key 0x28 -Extended
        Send-Key 0x0D
        # Abrir um resultado limpa o campo e troca de tela; o botão de exportar só existe em Diagnóstico.
        $deadline = (Get-Date).AddSeconds(6)
        do {
            Start-Sleep -Milliseconds 300
            $opened = $typed.Current.Value -eq '' -and (Find-Step '#DiagExportButton')
        } while (-not $opened -and (Get-Date) -lt $deadline)
        if (-not $opened) {
            throw "Seta para baixo e Enter não abriram a linha Memória de Diagnóstico. Campo de busca: '$($typed.Current.Value)'. Na frente: $(Get-FrontName)."
        }
        Start-Sleep -Milliseconds 400
        Save-Capture '13a-busca-destino'
    }
    catch { Add-Failure 'barra-lateral-e-busca' $_ }

    # Busca até uma aba: "energia" tem a aba Energia de Otimizações como primeiro resultado, e o
    # Enter precisa abrir a tela já nela, com os planos lidos do Windows.
    try {
        $search = Find-Element ([System.Windows.Automation.AutomationElement]::NameProperty) 'Pesquisar no painel'
        if (-not $search) { throw 'Campo de busca não encontrado.' }
        Set-AppForeground
        $search.SetFocus()
        $typed = $search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        $typed.SetValue('energia')
        Start-Sleep -Milliseconds 1200
        Send-Key 0x0D
        # O botão de atualizar os planos só existe na aba Energia; "Em uso" marca o plano ativo na lista lida.
        $deadline = (Get-Date).AddSeconds(15)
        do {
            Start-Sleep -Milliseconds 300
            $onTab = $typed.Current.Value -eq '' -and [bool](Find-Step 'Atualizar planos de energia')
            $loaded = $onTab -and [bool](Find-Element ([System.Windows.Automation.AutomationElement]::NameProperty) 'Em uso')
        } while (-not $loaded -and (Get-Date) -lt $deadline)
        if (-not $onTab) { throw "O Enter em 'energia' não abriu a aba Energia de Otimizações. Campo de busca: '$($typed.Current.Value)'. Na frente: $(Get-FrontName)." }
        if (-not $loaded) { throw 'A busca abriu a aba Energia, e a lista de planos não mostrou o plano em uso.' }
        # O foco do teclado fica na aba que a busca abriu: é dela que o Tab e as setas continuam.
        $tab = Find-Step 'Energia'
        $deadline = (Get-Date).AddSeconds(5)
        do {
            Start-Sleep -Milliseconds 200
            $tabFocused = $tab -and $tab.Current.HasKeyboardFocus
        } while (-not $tabFocused -and (Get-Date) -lt $deadline)
        Write-Host "Busca até uma aba: foco do teclado em $(Get-FocusName)."
        if (-not $tabFocused) { throw "A busca abriu a aba Energia, e o foco do teclado não ficou no botão dela. Foco: $(Get-FocusName)." }
        Save-Capture '13b-busca-aba'
    }
    catch { Add-Failure 'busca-aba' $_ }

    # Parado de novo na tela inicial, agora com todas as telas já visitadas, e depois minimizado,
    # que é como o Aetheris fica enquanto a pessoa joga. Só mede.
    try {
        Open-Step 'Início' 3000
        Measure-IdleCpu 'na tela inicial, depois de percorrer as telas'
        $visual = $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
        $visual.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Minimized)
        Start-Sleep -Seconds 2
        Measure-IdleCpu 'com a janela minimizada'
        $visual.SetWindowVisualState([System.Windows.Automation.WindowVisualState]::Normal)
    }
    catch { Write-Host "Aviso: a medição do Aetheris parado não terminou: $($_.Exception.Message)" }

    # A consulta ao Agendador falha de propósito no caminho normal. Sem zerar o código, o passo
    # do CI terminaria com ele mesmo quando tudo deu certo.
    $global:LASTEXITCODE = 0
    if ($failures.Count -gt 0) {
        throw "Seções do roteiro com falha ($($failures.Count)):`n - $($failures -join "`n - ")"
    }
}
finally {
    if (-not $process.HasExited) { $process.Kill() }
    Remove-StagedGames
}
