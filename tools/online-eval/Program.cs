using System.ComponentModel;
using System.Diagnostics;

namespace OnlineEval;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        try
        {
            CommandLine command = CommandLine.Parse(args[1..]);
            return args[0] switch
            {
                "capture" => await CaptureCommand.RunAsync(command).ConfigureAwait(false),
                "score" => ScoreCommand.Run(command),
                _ => UnknownCommand(args[0]),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Console.Error.WriteLine("error: " + exception.Message);
            return 1;
        }
    }

    private static int UnknownCommand(string name)
    {
        Console.Error.WriteLine($"Unknown command '{name}'.");
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.WriteLine(
            """
            Usage:
              OnlineEval capture --out <dir> [--env-dir <dir>] [--concurrency 4]
              OnlineEval score --baseline <dir> --candidate <dir> --truth <file> [--report <file>]

            capture runs the online pipeline over the fixture manifest and writes one
            baseline-shaped JSON per run plus index.json.

            score compares a candidate capture with a pre-change baseline capture against
            the hand-adjudicated truth markers and prints the attribution score.
            """);
    }
}

internal sealed class CommandLine
{
    private readonly Dictionary<string, string> _values;

    private CommandLine(Dictionary<string, string> values) => _values = values;

    public static CommandLine Parse(string[] args)
    {
        Dictionary<string, string> values = new(StringComparer.Ordinal);
        for (int index = 0; index < args.Length; index++)
        {
            string argument = args[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal) || argument.Length == 2)
            {
                throw new InvalidOperationException($"Unexpected argument '{argument}'.");
            }

            string name = argument[2..];
            if (index + 1 >= args.Length)
            {
                throw new InvalidOperationException($"Option '--{name}' needs a value.");
            }

            if (!values.TryAdd(name, args[++index]))
            {
                throw new InvalidOperationException($"Option '--{name}' was given more than once.");
            }
        }

        return new CommandLine(values);
    }

    public string? Get(string name) => _values.TryGetValue(name, out string? value) ? value : null;

    public string Require(string name) =>
        Get(name) ?? throw new InvalidOperationException($"Option '--{name}' is required.");

    public int GetInt(string name, int fallback) =>
        Get(name) is { } text
            ? int.TryParse(text, out int value)
                ? value
                : throw new InvalidOperationException($"Option '--{name}' must be an integer.")
            : fallback;
}

internal static class Workspace
{
    public static string FixtureRoot { get; } = Locate(
        Path.Combine("tests", "fixtures", "online-chapters"),
        "manifest.json");

    public static string Root { get; } = LocateRoot();

    public static string FixturePath(string relativePath) =>
        Path.Combine(FixtureRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));

    public static string ReadHead()
    {
        try
        {
            using Process process = new()
            {
                StartInfo = new ProcessStartInfo("git", "rev-parse HEAD")
                {
                    WorkingDirectory = Root,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };
            process.Start();
            string output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : "";
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return "";
        }
    }

    private static string Locate(string relativeDirectory, string markerFile)
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            DirectoryInfo? directory = new(start);
            while (directory is not null)
            {
                string candidate = Path.Combine(directory.FullName, relativeDirectory);
                if (File.Exists(Path.Combine(candidate, markerFile)))
                {
                    return candidate;
                }

                directory = directory.Parent;
            }
        }

        throw new InvalidOperationException(
            $"Could not find {relativeDirectory}/{markerFile} above '{Directory.GetCurrentDirectory()}'.");
    }

    private static string LocateRoot()
    {
        DirectoryInfo? directory = new(Directory.GetCurrentDirectory());
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "StoneText.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return Directory.GetCurrentDirectory();
    }
}
