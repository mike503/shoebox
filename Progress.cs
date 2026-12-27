using System.Diagnostics;
using System.Globalization;

// One console line, redrawn in place. All console writes during a transfer go through here,
// because a timer redraws the line from another thread. Nothing is drawn when output is redirected.
static class Progress
{
    const int BarWidth = 20;
    static readonly TimeSpan StallAfter = TimeSpan.FromSeconds(3);
    static readonly object Gate = new();
    static readonly Stopwatch Phase = new();
    static readonly Stopwatch Quiet = new();

    static Timer? _timer;
    static int _width;
    static string? _item;
    static string _phase = "";
    static long _done;
    static long _total;

    // Starts the live line for one file.
    public static void StartItem(string label)
    {
        if (Console.IsOutputRedirected)
            return;

        lock (Gate)
        {
            _item = label;
            SetPhase("starting", 0);
            _timer ??= new Timer(_ => Redraw(), null, 250, 250);
        }
    }

    // What is happening to the current file. total = 0 means the amount of work is unknown.
    public static void SetPhase(string phase, long total)
    {
        lock (Gate)
        {
            _phase = phase;
            _total = total;
            _done = 0;
            Phase.Restart();
            Quiet.Restart();
            Draw();
        }
    }

    // Bytes finished so far in this phase. The timer does the drawing.
    public static void Report(long done)
    {
        lock (Gate)
        {
            // Time the rate from the first byte, not from the wait before it.
            if (_done == 0 && done > 0)
                Phase.Restart();
            if (done != _done)
                Quiet.Restart();
            _done = done;
        }
    }

    // Prints a permanent line without tearing the live one.
    public static void Log(string text)
    {
        lock (Gate)
        {
            Erase();
            Console.WriteLine(text);
            Draw();
        }
    }

    public static void WriteInPlace(string text)
    {
        if (Console.IsOutputRedirected)
            return;

        lock (Gate)
            Write(text);
    }

    // Ends the live line, if any.
    public static void ClearLine()
    {
        lock (Gate)
        {
            _item = null;
            _timer?.Dispose();
            _timer = null;
            Erase();
        }
    }

    public static void EndLine(string text)
    {
        lock (Gate)
        {
            if (Console.IsOutputRedirected)
            {
                Console.WriteLine(text);
            }
            else
            {
                Write(text);
                Console.WriteLine();
            }

            _width = 0;
        }
    }

    static void Redraw()
    {
        lock (Gate)
            Draw();
    }

    static void Draw()
    {
        if (_item is null || Console.IsOutputRedirected)
            return;

        Write(Format(_item, _phase, _done, _total, Phase.Elapsed, Quiet.Elapsed, MaxWidth()));
    }

    static void Write(string text)
    {
        // A wrapped line cannot be redrawn with '\r', so never exceed the window.
        var max = MaxWidth();
        if (text.Length > max)
            text = text[..max];
        Console.Write('\r' + text.PadRight(Math.Min(_width, max)));
        _width = text.Length;
    }

    static void Erase()
    {
        if (_width > 0 && !Console.IsOutputRedirected)
            Console.Write('\r' + new string(' ', Math.Min(_width, MaxWidth())) + '\r');
        _width = 0;
    }

    static int MaxWidth()
    {
        try
        {
            return Math.Max(20, Console.WindowWidth - 1);
        }
        catch (IOException)
        {
            return 79;
        }
    }

    public static string Format(
        string item, string phase, long done, long total, TimeSpan elapsed, TimeSpan quiet, int maxWidth)
    {
        string status;
        if (total > 0)
        {
            var fraction = Math.Clamp((double)done / total, 0, 1);
            var filled = (int)(fraction * BarWidth);
            var bar = new string('#', filled) + new string('-', BarWidth - filled);
            status = $"{phase} [{bar}] {(int)(fraction * 100),3}% {Size(done)}/{Size(total)}";

            if (quiet >= StallAfter && done < total)
            {
                status += $"  no data for {Clock(quiet)}";
            }
            else if (done > 0 && done < total && elapsed.TotalSeconds >= 1)
            {
                var rate = done / elapsed.TotalSeconds;
                status += $"  {Size((long)rate)}/s  ETA {Clock(TimeSpan.FromSeconds((total - done) / rate))}";
            }
        }
        else
        {
            status = elapsed.TotalSeconds >= 1 ? $"{phase}... {Clock(elapsed)}" : $"{phase}...";
        }

        // On a narrow window, shorten the file label so the numbers stay visible.
        var room = maxWidth - status.Length - 2;
        if (item.Length > room)
            item = item[..Math.Max(0, Math.Min(item.Length, Math.Max(room, 14)))];

        return $"{item}  {status}";
    }

    static string Size(long bytes)
    {
        var culture = CultureInfo.InvariantCulture;
        if (bytes >= 1L << 30)
            return (bytes / (double)(1L << 30)).ToString("0.00", culture) + " GB";
        if (bytes >= 1L << 20)
            return (bytes / (double)(1L << 20)).ToString("0.0", culture) + " MB";
        return (bytes / 1024.0).ToString("0", culture) + " KB";
    }

    static string Clock(TimeSpan span) =>
        span.TotalHours >= 1
            ? span.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : span.ToString(@"m\:ss", CultureInfo.InvariantCulture);
}

// Write-only pass-through that reports how many bytes have gone by.
sealed class CountingStream(Stream inner, Action<long> onWritten) : Stream
{
    long _written;

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => _written;

    public override long Position
    {
        get => _written;
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        inner.Write(buffer);
        _written += buffer.Length;
        onWritten(_written);
    }

    public override void Flush() => inner.Flush();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
