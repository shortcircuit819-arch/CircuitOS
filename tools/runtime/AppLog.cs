using System.Text;
using System.Text.RegularExpressions;

namespace CircuitOS.Runtime;

// A small log file so a problem can be looked into after the fact: the installed app has no console.
// Names, ids and personal folders are removed before a line is written, so the file and the help
// report made from it are safe to share.
internal static class AppLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Gate = new();
    private static string? _path;

    public static void Open(string dataRoot)
    {
        try
        {
            var folder = Path.Combine(dataRoot, "logs");
            Directory.CreateDirectory(folder);
            lock (Gate) _path = Path.Combine(folder, "circuitos.log");
        }
        catch { /* logging must never stop the app from starting */ }
    }

    public static void Write(string message)
    {
        Console.WriteLine(message);
        lock (Gate)
        {
            if (_path is null) return;
            try
            {
                if (File.Exists(_path) && new FileInfo(_path).Length > MaxBytes)
                    File.Move(_path, _path + ".old", overwrite: true);
                File.AppendAllText(_path, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}  {Clean(message)}{Environment.NewLine}", new UTF8Encoding(false));
            }
            catch { /* a full or locked disk must not break a redemption */ }
        }
    }

    public static IReadOnlyList<string> Tail(int count)
    {
        lock (Gate)
        {
            try { return _path is not null && File.Exists(_path) ? File.ReadLines(_path).TakeLast(count).ToList() : []; }
            catch { return []; }
        }
    }

    internal static string Clean(string message)
    {
        var text = message.ReplaceLineEndings(" ");
        text = Regex.Replace(text, @"@[^\s,.:;!]+", "@someone");
        text = Regex.Replace(text, @"(?i)(bearer|oauth|token|secret|code)([""'\s:=]+)[A-Za-z0-9_\-]{12,}", "$1$2[removed]");
        text = Regex.Replace(text, @"(?i)([A-Z]:\\Users\\|/home/|/Users/)[^\\/]+", "$1someone");
        // Twitch ids are plain numbers, so any long run of digits goes.
        text = Regex.Replace(text, @"(?<![0-9A-Za-z])\d{5,}(?![0-9A-Za-z])", "[id]");
        return text.Length > 600 ? text[..600] + "…" : text;
    }
}
