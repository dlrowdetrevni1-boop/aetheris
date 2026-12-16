using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DlrowOptimizer;

/// <summary>Uma instância de um contador do Windows; Value é null quando o Windows não tem valor válido para ela.</summary>
public readonly record struct PdhInstanceValue(string Instance, double? Value);

/// <summary>
/// Um contador do Windows com curinga na instância, lido por uma consulta PDH só. Cada coleta lê o
/// objeto inteiro uma vez e devolve as instâncias que existem naquele momento, por mais que sejam.
/// </summary>
public sealed class PdhWildcardCounter : IDisposable
{
    private const uint FormatDouble = 0x00000200;
    private const uint FormatNoCap100 = 0x00008000;
    private const uint PdhMoreData = 0x800007D2;
    /// <summary>Nenhuma instância casa com o curinga agora.</summary>
    private const uint PdhNoData = 0x800007D5;
    /// <summary>Um contador de taxa sem duas amostras ainda; na coleta, PDH_CSTATUS_INVALID_DATA.</summary>
    private const uint PdhCStatusInvalidData = 0xC0000BBA;
    private const uint PdhInvalidData = 0xC0000BC6;
    private const uint StatusValidData = 0x00000000;
    private const uint StatusNewData = 0x00000001;

    private readonly QueryHandle _query;
    private readonly IntPtr _counter;

    private PdhWildcardCounter(QueryHandle query, IntPtr counter)
    {
        _query = query;
        _counter = counter;
    }

    /// <summary>
    /// Abre a consulta pelo caminho em inglês, que vale em qualquer idioma do Windows. Devolve null,
    /// com o código do Windows em status, quando ele recusa o caminho ou a consulta.
    /// </summary>
    public static PdhWildcardCounter? Open(string englishPath, out uint status)
    {
        status = PdhOpenQueryW(null, IntPtr.Zero, out var query);
        if (status != 0)
        {
            query.Dispose();
            return null;
        }
        status = PdhAddEnglishCounterW(query, englishPath, IntPtr.Zero, out var counter);
        if (status != 0)
        {
            query.Dispose();
            return null;
        }
        return new PdhWildcardCounter(query, counter);
    }

    /// <summary>
    /// Coleta uma amostra e devolve cada instância. Um contador de taxa só tem valor a partir da
    /// segunda coleta em que a instância aparece; até lá, Value vem null. A lista vem vazia quando
    /// nenhuma instância casa com o curinga ou, na primeira coleta de um contador de taxa, quando
    /// nenhuma tem valor ainda; status traz o código do Windows. Devolve null quando a coleta ou a
    /// leitura falha.
    /// </summary>
    public IReadOnlyList<PdhInstanceValue>? Collect(out uint status)
    {
        status = PdhCollectQueryData(_query);
        if (IsWithoutValues(status)) return Array.Empty<PdhInstanceValue>();
        if (status != 0) return null;

        const uint format = FormatDouble | FormatNoCap100;
        uint size = 0;
        status = PdhGetFormattedCounterArrayW(_counter, format, ref size, out var count, IntPtr.Zero);
        if ((status == 0 && count == 0) || IsWithoutValues(status)) return Array.Empty<PdhInstanceValue>();
        if (status != PdhMoreData) return null;

        var buffer = Marshal.AllocHGlobal(checked((int)size));
        try
        {
            status = PdhGetFormattedCounterArrayW(_counter, format, ref size, out count, buffer);
            if (IsWithoutValues(status)) return Array.Empty<PdhInstanceValue>();
            if (status != 0) return null;
            var itemSize = Marshal.SizeOf<FormattedItem>();
            var values = new PdhInstanceValue[count];
            for (var index = 0; index < values.Length; index++)
            {
                var item = Marshal.PtrToStructure<FormattedItem>(buffer + index * itemSize);
                var valid = item.Value.Status is StatusValidData or StatusNewData;
                values[index] = new PdhInstanceValue(Marshal.PtrToStringUni(item.Name) ?? string.Empty, valid ? item.Value.Double : null);
            }
            return values;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose() => _query.Dispose();

    private static bool IsWithoutValues(uint status) => status is PdhNoData or PdhCStatusInvalidData or PdhInvalidData;

    /// <summary>PDH_FMT_COUNTERVALUE com o valor em double: o union começa alinhado em 8 bytes, em 32 e em 64 bits.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FormattedValue
    {
        public uint Status;
        public double Double;
    }

    /// <summary>PDH_FMT_COUNTERVALUE_ITEM_W: o nome aponta para dentro do próprio buffer.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FormattedItem
    {
        public IntPtr Name;
        public FormattedValue Value;
    }

    /// <summary>Fechar a consulta libera também os contadores dela.</summary>
    private sealed class QueryHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public QueryHandle() : base(ownsHandle: true) { }

        protected override bool ReleaseHandle() => PdhCloseQuery(handle) == 0;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? dataSource, IntPtr userData, out QueryHandle query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(QueryHandle query, string fullCounterPath, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(QueryHandle query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr itemBuffer);

    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
}
