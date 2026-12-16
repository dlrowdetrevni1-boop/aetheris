using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using DlrowOptimizer;

static void Fail(string message) => throw new InvalidOperationException(message);

var bridge = Type.GetType("DlrowOptimizer.NativeCoreBridge, Aetheris", throwOnError: true)!;
var availableProperty = bridge.GetProperty("IsAvailable", BindingFlags.Public | BindingFlags.Static)
    ?? throw new MissingMemberException(bridge.FullName, "IsAvailable");
if (availableProperty.GetValue(null) is not true)
    Fail("NativeCoreBridge.IsAvailable retornou false; a DLL não carregou ou a ABI diverge.");
Console.WriteLine("PASS C# bridge loaded native DLL and validated ABI 1.0.");

static ITuple InvokeTuple(Type type, string methodName, params object?[]? args)
{
    var method = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Static)
        ?? throw new MissingMethodException(type.FullName, methodName);
    return method.Invoke(null, args) as ITuple
        ?? throw new InvalidOperationException($"{methodName} não retornou uma tupla.");
}

var timer = InvokeTuple(bridge, "QueryTimerResolution");
if (timer[0] is not true)
    Fail($"NativeCoreBridge.QueryTimerResolution falhou: {timer[1]}");
var minMs = Convert.ToDouble(timer[2]);
var maxMs = Convert.ToDouble(timer[3]);
var currentMs = Convert.ToDouble(timer[4]);
// O Windows informa a resolução medida, que em hardware real fica um pouco fora
// dos limites nominais (ex.: 0,4988 ms com mínimo 0,5 ms). Tolerância de 1%.
if (minMs <= 0 || maxMs < minMs || currentMs < minMs * 0.99 || currentMs > maxMs * 1.01)
    Fail($"Intervalo de timer inválido: min={minMs}, max={maxMs}, current={currentMs}");
Console.WriteLine($"PASS C# timer P/Invoke: min={minMs:F4} ms, max={maxMs:F4} ms, current={currentMs:F4} ms.");

var power = InvokeTuple(bridge, "GetActivePowerScheme");
if (power[0] is not true || power[2] is not string powerGuid || !Guid.TryParse(powerGuid, out _))
    Fail($"NativeCoreBridge.GetActivePowerScheme falhou: {power[1]}");
Console.WriteLine($"PASS C# power-scheme P/Invoke: {powerGuid}.");

var service = InvokeTuple(bridge, "QueryService", "EventLog");
if (service[0] is not true)
    Fail($"NativeCoreBridge.QueryService(EventLog) falhou: {service[1]}");
Console.WriteLine($"PASS C# service P/Invoke: EventLog startType={service[2]}, state={service[3]}.");

var customizationOptions = CustomizationController.PrivacyOptions
    .Concat(CustomizationController.TweaksOptions)
    .Concat(CustomizationController.PersonalizationOptions)
    .ToArray();
var customizationStatuses = await new CustomizationController().ReadAsync(customizationOptions);
if (customizationStatuses.Count != customizationOptions.Length)
    Fail($"CustomizationController retornou {customizationStatuses.Count}/{customizationOptions.Length} estados.");
if (customizationStatuses.Select(status => status.Key).Distinct(StringComparer.OrdinalIgnoreCase).Count() != customizationStatuses.Count)
    Fail("CustomizationController retornou chaves duplicadas.");
foreach (var status in customizationStatuses)
{
    if (string.IsNullOrWhiteSpace(status.Key) || string.IsNullOrWhiteSpace(status.Detail))
        Fail($"Estado de personalização incompleto: {status.Key}.");
    Console.WriteLine($"READ customization {status.Key}: available={status.Available}, enabled={status.Enabled}.");
}
Console.WriteLine($"PASS read-only customization status scan: {customizationStatuses.Count} options.");

var optimizationStatuses = await new OptimizationController().GetAllOptimizationStatusAsync();
if (optimizationStatuses.Count != OptimizationController.OptionKeys.Count)
    Fail($"OptimizationController retornou {optimizationStatuses.Count}/{OptimizationController.OptionKeys.Count} estados.");
if (!OptimizationController.OptionKeys.All(key => optimizationStatuses.Any(status => status.OptionKey.Equals(key, StringComparison.OrdinalIgnoreCase))))
    Fail("OptimizationController não retornou todas as chaves registradas.");
foreach (var status in optimizationStatuses)
{
    if (string.IsNullOrWhiteSpace(status.OptionKey) || string.IsNullOrWhiteSpace(status.Detail))
        Fail($"Estado de otimização incompleto: {status.OptionKey}.");
    Console.WriteLine($"READ optimization {status.OptionKey}: available={status.Available}, enabled={status.Enabled}.");
}
Console.WriteLine($"PASS read-only optimization status scan: {optimizationStatuses.Count} options.");

var storageStatus = StorageService.Instance.GetFastStorageStatus();
if (string.IsNullOrWhiteSpace(storageStatus.Details))
    Fail("StorageService não retornou detalhes do estado de armazenamento.");
var drives = StorageService.Instance.GetSystemDrives();
if (drives.Any(drive => drive.TotalBytes <= 0 || drive.FreeBytes < 0 || drive.FreeBytes > drive.TotalBytes || drive.UsedPercentage is < 0 or > 100))
    Fail("StorageService retornou métricas inválidas para uma unidade.");
Console.WriteLine($"PASS read-only storage scan: {drives.Count} unidade(s) com métricas válidas.");

var powerPlans = await new PowerPlanService().ReadPlansAsync();
if (powerPlans.Count == 0)
    Fail("PowerPlanService não conseguiu interpretar nenhum plano de energia do Windows.");
if (powerPlans.Count(plan => plan.IsActive) != 1)
    Fail($"PowerPlanService deveria identificar exatamente um plano ativo; encontrou {powerPlans.Count(plan => plan.IsActive)}.");
if (powerPlans.Any(plan => !Guid.TryParse(plan.Guid, out _)))
    Fail("PowerPlanService retornou um GUID inválido.");
Console.WriteLine($"PASS localized power-plan scan: {powerPlans.Count} planos; ativo={powerPlans.Single(plan => plan.IsActive).Name}.");

var activePowerOutput = ProcessRunner.RunCommand("powercfg.exe", "/getactivescheme", timeoutMs: 3000);
var activePowerGuid = activePowerOutput.Combined.Split(' ', StringSplitOptions.RemoveEmptyEntries)
    .Select(token => token.Trim('{', '}', ':'))
    .FirstOrDefault(token => Guid.TryParse(token, out _));
var managedUltimatePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DlrowOptimizer", "managed-ultimate-power-plan.txt");
var managedUltimateGuid = File.Exists(managedUltimatePath) ? File.ReadAllText(managedUltimatePath).Trim() : null;
var expectedUltimate = activePowerGuid?.Equals("e9a42b02-d5df-448d-aa00-03f14749eb61", StringComparison.OrdinalIgnoreCase) == true
    || (!string.IsNullOrWhiteSpace(managedUltimateGuid) && activePowerGuid?.Equals(managedUltimateGuid, StringComparison.OrdinalIgnoreCase) == true)
    || activePowerOutput.Combined.Contains("Ultimate Performance", StringComparison.OrdinalIgnoreCase);
var advancedHardwareState = await new AdvancedHardwareService().ReadAsync();
if (advancedHardwareState.UltimatePerformance != expectedUltimate)
    Fail("AdvancedHardwareService identificou incorretamente o plano Ultimate Performance.");
Console.WriteLine($"PASS advanced hardware status: UltimatePerformance={advancedHardwareState.UltimatePerformance}.");

var memoryState = await new MemoryService().ReadStateAsync();
if (memoryState is null) Fail("MemoryService não retornou estado.");
var networkState = await new NetworkService().ReadStateAsync();
if (networkState is null) Fail("NetworkService não retornou estado.");
var dnsState = networkState!.Dns;
if (dnsState.Adapter is null && dnsState.Servers.Count > 0) Fail("NetworkService listou servidores DNS sem adaptador.");
if (dnsState.Profile is not null && !NetworkService.DnsProfiles.Contains(dnsState.Profile)) Fail("NetworkService associou o DNS a um perfil que não oferece.");
Console.WriteLine($"PASS network state: autotuning-normal={networkState.AutoTuningNormal}, ecn={networkState.EcnEnabled}, dns-adapter={(dnsState.Adapter is null ? "none" : "found")}, dns-servers={dnsState.Servers.Count}, dns-manual={dnsState.Manual?.ToString() ?? "unknown"}, dns-profile={dnsState.Profile?.Name ?? "none"}.");
var networkAdvancedState = await new NetworkService().ReadAdvancedStateAsync();
if (networkAdvancedState is null) Fail("NetworkService não retornou estado avançado.");
var gpuState = await new GpuOptimizationService().ReadStateAsync();
if (gpuState is null) Fail("GpuOptimizationService não retornou estado.");
var hardwareProfile = await new HardwareDetector().DetectAsync();
if (hardwareProfile is null) Fail("HardwareDetector não retornou perfil.");
Console.WriteLine("PASS read-only memory, network, GPU and hardware-detection scans.");

var startupItems = await new StartupService().ReadAsync();
if (startupItems.Any(item => string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Name)))
    Fail("StartupService retornou entradas incompletas.");
var serviceItems = await new WindowsServiceService().ReadAsync();
if (serviceItems.Count == 0 || serviceItems.Any(item => string.IsNullOrWhiteSpace(item.ServiceName)))
    Fail("WindowsServiceService retornou uma lista vazia ou entradas inválidas.");
var installedPrograms = await new InstalledProgramService().ReadAsync();
if (installedPrograms.Any(item => string.IsNullOrWhiteSpace(item.Id) || string.IsNullOrWhiteSpace(item.Name)))
    Fail("InstalledProgramService retornou entradas incompletas.");
var windowsApps = await new WindowsAppsService().ReadStateAsync();
if (windowsApps.Count == 0 || windowsApps.Any(item => string.IsNullOrWhiteSpace(item.Id)))
    Fail("WindowsAppsService retornou uma lista vazia ou entradas inválidas.");
var games = await new GameLibraryService().ScanAsync();
if (games.Count != GameCatalog.Library.Count || games.Any(item => string.IsNullOrWhiteSpace(item.Game.Id)))
    Fail("GameLibraryService não devolveu um resultado para cada jogo do catálogo.");
Console.WriteLine($"PASS startup/services/apps/games scans: startup={startupItems.Count}, services={serviceItems.Count}, programs={installedPrograms.Count}, appx={windowsApps.Count}, games={games.Count}.");

var neverDisableServices = new[] { "PcaSvc", "DPS", "DiagTrack", "SysMain", "Sysmon" };
foreach (var serviceName in neverDisableServices)
{
    if (!SystemSafeguard.IsNeverDisableService(serviceName))
        Fail($"SystemSafeguard não protege o serviço {serviceName}.");
    var blocked = false;
    try { SystemSafeguard.EnsureServiceDisableAllowed(serviceName); }
    catch (InvalidOperationException) { blocked = true; }
    if (!blocked) Fail($"SystemSafeguard permitiu desativar o serviço protegido {serviceName}.");
}
Console.WriteLine("PASS service safety policy: PcaSvc, DPS, DiagTrack, SysMain e Sysmon protegidos contra desativação.");

const string priorityControlPath = @"SYSTEM\CurrentControlSet\Control\PriorityControl";
if (SystemSafeguard.IsProtectedRegistryPath(priorityControlPath, "Win32PrioritySeparation"))
    Fail("SystemSafeguard bloqueou Win32PrioritySeparation, o único valor liberado em PriorityControl.");
if (!SystemSafeguard.IsProtectedRegistryPath(priorityControlPath))
    Fail("SystemSafeguard liberou a chave PriorityControl sem nome de valor.");
if (!SystemSafeguard.IsProtectedRegistryPath(priorityControlPath, "IRQ8Priority"))
    Fail("SystemSafeguard liberou IRQ8Priority em PriorityControl.");
if (!SystemSafeguard.IsProtectedRegistryPath(priorityControlPath + @"\Sub", "Win32PrioritySeparation"))
    Fail("SystemSafeguard liberou Win32PrioritySeparation numa subchave de PriorityControl.");
Console.WriteLine("PASS registry safety policy: em PriorityControl só Win32PrioritySeparation pode ser gravado.");

var protectedSysMainToggle = await new OptimizationController().ApplyOptimization("SysMain", true);
if (protectedSysMainToggle.Success)
    Fail("OptimizationController declarou sucesso ao solicitar desativação do SysMain.");
var protectedDiagnosticsToggle = await new OptimizationController().ApplyOptimization("DiagnosticServices", true);
if (protectedDiagnosticsToggle.Success)
    Fail("OptimizationController declarou sucesso ao solicitar desativação do DiagTrack.");
var protectedTelemetryToggle = await new CustomizationController().ApplyAsync("WindowsTelemetry", true);
if (protectedTelemetryToggle.Success)
    Fail("CustomizationController declarou sucesso ao solicitar desativação do DiagTrack.");
var protectedMemoryAction = await new MemoryService().SetSysMainAsync(true);
if (protectedMemoryAction.Success)
    Fail("MemoryService declarou sucesso ao solicitar desativação do SysMain.");
var protectedServiceItem = new WindowsServiceItem
{
    Id = "service:SysMain",
    Name = "SysMain",
    ServiceName = "SysMain",
    StartupType = "Auto",
    ServiceState = "Running",
    Enabled = true,
    CanManage = true,
    RequiresAdministrator = true
};
var protectedServiceAction = await new WindowsServiceService().SetEnabledAsync(protectedServiceItem, false);
if (protectedServiceAction.Success)
    Fail("WindowsServiceService declarou sucesso ao solicitar desativação do SysMain.");
Console.WriteLine("PASS protected-action tests: cinco caminhos de operação bloqueiam as desativações sem tocar nos serviços.");

var cleanupService = new CleanupService();
var directEventLogCleanup = await cleanupService.ClearEventLogsAsync();
if (directEventLogCleanup.Success || !directEventLogCleanup.Message.Contains("preservados", StringComparison.OrdinalIgnoreCase))
    Fail("CleanupService não bloqueou a limpeza global de logs de auditoria.");
var dispatchedEventLogCleanup = await cleanupService.CleanAsync(CleanupTarget.EventLogs);
if (dispatchedEventLogCleanup.Success || !dispatchedEventLogCleanup.Message.Contains("preservados", StringComparison.OrdinalIgnoreCase))
    Fail("CleanupService.CleanAsync não bloqueou a limpeza global de logs de auditoria.");
var directUnconfirmedRecycleBin = await cleanupService.ClearRecycleBinAsync();
if (directUnconfirmedRecycleBin.Success || !directUnconfirmedRecycleBin.Message.Contains("confirmação", StringComparison.OrdinalIgnoreCase))
    Fail("ClearRecycleBinAsync não exigiu confirmação explícita.");
var dispatchedUnconfirmedRecycleBin = await cleanupService.CleanAsync(CleanupTarget.RecycleBin);
if (dispatchedUnconfirmedRecycleBin.Success || !dispatchedUnconfirmedRecycleBin.Message.Contains("confirmação", StringComparison.OrdinalIgnoreCase))
    Fail("CleanupService.CleanAsync não exigiu confirmação explícita para a Lixeira.");
Console.WriteLine("PASS cleanup safety: logs de auditoria bloqueados e Lixeira bloqueada sem confirmação; nenhuma limpeza executada.");

Console.WriteLine("All native, managed bridge, optimization/customization, cleanup safety, storage, power-plan and read-only module smoke tests passed. Nenhuma configuração do Windows foi alterada.");
