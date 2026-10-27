using System.Diagnostics;
using Bullseye.Tests.Unit.Storage;

namespace Bullseye.Tests.Unit.ControlHost;

/// <summary>
/// A program named ffmpeg that the test writes to a folder of its own, for the encoder's process rules: it records its arguments
/// and its standard input, then behaves as its <see cref="Mode"/> says. It is never the real ffmpeg. On Linux it is a shell
/// script; on Windows a <c>.cmd</c> that records the arguments and hands over to a PowerShell script. Every run leaves
/// <c>pid-N</c> (its own process id), <c>stdin-N</c> and, when it got that far, <c>started-N</c> in the folder.
/// </summary>
internal sealed class StandInFfmpeg : IDisposable
{
    private const string Shell = """
        #!/bin/sh
        dir="$(dirname "$0")"
        : > "$dir/pid-$$"
        printf '%s\n' "$@" > "$dir/args"
        mode="$(cat "$dir/mode")"
        jpeg() { printf '\377\330\377\340stand-in\377\331'; }
        case "$mode" in
          ok) cat > "$dir/stdin-$$"; jpeg ;;
          hold) cat > "$dir/stdin-$$"; : > "$dir/started-$$"; while [ ! -e "$dir/release" ]; do sleep 0.05; done; jpeg ;;
          sleep) : > "$dir/started-$$"; sleep 60 ;;
          fail) cat > "$dir/stdin-$$"; echo "boom /secret/path" >&2; exit 3 ;;
          garbage) cat > /dev/null; printf 'not a picture' ;;
          env) cat > /dev/null; env > "$dir/environment"; jpeg ;;
          big) cat > /dev/null; printf '\377\330'; head -c 1300000 /dev/zero ;;
        esac
        """;

    private const string Batch = """
        @echo off
        echo %*> "%~dp0args"
        powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0ffmpeg.ps1"
        exit /b %ERRORLEVEL%
        """;

    private const string PowerShell = """
        $dir = Split-Path -Parent $MyInvocation.MyCommand.Path
        $mode = (Get-Content -Raw -Path (Join-Path $dir 'mode')).Trim()
        New-Item -ItemType File -Path (Join-Path $dir "pid-$PID") | Out-Null
        function Save-Stdin {
          $in = [Console]::OpenStandardInput()
          $ms = New-Object System.IO.MemoryStream
          $in.CopyTo($ms)
          [System.IO.File]::WriteAllBytes((Join-Path $dir "stdin-$PID"), $ms.ToArray())
        }
        function Write-Bytes([byte[]]$bytes) {
          $out = [Console]::OpenStandardOutput()
          $out.Write($bytes, 0, $bytes.Length)
          $out.Flush()
        }
        $jpeg = [byte[]](0xFF, 0xD8, 0xFF, 0xE0, 0x73, 0x74, 0xFF, 0xD9)
        switch ($mode) {
          'ok' { Save-Stdin; Write-Bytes $jpeg }
          'hold' {
            Save-Stdin
            New-Item -ItemType File -Path (Join-Path $dir "started-$PID") | Out-Null
            while (-not (Test-Path (Join-Path $dir 'release'))) { Start-Sleep -Milliseconds 50 }
            Write-Bytes $jpeg
          }
          'sleep' {
            New-Item -ItemType File -Path (Join-Path $dir "started-$PID") | Out-Null
            Start-Sleep -Seconds 60
          }
          'fail' { Save-Stdin; [Console]::Error.WriteLine('boom /secret/path'); exit 3 }
          'garbage' { Save-Stdin; Write-Bytes ([System.Text.Encoding]::ASCII.GetBytes('not a picture')) }
          'env' { Save-Stdin; Get-ChildItem Env: | ForEach-Object { "$($_.Name)=$($_.Value)" } | Set-Content -Path (Join-Path $dir 'environment'); Write-Bytes $jpeg }
          'big' { Save-Stdin; $big = New-Object byte[] 1300000; $big[0] = 0xFF; $big[1] = 0xD8; Write-Bytes $big }
        }
        """;

    private readonly TempDirectory _folder = new();

    public StandInFfmpeg(string mode = "ok")
    {
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(System.IO.Path.Combine(Path, "ffmpeg.cmd"), Batch.ReplaceLineEndings("\r\n"));
            File.WriteAllText(System.IO.Path.Combine(Path, "ffmpeg.ps1"), PowerShell);
        }
        else
        {
            string script = System.IO.Path.Combine(Path, "ffmpeg");
            File.WriteAllText(script, Shell.ReplaceLineEndings("\n") + "\n");
            File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        Mode = mode;
    }

    /// <summary>The folder the stand-in lives in: what the encoder is given as its search path.</summary>
    public string Path => _folder.Path;

    /// <summary>How the stand-in behaves: ok, hold (until <see cref="Release"/>), sleep, fail, garbage, env (writes its environment) or big.</summary>
    public string Mode
    {
        get => File.ReadAllText(System.IO.Path.Combine(Path, "mode"));
        set => File.WriteAllText(System.IO.Path.Combine(Path, "mode"), value);
    }

    /// <summary>The arguments of the last run, as the stand-in saw them.</summary>
    public string[] Arguments => File.ReadAllText(System.IO.Path.Combine(Path, "args")).Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The environment the last run was started with, one NAME=value per line (mode env).</summary>
    public string[] Environment => File.ReadAllLines(System.IO.Path.Combine(Path, "environment"));

    /// <summary>The runs that have begun (their process ids).</summary>
    public int[] Runs => [.. Directory.GetFiles(Path, "pid-*").Select(file => int.Parse(System.IO.Path.GetFileName(file)[4..], System.Globalization.CultureInfo.InvariantCulture))];

    /// <summary>The runs that have read their input and wait for <see cref="Release"/>.</summary>
    public int Started => Directory.GetFiles(Path, "started-*").Length;

    /// <summary>What the runs read on standard input, one entry per run.</summary>
    public byte[][] Inputs => [.. Directory.GetFiles(Path, "stdin-*").Select(File.ReadAllBytes)];

    public void Release() => File.WriteAllText(System.IO.Path.Combine(Path, "release"), "go");

    /// <summary>True when no process with this id runs: after the encoder killed it.</summary>
    public static bool Gone(int pid)
    {
        try
        {
            using Process process = Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    public void Dispose()
    {
        // A stand-in left holding would wait a minute: let it go, then remove the folder.
        Release();
        foreach (int pid in Runs)
        {
            if (!Gone(pid))
            {
                SpinWait.SpinUntil(() => Gone(pid), TimeSpan.FromSeconds(3));
            }
        }

        _folder.Dispose();
    }
}
