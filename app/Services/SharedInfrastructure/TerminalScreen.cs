using System.Globalization;
using System.Text;

namespace DlrowOptimizer;

/// <summary>
/// Tela de terminal mínima. O pseudoconsole do Windows entrega o que o programa escreveu como
/// texto misturado com sequências de terminal (mover o cursor, apagar a linha, rolar), e não
/// como linhas prontas. Esta classe aplica essas sequências numa grade de caracteres, para que
/// o chamador leia as linhas como elas apareceriam numa janela de console.
///
/// Cobre o que o console do Windows emite para programas de texto: posicionamento, apagar,
/// inserir e remover, rolagem com margens e os pedidos de estado que esperam resposta. Cores e
/// modos de teclado são lidos e ignorados. Cada unidade UTF-16 ocupa uma célula, o que basta
/// para o texto das ferramentas do Windows.
/// </summary>
public sealed class TerminalScreen
{
    private const int MaxHistoryLines = 2000;

    // Uma sequência de controle real tem poucos caracteres. Passar disso é fluxo corrompido,
    // e a sequência é abandonada em vez de engolir o texto que vem depois.
    private const int MaxSequenceLength = 128;

    private const int TabWidth = 8;

    private readonly int _columns;
    private readonly int _rows;
    private readonly char[][] _cells;
    private readonly List<string> _history = [];
    private readonly StringBuilder _sequence = new();

    private State _state = State.Text;
    private int _row;

    // Pode valer _columns: é o estado "quebra pendente" depois de escrever na última coluna.
    private int _column;

    private int _savedRow;
    private int _savedColumn;
    private int _marginTop;
    private int _marginBottom;
    private bool _newLineMode;

    private enum State
    {
        Text,
        Escape,
        EscapeIntermediate,
        ControlSequence,
        ControlString
    }

    public TerminalScreen(int columns, int rows)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 2);
        ArgumentOutOfRangeException.ThrowIfLessThan(rows, 2);

        _columns = columns;
        _rows = rows;
        _marginBottom = rows - 1;
        _cells = new char[rows][];
        for (var row = 0; row < rows; row++)
        {
            _cells[row] = new char[columns];
            Array.Fill(_cells[row], ' ');
        }
    }

    /// <summary>
    /// Recebe as respostas aos pedidos de estado (posição do cursor, tipo de terminal). Quem
    /// hospeda o pseudoconsole escreve esse texto de volta na entrada dele.
    /// </summary>
    public Action<string>? Reply { get; init; }

    /// <summary>Aplica um trecho do fluxo. Uma sequência pode chegar partida entre duas chamadas.</summary>
    public void Write(ReadOnlySpan<char> text)
    {
        foreach (var character in text) Consume(character);
    }

    /// <summary>
    /// O texto como está na tela, de cima para baixo: primeiro as linhas que já rolaram para
    /// fora, depois as visíveis. Sem os espaços do fim de cada linha nem as linhas vazias do fim.
    /// </summary>
    public IReadOnlyList<string> Lines()
    {
        var lines = new List<string>(_history.Count + _rows);
        lines.AddRange(_history);
        foreach (var row in _cells) lines.Add(RowText(row));

        var count = lines.Count;
        while (count > 0 && lines[count - 1].Length == 0) count--;
        lines.RemoveRange(count, lines.Count - count);
        return lines;
    }

    private static string RowText(char[] row) => new string(row).TrimEnd(' ');

    private void Consume(char character)
    {
        switch (_state)
        {
            case State.Text:
                ConsumeText(character);
                break;

            case State.Escape:
                ConsumeEscape(character);
                break;

            case State.EscapeIntermediate:
                // ESC ( B e parecidas: bytes intermediários seguidos de um byte final, sem efeito aqui.
                if (character == '\x1b') _state = State.Escape;
                else if (character is < ' ' or > '/') _state = State.Text;
                break;

            case State.ControlSequence:
                ConsumeControlSequence(character);
                break;

            case State.ControlString:
                // Título da janela (OSC) e as outras cadeias: terminam em BEL ou em ESC \.
                if (character == '\a') _state = State.Text;
                else if (character == '\x1b') _state = State.Escape;
                break;
        }
    }

    private void ConsumeText(char character)
    {
        switch (character)
        {
            case '\x1b':
                _state = State.Escape;
                break;
            case '\r':
                _column = 0;
                break;
            case '\n' or '\v' or '\f':
                LineFeed();
                if (_newLineMode) _column = 0;
                break;
            case '\b':
                _column = Math.Max(0, Math.Min(_column, _columns - 1) - 1);
                break;
            case '\t':
                _column = Math.Min((Math.Min(_column, _columns - 1) / TabWidth + 1) * TabWidth, _columns - 1);
                break;
            default:
                if (character >= ' ' && character != '\x7f') Put(character);
                break;
        }
    }

    private void Put(char character)
    {
        if (_column >= _columns)
        {
            _column = 0;
            LineFeed();
        }

        _cells[_row][_column++] = character;
    }

    private void ConsumeEscape(char character)
    {
        _state = State.Text;
        switch (character)
        {
            case '[':
                _sequence.Clear();
                _state = State.ControlSequence;
                break;
            case ']' or 'P' or 'X' or '^' or '_':
                _state = State.ControlString;
                break;
            case '\x1b':
                _state = State.Escape;
                break;
            case >= ' ' and <= '/':
                _state = State.EscapeIntermediate;
                break;
            case '7':
                SaveCursor();
                break;
            case '8':
                RestoreCursor();
                break;
            case 'D':
                LineFeed();
                break;
            case 'E':
                _column = 0;
                LineFeed();
                break;
            case 'M':
                ReverseLineFeed();
                break;
            case 'c':
                Reset();
                break;
        }
    }

    private void ConsumeControlSequence(char character)
    {
        if (character is >= '@' and <= '~')
        {
            _state = State.Text;
            Dispatch(character);
            return;
        }

        if (character == '\x1b')
        {
            _state = State.Escape;
            return;
        }

        if (character < ' ')
        {
            // Um controle no meio da sequência vale como se viesse antes dela.
            _state = State.Text;
            ConsumeText(character);
            if (_state == State.Text) _state = State.ControlSequence;
            return;
        }

        if (character > '?' || _sequence.Length >= MaxSequenceLength)
        {
            _state = State.Text;
            return;
        }

        _sequence.Append(character);
    }

    private void Dispatch(char final)
    {
        var text = _sequence.ToString();
        var isPrivate = text.Length > 0 && text[0] is '?' or '>' or '<' or '=';
        var hasIntermediate = text.AsSpan().IndexOfAnyInRange(' ', '/') >= 0;

        // Modos e relatórios privados (cursor visível, teclado, foco) e as sequências com byte
        // intermediário (forma do cursor, reinício suave) não mudam o texto da tela.
        if (isPrivate || hasIntermediate) return;

        var parameters = ParseParameters(text);
        var count = Math.Max(1, Parameter(parameters, 0));

        switch (final)
        {
            case 'A':
                MoveTo(_row - count, _column);
                break;
            case 'B' or 'e':
                MoveTo(_row + count, _column);
                break;
            case 'C' or 'a':
                MoveTo(_row, Math.Min(_column, _columns - 1) + count);
                break;
            case 'D':
                MoveTo(_row, Math.Min(_column, _columns - 1) - count);
                break;
            case 'E':
                MoveTo(_row + count, 0);
                break;
            case 'F':
                MoveTo(_row - count, 0);
                break;
            case 'G' or '`':
                MoveTo(_row, count - 1);
                break;
            case 'd':
                MoveTo(count - 1, _column);
                break;
            case 'H' or 'f':
                MoveTo(count - 1, Math.Max(1, Parameter(parameters, 1)) - 1);
                break;
            case 'J':
                EraseDisplay(Parameter(parameters, 0));
                break;
            case 'K':
                EraseLine(Parameter(parameters, 0));
                break;
            case 'X':
                EraseCharacters(count);
                break;
            case 'P':
                DeleteCharacters(count);
                break;
            case '@':
                InsertCharacters(count);
                break;
            case 'L':
                if (_row >= _marginTop && _row <= _marginBottom) ScrollDown(_row, _marginBottom, count);
                break;
            case 'M':
                if (_row >= _marginTop && _row <= _marginBottom) ScrollUp(_row, _marginBottom, count, keepHistory: false);
                break;
            case 'S':
                ScrollUp(_marginTop, _marginBottom, count, keepHistory: _marginTop == 0);
                break;
            case 'T':
                ScrollDown(_marginTop, _marginBottom, count);
                break;
            case 'r':
                SetMargins(Parameter(parameters, 0), Parameter(parameters, 1));
                break;
            case 's':
                SaveCursor();
                break;
            case 'u':
                RestoreCursor();
                break;
            case 'h' or 'l':
                // Modo 20: a quebra de linha também volta o cursor para a primeira coluna.
                if (parameters.Contains(20)) _newLineMode = final == 'h';
                break;
            case 'n':
                ReportStatus(Parameter(parameters, 0));
                break;
            case 'c':
                // "Que terminal é você?": um VT101 sem opcionais, que é o que esta tela sabe fazer.
                if (Parameter(parameters, 0) == 0) Reply?.Invoke("\u001b[?1;0c");
                break;
        }
    }

    private static List<int> ParseParameters(string text)
    {
        var parameters = new List<int>();
        foreach (var part in text.Split(';'))
        {
            // "38:2:..." (subparâmetros de cor) entra como o primeiro número; cores são ignoradas.
            var digits = part.AsSpan();
            var separator = digits.IndexOf(':');
            if (separator >= 0) digits = digits[..separator];
            parameters.Add(int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0);
        }

        return parameters;
    }

    private static int Parameter(List<int> parameters, int index) =>
        index < parameters.Count ? parameters[index] : 0;

    private void ReportStatus(int request)
    {
        switch (request)
        {
            case 5:
                Reply?.Invoke("\u001b[0n");
                break;
            case 6:
                var column = Math.Min(_column, _columns - 1) + 1;
                Reply?.Invoke(string.Create(CultureInfo.InvariantCulture, $"\u001b[{_row + 1};{column}R"));
                break;
        }
    }

    private void MoveTo(int row, int column)
    {
        _row = Math.Clamp(row, 0, _rows - 1);
        _column = Math.Clamp(column, 0, _columns - 1);
    }

    private void SaveCursor()
    {
        _savedRow = _row;
        _savedColumn = _column;
    }

    private void RestoreCursor() => MoveTo(_savedRow, _savedColumn);

    private void SetMargins(int top, int bottom)
    {
        var first = top <= 0 ? 0 : top - 1;
        var last = bottom <= 0 ? _rows - 1 : bottom - 1;
        if (first >= last || last > _rows - 1) return;

        _marginTop = first;
        _marginBottom = last;
        MoveTo(0, 0);
    }

    private void LineFeed()
    {
        if (_row == _marginBottom) ScrollUp(_marginTop, _marginBottom, 1, keepHistory: _marginTop == 0);
        else if (_row < _rows - 1) _row++;
    }

    private void ReverseLineFeed()
    {
        if (_row == _marginTop) ScrollDown(_marginTop, _marginBottom, 1);
        else if (_row > 0) _row--;
    }

    /// <summary>Sobe as linhas da faixa. A de cima vai para o histórico quando a faixa começa no topo da tela.</summary>
    private void ScrollUp(int top, int bottom, int count, bool keepHistory)
    {
        for (var step = Math.Min(count, bottom - top + 1); step > 0; step--)
        {
            var first = _cells[top];
            if (keepHistory)
            {
                if (_history.Count == MaxHistoryLines) _history.RemoveAt(0);
                _history.Add(RowText(first));
            }

            Array.Copy(_cells, top + 1, _cells, top, bottom - top);
            Array.Fill(first, ' ');
            _cells[bottom] = first;
        }
    }

    private void ScrollDown(int top, int bottom, int count)
    {
        for (var step = Math.Min(count, bottom - top + 1); step > 0; step--)
        {
            var last = _cells[bottom];
            Array.Copy(_cells, top, _cells, top + 1, bottom - top);
            Array.Fill(last, ' ');
            _cells[top] = last;
        }
    }

    private void EraseDisplay(int mode)
    {
        var column = Math.Min(_column, _columns - 1);
        switch (mode)
        {
            case 0:
                Array.Fill(_cells[_row], ' ', column, _columns - column);
                for (var row = _row + 1; row < _rows; row++) Array.Fill(_cells[row], ' ');
                break;
            case 1:
                for (var row = 0; row < _row; row++) Array.Fill(_cells[row], ' ');
                Array.Fill(_cells[_row], ' ', 0, column + 1);
                break;
            case 2:
                foreach (var row in _cells) Array.Fill(row, ' ');
                break;
        }
    }

    private void EraseLine(int mode)
    {
        var column = Math.Min(_column, _columns - 1);
        switch (mode)
        {
            case 0:
                Array.Fill(_cells[_row], ' ', column, _columns - column);
                break;
            case 1:
                Array.Fill(_cells[_row], ' ', 0, column + 1);
                break;
            case 2:
                Array.Fill(_cells[_row], ' ');
                break;
        }
    }

    private void EraseCharacters(int count)
    {
        var column = Math.Min(_column, _columns - 1);
        Array.Fill(_cells[_row], ' ', column, Math.Min(count, _columns - column));
    }

    private void DeleteCharacters(int count)
    {
        var column = Math.Min(_column, _columns - 1);
        var removed = Math.Min(count, _columns - column);
        var row = _cells[_row];
        Array.Copy(row, column + removed, row, column, _columns - column - removed);
        Array.Fill(row, ' ', _columns - removed, removed);
    }

    private void InsertCharacters(int count)
    {
        var column = Math.Min(_column, _columns - 1);
        var inserted = Math.Min(count, _columns - column);
        var row = _cells[_row];
        Array.Copy(row, column, row, column + inserted, _columns - column - inserted);
        Array.Fill(row, ' ', column, inserted);
    }

    private void Reset()
    {
        foreach (var row in _cells) Array.Fill(row, ' ');
        _history.Clear();
        _row = 0;
        _column = 0;
        _savedRow = 0;
        _savedColumn = 0;
        _marginTop = 0;
        _marginBottom = _rows - 1;
        _newLineMode = false;
    }
}
