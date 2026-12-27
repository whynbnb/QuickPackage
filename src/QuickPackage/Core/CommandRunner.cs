using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace QuickPackage.Core;

/// <summary>Runs external commands with a merged stdout+stderr capture and a timeout.</summary>
public static class CommandRunner
{
    public sealed record Result(bool Ok, string Output, int ExitCode = -1);

    /// <summary>
    /// A non-zero exit that is part of a command's normal protocol, such as
    /// "no orphans" (1) or "no updates" (2). The note key is localized by
    /// the activity log instead of being shown as a failure.
    /// </summary>
    public sealed record ExpectedExit(
        int ExitCode, string NoteKey, bool RequireEmptyOutput = false);

    // Query commands such as "pacman -Qi" can print tens of thousands of
    // lines. Batch them so the UI sees a handful of updates per second
    // instead of one property change per line.
    private const int OutputBatchMilliseconds = 100;
    private const int OutputBatchMaxChars = 64 * 1024;

    private static readonly Regex AnsiEscape = new(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);

    public static async Task<Result> RunAsync(
        string executable,
        IEnumerable<string> arguments,
        int timeoutMilliseconds,
        IReadOnlyDictionary<string, string?>? extraEnvironment = null,
        CancellationToken cancellationToken = default,
        bool operation = false,
        string? standardInput = null,
        IReadOnlyCollection<ExpectedExit>? expectedExits = null,
        bool logOutput = true)
    {
        var argumentList = arguments as IReadOnlyList<string> ?? arguments.ToList();
        var commandLine = FormatCommand(executable, argumentList);
        var activityId = CommandActivity.NextId();
        CommandActivity.RaiseStarted(new CommandStarted(activityId, commandLine, operation));

        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = standardInput is not null,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in argumentList)
            startInfo.ArgumentList.Add(argument);
        if (extraEnvironment is not null)
        {
            foreach (var (key, value) in extraEnvironment)
            {
                if (value is null)
                    startInfo.Environment.Remove(key);
                else
                    startInfo.Environment[key] = value;
            }
        }

        var output = new StringBuilder();
        var gate = new object();
        var exitCode = -1;
        var ok = false;
        var endReason = CommandEndReason.Completed;

        Process? process = null;
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                endReason = CommandEndReason.Cancelled;
                return new Result(false, string.Empty);
            }

            process = Process.Start(startInfo);
            if (process is null)
                return new Result(false, string.Empty);
            if (standardInput is not null)
            {
                try
                {
                    await process.StandardInput.WriteAsync(standardInput).ConfigureAwait(false);
                    process.StandardInput.Close();
                }
                catch
                {
                    // The process may have exited before reading stdin.
                }
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(timeoutMilliseconds);
            using var pumpCancellation =
                CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
            var stdoutTask = PumpAsync(process.StandardOutput, logOutput, pumpCancellation.Token);
            var stderrTask = PumpAsync(process.StandardError, logOutput, pumpCancellation.Token);
            try
            {
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                endReason = cancellationToken.IsCancellationRequested
                    ? CommandEndReason.Cancelled
                    : CommandEndReason.TimedOut;
                TryKill(process);
                pumpCancellation.Cancel();
                await DrainPumpsAsync(process, stdoutTask, stderrTask).ConfigureAwait(false);
                return new Result(false, Snapshot(), exitCode);
            }

            // A detached child process can inherit the pipes and keep them
            // open after the direct child exits. Do not wait forever for EOF:
            // stop the pumps and close our ends once the output has drained.
            await DrainPumpsAsync(process, stdoutTask, stderrTask, pumpCancellation)
                .ConfigureAwait(false);
            exitCode = process.ExitCode;
            ok = exitCode == 0;
            return new Result(ok, Snapshot(), exitCode);
        }
        catch (Exception exception)
        {
            CommandActivity.RaiseOutput(new CommandOutput(activityId, Sanitize(exception.Message)));
            return new Result(false, exception.Message);
        }
        finally
        {
            process?.Dispose();
            var expectedNote = expectedExits?
                .FirstOrDefault(expected => expected.ExitCode == exitCode
                    && (!expected.RequireEmptyOutput || Snapshot().Length == 0))?.NoteKey;
            CommandActivity.RaiseFinished(
                new CommandFinished(
                    activityId, commandLine, operation, ok, exitCode, endReason,
                    expectedNote));
        }

        // Read both streams concurrently: awaiting one stream fully would
        // deadlock as soon as the other pipe buffer fills up.
        async Task PumpAsync(StreamReader reader, bool log, CancellationToken token)
        {
            var batch = new StringBuilder();
            var batchStarted = Environment.TickCount64;
            var lastRead = batchStarted;
            while (true)
            {
                string? line;
                try
                {
                    line = await reader.ReadLineAsync(token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                if (line is null)
                    break;

                lock (gate)
                    output.Append(line).Append('\n');

                // Large local listings (dpkg metadata, apt's available
                // catalogue) are parsed but must not flood the activity log.
                if (!log)
                    continue;

                var now = Environment.TickCount64;
                var gap = now - lastRead;
                lastRead = now;

                var clean = Sanitize(line);
                if (clean.Length > 0)
                {
                    if (batch.Length > 0)
                        batch.Append('\n');
                    batch.Append(clean);
                }

                if (batch.Length > 0
                    && (gap >= OutputBatchMilliseconds
                        || now - batchStarted >= OutputBatchMilliseconds
                        || batch.Length >= OutputBatchMaxChars))
                {
                    CommandActivity.RaiseOutput(new CommandOutput(activityId, batch.ToString()));
                    batch.Clear();
                    batchStarted = now;
                }
            }

            if (log && batch.Length > 0)
                CommandActivity.RaiseOutput(new CommandOutput(activityId, batch.ToString()));
        }

        string Snapshot()
        {
            lock (gate)
                return output.ToString();
        }
    }

    /// <summary>Formats a command line for display, quoting arguments like a shell would need.</summary>
    public static string FormatCommand(string executable, IReadOnlyList<string> arguments)
    {
        var builder = new StringBuilder(executable);
        foreach (var argument in arguments)
        {
            builder.Append(' ');
            if (argument.Length == 0)
            {
                builder.Append("''");
                continue;
            }
            if (argument.IndexOfAny([' ', '\t', '\"', '\'', '\\', '$', '`', '&', '|', ';', '<', '>', '(', ')', '*', '?', '#', '~', '!']) < 0)
            {
                builder.Append(argument);
                continue;
            }
            builder.Append('\'').Append(argument.Replace("'", "'\\''")).Append('\'');
        }
        return builder.ToString();
    }

    /// <summary>Removes ANSI escapes and control characters that would corrupt the log view.</summary>
    private static string Sanitize(string line)
    {
        var value = AnsiEscape.Replace(line, string.Empty);
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (character == '\t' || !char.IsControl(character))
                builder.Append(character);
        }
        return builder.ToString().TrimEnd();
    }

    private static async Task DrainPumpsAsync(
        Process process, Task stdoutTask, Task stderrTask,
        CancellationTokenSource? cancellation = null, int graceMilliseconds = 2000)
    {
        var all = Task.WhenAll(stdoutTask, stderrTask);
        try
        {
            var completed = await Task.WhenAny(
                all, Task.Delay(graceMilliseconds)).ConfigureAwait(false);
            if (completed != all)
            {
                cancellation?.Cancel();
                try
                {
                    process.StandardOutput.Close();
                }
                catch
                {
                    // The stream is already closed.
                }
                try
                {
                    process.StandardError.Close();
                }
                catch
                {
                    // The stream is already closed.
                }
                await Task.WhenAny(all, Task.Delay(500)).ConfigureAwait(false);
            }
        }
        catch
        {
            // The process disappeared or the stream was closed; partial output stands.
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // The process may have just exited.
        }
    }

    /// <summary>Finds an executable on PATH, like QStandardPaths::findExecutable.</summary>
    public static string? FindExecutable(string name)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(directory, name);
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    public static bool HasExecutable(string name) => FindExecutable(name) is not null;

    /// <summary>
    /// Desktop launchers do not source shell profiles, so a GUI-started app
    /// misses the directories that shell setup adds. cargo installs its
    /// subcommands, including cargo-install-update, into $CARGO_HOME/bin;
    /// add that directory so diagnostics and update checks see them.
    /// </summary>
    public static void AddCargoBinToPath()
    {
        var cargoHome = Environment.GetEnvironmentVariable("CARGO_HOME");
        if (string.IsNullOrWhiteSpace(cargoHome))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (string.IsNullOrEmpty(home))
                return;
            cargoHome = Path.Combine(home, ".cargo");
        }

        var bin = Path.Combine(cargoHome, "bin");
        if (!Directory.Exists(bin))
            return;

        var path = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        if (path
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(entry => string.Equals(entry, bin, StringComparison.Ordinal)))
        {
            return;
        }

        Environment.SetEnvironmentVariable(
            "PATH", bin + Path.PathSeparator + path);
    }
}
