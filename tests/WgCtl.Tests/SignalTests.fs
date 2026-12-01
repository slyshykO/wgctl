module WgCtl.Tests.SignalTests

open System
open System.Diagnostics
open System.IO
open System.Threading
open System.Threading.Tasks
open WgCtl.Transport
open Xunit

[<Theory>]
[<InlineData("INT")>]
[<InlineData("TERM")>]
[<InlineData("HUP")>]
let ``termination signals wait for command cleanup`` signal =
    task {
        if OperatingSystem.IsLinux() then
            let directory =
                Path.Combine(Path.GetTempPath(), $"wgctl-signals-{Guid.NewGuid():N}")

            Directory.CreateDirectory directory |> ignore
            let ready = Path.Combine(directory, "ready")
            let executable = Path.Combine(directory, "wg")
            let mutable commandPid = None
            let mutable started = false
            use app = new Process()

            try
                // The fake wg becomes a long-running sleep process with the same PID.
                // No WireGuard installation, privileges, SSH or network is used.
                let temporary = Ssh.quotePosix (ready + ".tmp")
                let destination = Ssh.quotePosix ready

                File.WriteAllText(
                    executable,
                    $"#!/bin/sh\necho $$ > {temporary}\nmv {temporary} {destination}\nexec sleep 30\n"
                )

                File.SetUnixFileMode(
                    executable,
                    UnixFileMode.UserRead ||| UnixFileMode.UserWrite ||| UnixFileMode.UserExecute
                )

                let host =
                    (Environment.GetEnvironmentVariable "DOTNET_HOST_PATH": string | null)
                    |> Option.ofObj
                    |> Option.defaultValue "dotnet"

                let path =
                    (Environment.GetEnvironmentVariable "PATH": string | null)
                    |> Option.ofObj
                    |> Option.defaultValue ""

                let info = ProcessStartInfo(host)
                info.UseShellExecute <- false
                info.RedirectStandardOutput <- true
                info.RedirectStandardError <- true
                info.Environment.["PATH"] <- directory + string Path.PathSeparator + path

                for argument in
                    [
                        typeof<ProcessExecutor>.Assembly.Location
                        "status"
                        "--local"
                        "--timeout"
                        "30"
                    ] do
                    info.ArgumentList.Add argument

                app.StartInfo <- info
                started <- app.Start()
                Assert.True started
                let output = app.StandardOutput.ReadToEndAsync()
                let errors = app.StandardError.ReadToEndAsync()
                let startup = Stopwatch.StartNew()

                while not (File.Exists ready)
                      && not app.HasExited
                      && startup.Elapsed < TimeSpan.FromSeconds 10. do
                    do! Task.Delay 20

                Assert.True(File.Exists ready, "The fake wg did not become ready.")
                let pid = int (File.ReadAllText ready)
                commandPid <- Some pid
                use command = Process.GetProcessById pid

                let! sent =
                    (ProcessExecutor() :> ICommandExecutor)
                        .Execute(
                            {
                                FileName = "/bin/kill"
                                Arguments = [ "-s"; signal; string app.Id ]
                            },
                            TimeSpan.FromSeconds 5.,
                            CancellationToken.None
                        )

                match sent with
                | Ok result -> Assert.Equal(0, result.ExitCode)
                | Error error -> failwith $"Could not send {signal}: {error}"

                use deadline = new CancellationTokenSource(TimeSpan.FromSeconds 5.)
                do! app.WaitForExitAsync(deadline.Token)
                Assert.Equal(130, app.ExitCode)
                Assert.True(command.HasExited, "The command survived application shutdown.")
                let! stdout = output
                let! stderr = errors
                Assert.Equal("", stdout)
                Assert.Contains("Operation cancelled.", stderr)
            finally
                // Clean up even when the assertion reproduces a broken signal handler.
                if started && not app.HasExited then
                    app.Kill(true)
                    app.WaitForExit(5000) |> ignore

                let pid =
                    match commandPid with
                    | Some pid -> Some pid
                    | None when File.Exists ready -> Some(int (File.ReadAllText ready))
                    | None -> None

                match pid with
                | Some pid ->
                    try
                        use command = Process.GetProcessById pid

                        if not command.HasExited then
                            command.Kill(true)
                            command.WaitForExit(5000) |> ignore
                    with :? ArgumentException ->
                        ()
                | None -> ()

                Directory.Delete(directory, true)
    }
