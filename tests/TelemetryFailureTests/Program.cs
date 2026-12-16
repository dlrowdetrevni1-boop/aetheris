using System.Diagnostics;
using DlrowOptimizer;
var passed=0; var failed=0;
void Check(string name, Action test){try{test();Console.WriteLine($"PASS: {name}");passed++;}catch(Exception ex){Console.WriteLine($"FAIL: {name} — {ex.Message}");failed++;}}
Check("CPU ausente não fabrica 0% na primeira amostra",()=>{using var s=new SystemTelemetryService((_,_,_)=>null);Assert(s.Read().CpuUsage is null,"CPU deveria ser n/d");});
Check("Falha na atividade do disco preserva CPU e throughput",()=>{using var s=new SystemTelemetryService((c,n,_)=>{if(c=="Processor Information"||c=="Processor")return new Fake(22);if(n=="% Disk Time")throw new Exception();if(n.Contains("Bytes/sec"))return new Fake(1024);return null;});var x=s.Read();Assert(x.CpuUsage==22,"CPU indisponível");Assert(x.DiskActiveTime is null,"Atividade deveria ser n/d");Assert(x.DiskReadWriteMBps is not null,"Throughput deveria estar disponível");});
Check("Exceção em NextValue não derruba outras métricas",()=>{using var s=new SystemTelemetryService((c,n,_)=>{if(c=="Processor Information"||c=="Processor")return new Fake(35);if(n=="% Disk Time")return new Fake(throwAfterFirst:true);if(n=="Disk Read Bytes/sec")return new Fake(2048);if(n=="Disk Write Bytes/sec")return new Fake(1024);return null;});var x=s.Read();Assert(x.CpuUsage==35,"CPU deveria continuar disponível");Assert(x.DiskActiveTime is null,"Atividade deveria ser n/d");Assert(x.DiskReadWriteMBps is not null,"Throughput deveria continuar disponível");});
Check("Falha em um contador de throughput não vira 0 MB/s",()=>{using var s=new SystemTelemetryService((c,n,_)=>{if(c=="Processor Information"||c=="Processor")return new Fake(10);if(n=="% Disk Time")return new Fake(18);if(n=="Disk Read Bytes/sec")return new Fake(4096);if(n=="Disk Write Bytes/sec")throw new Exception();return null;});var x=s.Read();Assert(x.DiskActiveTime==18,"Atividade deveria continuar disponível");Assert(x.DiskReadWriteMBps is null,"Throughput parcial deve ser n/d");});
Check("CPU acima de 100% é limitada",()=>{using var s=new SystemTelemetryService((c,_,_)=>c=="Processor Information"||c=="Processor"?new Fake(145):null);Assert(s.Read().CpuUsage==100,"CPU deveria ser limitada a 100");});
// Uma consulta PDH com curinga precisa ver as instâncias criadas depois dela: é assim que um jogo
// aberto com o Aetheris já na tela entra na leitura da placa de vídeo. O curinga fica no fim do nome,
// como em *engtype_3D, e o processo é um ping aberto só depois da primeira coleta.
Check("PDH: o curinga no fim do nome pega um processo aberto depois da consulta",()=>{
    using var counter=PdhWildcardCounter.Open(@"\Process(*ing)\ID Process",out var status)??throw new InvalidOperationException($"o Windows recusou a consulta (0x{status:X8})");
    var before=counter.Collect(out status)??throw new InvalidOperationException($"a primeira coleta falhou (0x{status:X8})");
    Console.WriteLine($"  Antes do ping: {before.Count} processo(s) terminados em \"ing\" (0x{status:X8}).");
    Assert(before.All(x=>!x.Instance.Equals("ping",StringComparison.OrdinalIgnoreCase)),"já havia um ping aberto, e o teste não provaria nada");
    using var ping=Process.Start(new ProcessStartInfo("ping","-n 30 127.0.0.1"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})??throw new InvalidOperationException("o ping não abriu");
    try{
        PdhInstanceValue? found=null;
        for(var attempt=0;attempt<10&&found is null;attempt++){
            Thread.Sleep(300);
            var after=counter.Collect(out status)??throw new InvalidOperationException($"a coleta falhou (0x{status:X8})");
            foreach(var item in after)if(item.Instance.Equals("ping",StringComparison.OrdinalIgnoreCase))found=item;
        }
        Assert(found is not null,"o ping aberto depois da consulta não apareceu nas coletas");
        Assert(found!.Value.Value==ping.Id,$"o valor lido ({found.Value.Value}) não é o PID do ping ({ping.Id})");
        Console.WriteLine($"  O ping {ping.Id} apareceu na consulta aberta antes dele.");
    }finally{try{ping.Kill();}catch{}}
});
// Num contador de taxa, como o da placa de vídeo, a instância nova não tem valor na primeira coleta em
// que aparece. As outras precisam continuar com valor nessa coleta, senão a tela piscaria n/d a cada
// programa que começa a usar a placa; na coleta seguinte, a nova também tem valor.
Check("PDH: num contador de taxa, um processo novo não tira o valor dos outros",()=>{
    using var counter=PdhWildcardCounter.Open(@"\Process(*)\% Processor Time",out var status)??throw new InvalidOperationException($"o Windows recusou a consulta (0x{status:X8})");
    var first=counter.Collect(out status)??throw new InvalidOperationException($"a primeira coleta falhou (0x{status:X8})");
    Console.WriteLine($"  Primeira coleta: {first.Count} instância(s), {first.Count(x=>x.Value is not null)} com valor (0x{status:X8}).");
    Thread.Sleep(300);
    var baseline=counter.Collect(out status)??throw new InvalidOperationException($"a segunda coleta falhou (0x{status:X8})");
    Assert(baseline.Any(x=>x.Value is not null),"a segunda coleta não trouxe valor nenhum");
    Assert(baseline.All(x=>!x.Instance.Equals("ping",StringComparison.OrdinalIgnoreCase)),"já havia um ping aberto, e o teste não provaria nada");
    using var ping=Process.Start(new ProcessStartInfo("ping","-n 30 127.0.0.1"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true})??throw new InvalidOperationException("o ping não abriu");
    try{
        Thread.Sleep(300);
        var withNew=counter.Collect(out status)??throw new InvalidOperationException($"a coleta com o processo novo falhou (0x{status:X8})");
        var newItem=withNew.Where(x=>x.Instance.Equals("ping",StringComparison.OrdinalIgnoreCase)).ToList();
        var valued=withNew.Count(x=>x.Value is not null);
        Console.WriteLine($"  Coleta com o ping novo: {withNew.Count} instância(s), {valued} com valor; ping {(newItem.Count==0?"ausente":newItem[0].Value is null?"sem valor ainda":"já com valor")} (0x{status:X8}).");
        Assert(valued>0,"o processo novo deixou a coleta inteira sem valor");
        Thread.Sleep(300);
        var next=counter.Collect(out status)??throw new InvalidOperationException($"a coleta seguinte falhou (0x{status:X8})");
        Assert(next.Any(x=>x.Instance.Equals("ping",StringComparison.OrdinalIgnoreCase)&&x.Value is not null),"o ping continua sem valor na coleta seguinte");
    }finally{try{ping.Kill();}catch{}}
});
// A leitura da tela inicial ao lado de uma consulta de controle aberta um pouco antes e coletada um pouco
// depois. Um motor com valor na segunda coleta de controle existia nas duas coletas do Aetheris também.
Check("Placa de vídeo: leitura por uma consulta só, com o que o Windows mostra",()=>{
    using var engines=PdhWildcardCounter.Open(@"\GPU Engine(*engtype_3D)\Utilization Percentage",out var status);
    if(engines is null){Console.WriteLine($"  Este Windows não tem os contadores da placa de vídeo (0x{status:X8}); a tela mostra n/d.");return;}
    var before=engines.Collect(out var beforeStatus);
    using var service=new HardwareTelemetryService();
    var first=service.Read(null);
    Thread.Sleep(1100);
    var second=service.Read(null);
    var after=engines.Collect(out var afterStatus);
    static string Describe(IReadOnlyList<PdhInstanceValue>? list,uint code)=>list is null?$"falhou (0x{code:X8})":$"{list.Count} motor(es), {list.Count(x=>x.Value is not null)} com valor (0x{code:X8})";
    Console.WriteLine($"  Controle: primeira coleta {Describe(before,beforeStatus)}; segunda {Describe(after,afterStatus)}. Aetheris: {(first.GpuUsageAvailable?$"{first.GpuUsage:0.#}%":"n/d")}, depois {(second.GpuUsageAvailable?$"{second.GpuUsage:0.#}%":"n/d")}.");
    Assert(!first.GpuUsageAvailable,"a primeira leitura ainda não tem taxa e não pode mostrar um número");
    if(second.GpuUsageAvailable)Assert(second.GpuUsage is >=0 and <=100,$"uso fora de 0 a 100: {second.GpuUsage}");
    if(after?.Any(x=>x.Value is not null)==true)Assert(second.GpuUsageAvailable,"o Windows tem motores 3D com valor, e a leitura do Aetheris ficou n/d");
});
Console.WriteLine($"\nResultado: {passed} aprovados; {failed} falharam.");return failed==0?0:1;
static void Assert(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
sealed class Fake:ITelemetryCounter{readonly float value;readonly bool throwAfterFirst;int reads;public Fake(float value=0,bool throwAfterFirst=false){this.value=value;this.throwAfterFirst=throwAfterFirst;}public float NextValue(){reads++;if(throwAfterFirst&&reads>1)throw new Exception("falha simulada");return value;}public void Dispose(){}}
